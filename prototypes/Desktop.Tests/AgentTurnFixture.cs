using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Desktop.Tests;

// This fixture accepts only its own non-invoking client, not arbitrary providers.
internal static class AgentTurnFixture
{
    internal const string Model = "synthetic-model";
    internal const string Agent = "synthetic-agent";
    internal const string Instructions = "Use only the offered synthetic read-only tool.";
    internal const string Workspace = "synthetic-workspace";
    internal const string Tool = "read_synthetic_note";
    internal const string Note = "fixture-note";
    internal const string Contents = "Synthetic note contents.";

    internal enum Status { Success, Empty, MissingTool, Invalid, Denied, BudgetExhausted }
    internal sealed record Receipt(string CallId, string Workspace, string Note, string Result);
    internal sealed record Result(Status Status, string? Text, IReadOnlyList<Receipt> Receipts);

    internal sealed class Grant(string workspace, string note, bool allowed)
    {
        internal bool Allows(string requestedWorkspace, string requestedNote) =>
            allowed && workspace == requestedWorkspace && note == requestedNote;
    }

    private sealed class SyntheticWorkspace(Grant grant, ScriptedClient observer)
    {
        internal Receipt? Read(string workspace, string note, string callId, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (workspace != Workspace || note != Note || !grant.Allows(workspace, note))
                return null;
            observer.ReadCount++;
            return new Receipt(callId, workspace, note, Contents);
        }
    }

    private sealed class Declaration : AIFunctionDeclaration
    {
        private static readonly JsonElement Schema = JsonSerializer.SerializeToElement(new
        {
            type = "object",
            properties = new { note = new { type = "string", @enum = new[] { Note } } },
            required = new[] { "note" },
            additionalProperties = false
        });
        public override string Name => Tool;
        public override string Description => "Read the single synthetic note.";
        public override JsonElement JsonSchema => Schema;
    }

    internal static async Task<Result> RunAsync(ScriptedClient client, Grant grant, int budget, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(budget);
        var declaration = new Declaration();
        var agent = new ChatClientAgent(client, new ChatClientAgentOptions
        {
            Name = Agent,
            UseProvidedChatClientAsIs = true,
            ChatOptions = new ChatOptions { ModelId = Model, Instructions = Instructions, Tools = [declaration] }
        });
        if (agent.Name != Agent || agent.Instructions != Instructions || !ReferenceEquals(agent.ChatClient, client))
            throw new InvalidOperationException("Synthetic agent binding failed.");
        client.BoundAgentName = agent.Name;
        var messages = new List<ChatMessage> { new(ChatRole.User, $"Workspace: {Workspace}") };
        var receipts = new List<Receipt>();
        var workspace = new SyntheticWorkspace(grant, client);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (int turn = 0; turn < budget; turn++)
        {
            token.ThrowIfCancellationRequested();
            var response = await agent.RunAsync(messages, cancellationToken: token);
            if (response.Messages.Count != 1 || response.Messages[0].Role != ChatRole.Assistant)
                return new(Status.Invalid, null, receipts.ToArray());
            var message = response.Messages[0];
            if (message.Contents.Count == 0)
                return new(Status.Empty, null, receipts.ToArray());
            if (message.Contents.Count != 1)
                return new(Status.Invalid, null, receipts.ToArray());
            if (message.Contents[0] is TextContent text)
                return string.IsNullOrWhiteSpace(text.Text)
                    ? new(Status.Empty, null, receipts.ToArray())
                    : new(receipts.Count == 0 ? Status.MissingTool : Status.Success, text.Text, receipts.ToArray());
            if (message.Contents[0] is not FunctionCallContent call ||
                call.Exception is not null || call.InformationalOnly ||
                string.IsNullOrWhiteSpace(call.CallId) || !ids.Add(call.CallId) ||
                call.Name != Tool || call.Arguments is not { Count: 1 } arguments ||
                arguments.Keys.Single() != "note" || !arguments.TryGetValue("note", out var value) ||
                value is not string note || note != Note)
                return new(Status.Invalid, null, receipts.ToArray());
            var receipt = workspace.Read(Workspace, note, call.CallId, token);
            if (receipt is null)
                return new(Status.Denied, null, receipts.ToArray());
            receipts.Add(receipt);
            messages.Add(message);
            messages.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent(call.CallId, receipt.Result)]));
        }
        return new(Status.BudgetExhausted, null, receipts.ToArray());
    }

    internal sealed class ScriptedClient(params ChatResponse[] responses) : IChatClient
    {
        private int index;
        internal string? BoundAgentName { get; set; }
        internal int ReadCount { get; set; }
        internal Action? BeforeResponse { get; set; }
        internal List<(ChatMessage[] Messages, ChatOptions? Options)> Requests { get; } = [];

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add((messages.ToArray(), options));
            if (index >= responses.Length) throw new InvalidOperationException("Synthetic response script exhausted.");
            BeforeResponse?.Invoke();
            return Task.FromResult(responses[index++]);
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Streaming is outside this fixture.");

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;
        public void Dispose() { }
    }
}
