using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Desktop;

// The declaration cannot execute anything. Only this bounded dispatcher owns the grant.
internal static class ReportAgent
{
    internal const string Tool = "read_synthetic_notes";
    internal const string Request = "Draft a weekly report listing the decisions and open questions.";

    private sealed class Declaration : AIFunctionDeclaration
    {
        private static readonly JsonElement Schema = JsonSerializer.SerializeToElement(new
        {
            type = "object",
            properties = new { },
            additionalProperties = false
        });
        public override string Name => Tool;
        public override string Description => "Read the two scoped synthetic notes.";
        public override JsonElement JsonSchema => Schema;
    }

    internal static async Task<string> RunAsync(IChatClient client, ReportGrant grant,
        Func<string, string[], CancellationToken, Task> recordRead, CancellationToken token)
    {
        var agent = new ChatClientAgent(client, new ChatClientAgentOptions
        {
            Name = "SyntheticWeeklyReport",
            UseProvidedChatClientAsIs = true,
            ChatOptions = new ChatOptions { Tools = [new Declaration()] }
        });
        var messages = new List<ChatMessage> { new(ChatRole.User, Request) };
        bool read = false;
        for (int turn = 0; turn < 2; turn++)
        {
            token.ThrowIfCancellationRequested();
            AgentResponse response;
            try
            {
                response = await agent.RunAsync(messages, cancellationToken: token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException
                or TimeoutException or ArgumentException)
            {
                token.ThrowIfCancellationRequested();
                throw new DraftUnavailableException();
            }
            if (response.Messages.Count != 1 || response.Messages[0].Role != ChatRole.Assistant ||
                response.Messages[0].Contents.Count != 1)
                throw new DraftUnavailableException();
            var message = response.Messages[0];
            if (message.Contents[0] is TextContent text)
                return read && !string.IsNullOrWhiteSpace(text.Text) && text.Text.Length <= 8192
                    ? text.Text : throw new DraftUnavailableException();
            if (read || message.Contents[0] is not FunctionCallContent call || call.Exception is not null ||
                call.InformationalOnly || string.IsNullOrWhiteSpace(call.CallId) || call.CallId.Length > 128 || call.Name != Tool ||
                call.Arguments is null || call.Arguments.Count != 0)
                throw new DraftUnavailableException();

            var notes = Fixture.Read(grant, token);
            await recordRead(call.CallId, notes, token).ConfigureAwait(false);
            read = true;
            messages.Add(message);
            messages.Add(new ChatMessage(ChatRole.Tool,
                [new FunctionResultContent(call.CallId, JsonSerializer.Serialize(notes))]));
        }
        throw new DraftUnavailableException();
    }
}
