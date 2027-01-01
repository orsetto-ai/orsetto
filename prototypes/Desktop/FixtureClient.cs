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

    public static async Task<bool> MatchesAsync(string folder, CancellationToken token)
    {
        if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) return false;
        return await MatchesNoteAsync("meeting-one.md", First) &&
               await MatchesNoteAsync("meeting-two.md", Second);

        async Task<bool> MatchesNoteAsync(string name, string expected)
        {
            var file = new FileInfo(Path.Combine(folder, name));
            if (!file.Exists || file.Length > 512 || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return false;
            var text = await File.ReadAllTextAsync(file.FullName, token);
            return text.ReplaceLineEndings("\n").TrimEnd('\n') == expected.ReplaceLineEndings("\n");
        }
    }

    public static ChatMessage[] Request() =>
    [
        new(ChatRole.User, "Draft a weekly report listing the decisions and open questions."),
        new(ChatRole.User, First),
        new(ChatRole.User, Second)
    ];
}

internal sealed class DraftUnavailableException : Exception { }

internal sealed class FixtureClient(bool simulateFailure) : IChatClient
{
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var notes = messages.Skip(1).Select(message => message.Text.Split('\n')).ToArray();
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
