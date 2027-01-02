using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Desktop;

// Accept only the synthetic pair. Never pass arbitrary file contents to the provider.
internal static class Fixture
{
    public const string First = """
        The team decided to publish the guide on Friday.
        Open question: Who will review the guide?
        """;
    public const string Second = """
        The team decided to postpone the demo until Monday.
        Open question: Is a rehearsal needed?
        """;

    internal static string[] Read(ReportGrant grant, CancellationToken token)
    {
        var notes = grant.Read(token, "meeting-one.md", "meeting-two.md");
        if (!Matches(notes[0], First) || !Matches(notes[1], Second))
            throw new NoteException(ReadFailure.Invalid);
        return notes;
    }

    private static bool Matches(string text, string expected)
    {
        string normalized = text.Replace("\r\n", "\n");
        if (normalized.EndsWith('\n')) normalized = normalized[..^1];
        return normalized == expected.ReplaceLineEndings("\n");
    }
}

internal sealed class DraftUnavailableException : Exception { }

internal sealed class FixtureClient(bool simulateFailure) : IChatClient
{
    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var history = messages.ToArray();
        if (history.Length == 1)
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant,
                [new FunctionCallContent("synthetic-read", ReportAgent.Tool, new Dictionary<string, object?>())])));
        if (simulateFailure) throw new DraftUnavailableException();
        var result = history.LastOrDefault()?.Contents.OfType<FunctionResultContent>().SingleOrDefault();
        if (result?.Result is not string json ||
            JsonSerializer.Deserialize<string[]>(json) is not { Length: 2 } notes)
            throw new DraftUnavailableException();
        cancellationToken.ThrowIfCancellationRequested();
        var lines = notes.Select(note => note.ReplaceLineEndings("\n").Split('\n')).ToArray();
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant,
            $"Decisions\n{lines[0][0]}\n{lines[1][0]}\n\nOpen questions\n{lines[0][1]}\n{lines[1][1]}")));
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose() { }
}
