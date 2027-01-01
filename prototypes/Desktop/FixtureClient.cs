using System.Runtime.CompilerServices;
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

    internal static ChatMessage[] Request(ReportGrant grant, CancellationToken token)
    {
        var notes = grant.Read(token, "meeting-one.md", "meeting-two.md");
        if (!Matches(notes[0], First) || !Matches(notes[1], Second))
            throw new NoteException(ReadFailure.Invalid);
        return
        [
            new(ChatRole.User, "Draft a weekly report listing the decisions and open questions."),
            new(ChatRole.User, notes[0]),
            new(ChatRole.User, notes[1])
        ];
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
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var notes = messages.Skip(1).Select(message => message.Text.ReplaceLineEndings("\n").Split('\n')).ToArray();
        await Task.Delay(1200, cancellationToken);
        if (simulateFailure)
            throw new DraftUnavailableException();

        yield return new ChatResponseUpdate(ChatRole.Assistant,
            $"Decisions\n{notes[0][0].TrimEnd()}\n{notes[1][0].TrimEnd()}\n\n");
        await Task.Delay(1200, cancellationToken);
        yield return new ChatResponseUpdate(ChatRole.Assistant,
            $"Open questions\n{notes[0][1]}\n{notes[1][1]}");
    }

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var text = new System.Text.StringBuilder();
        await foreach (var update in GetStreamingResponseAsync(messages, options, cancellationToken))
            text.Append(update.Text);
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, text.ToString()));
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose() { }
}
