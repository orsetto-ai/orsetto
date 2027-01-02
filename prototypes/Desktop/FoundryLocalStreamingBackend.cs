using Microsoft.AI.Foundry.Local;
using Microsoft.Extensions.AI;

namespace Desktop;

internal readonly record struct FoundryMessageInput(MessageRole Role, string Text);

internal sealed class FoundryLocalStreamingBackend : IStreamingBackend
{
    private readonly ChatSession session;

    internal FoundryLocalStreamingBackend(ChatSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        this.session = session;
        try
        {
            session.SetStreaming(true);
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    internal static FoundryMessageInput MapMessage(ChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var role = message.Role == ChatRole.System ? MessageRole.System :
            message.Role == ChatRole.User ? MessageRole.User :
            message.Role == ChatRole.Assistant ? MessageRole.Assistant :
            throw new NotSupportedException("Foundry Local accepts only system, user, and assistant messages.");

        if (message.Contents.Any(content => content is not TextContent))
            throw new NotSupportedException("Foundry Local text inference does not accept non-text input.");

        var text = string.Concat(message.Contents.Cast<TextContent>().Select(content => content.Text));
        if (string.IsNullOrWhiteSpace(text))
            throw new NotSupportedException("Foundry Local requires non-empty text messages.");

        return new FoundryMessageInput(role, text);
    }

    internal static void ValidateOptions(ChatOptions? options)
    {
        if (options is not null)
            throw new NotSupportedException("The selected Foundry Local session does not support these chat options.");
    }

    internal static void ValidateFinishReason(FinishReason reason)
    {
        if (reason != FinishReason.Stop)
            throw new InferenceFailedException();
    }

    public async Task RunAsync(IEnumerable<ChatMessage> messages, ChatOptions? options,
        Func<ChatResponseUpdate, ValueTask> publish, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(publish);
        ValidateOptions(options);

        using var request = new Request();
        int messageCount = 0;
        foreach (var message in messages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var mapped = MapMessage(message);
            request.AddItem(new MessageItem(mapped.Role, mapped.Text));
            messageCount++;
        }
        if (messageCount == 0)
            throw new NotSupportedException("Foundry Local requires at least one message.");

        await using var response = session.ProcessStreamingRequestAsync(request, cancellationToken);
        await foreach (var item in response.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            using (item)
            {
                if (item is not TextItem text)
                    throw new NotSupportedException("Foundry Local returned an unsupported response item.");
                if (text.Text.Length != 0)
                    await publish(new ChatResponseUpdate(ChatRole.Assistant, text.Text)).ConfigureAwait(false);
            }
        }

        using var finalResponse = await response.FinalResponse.ConfigureAwait(false);
        ValidateFinishReason(finalResponse.FinishReason);
    }

    public void Dispose() => session.Dispose();
}
