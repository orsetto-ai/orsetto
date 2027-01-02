using Desktop;
using Desktop.Tests;
using Microsoft.Extensions.AI;
using Xunit;
using static Desktop.Tests.AgentTurnFixture;

namespace Desktop.Tests;

public sealed class AgentTurnProposalTests
{
    [Fact]
    public void StrictProposalParserAcceptsOnlyTheFixedToolEnvelope()
    {
        AgentTurnFixture.Proposal proposal = ParseProposal(
            """{"type":"tool_call","call_id":"call-1","name":"read_synthetic_note","arguments":{"note":"fixture-note"}}""");

        Assert.Equal(ProposalKind.ToolCall, proposal.Kind);
        Assert.Equal("call-1", proposal.CallId);
        Assert.Equal(Tool, proposal.Name);
        Assert.Equal(Note, proposal.Note);
        Assert.Null(proposal.Text);
    }

    [Theory]
    [InlineData("""{"type":"tool_call","type":"tool_call","call_id":"call-1","name":"read_synthetic_note","arguments":{"note":"fixture-note"}}""", nameof(ProposalKind.DuplicateField))]
    [InlineData("""{"type":"tool_call","call_id":"call-1","name":"read_synthetic_note","arguments":{"note":"fixture-note"},"extra":true}""", nameof(ProposalKind.InvalidEnvelope))]
    [InlineData("""{"type":"tool_call","name":"read_synthetic_note","arguments":{"note":"fixture-note"}}""", nameof(ProposalKind.InvalidEnvelope))]
    [InlineData("""{"type":"tool_call","call_id":7,"name":"read_synthetic_note","arguments":{"note":"fixture-note"}}""", nameof(ProposalKind.InvalidEnvelope))]
    [InlineData("""{"type":"tool_call","call_id":"call-1","name":7,"arguments":{"note":"fixture-note"}}""", nameof(ProposalKind.InvalidEnvelope))]
    [InlineData("""{"type":"tool_call","call_id":"","name":"read_synthetic_note","arguments":{"note":"fixture-note"}}""", nameof(ProposalKind.InvalidEnvelope))]
    [InlineData("""{"type":"tool_call","call_id":"call-1","name":"read_synthetic_note","arguments":{"note":7}}""", nameof(ProposalKind.MalformedArguments))]
    [InlineData("""{"type":"tool_call","call_id":"call-1","name":"read_synthetic_note","arguments":{"note":"fixture-note","extra":true}}""", nameof(ProposalKind.MalformedArguments))]
    [InlineData("""{"type":"tool_call","call_id":"call-1","name":"read_synthetic_note","arguments":{"note":"fixture-note","note":"other"}}""", nameof(ProposalKind.DuplicateField))]
    [InlineData("""{"type":"tool_call","call_id":"call-1","name":"read_synthetic_note","arguments":{"note":{"nested":"invalid"}}}""", nameof(ProposalKind.MalformedArguments))]
    [InlineData("{", nameof(ProposalKind.MalformedJson))]
    [InlineData("[]", nameof(ProposalKind.InvalidEnvelope))]
    public void StrictProposalParserRejectsMalformedOrExtendedProposals(string output, string expected)
    {
        AgentTurnFixture.Proposal proposal = ParseProposal(output);

        Assert.Equal(Enum.Parse<ProposalKind>(expected), proposal.Kind);
        Assert.Null(proposal.CallId);
        Assert.Null(proposal.Name);
        Assert.Null(proposal.Note);
        Assert.Null(proposal.Text);
    }

    [Fact]
    public void PlainTextRemainsAProposalWithoutToolEvidence()
    {
        AgentTurnFixture.Proposal proposal = ParseProposal("I read the note and found synthetic contents.");

        Assert.Equal(ProposalKind.PlainText, proposal.Kind);
        Assert.Equal("I read the note and found synthetic contents.", proposal.Text);
        Assert.Null(proposal.CallId);
    }

    [Fact]
    public async Task LocalAdapterRejectsUnboundOptionsBeforeNativeTransport()
    {
        using var backend = new ScriptedTextBackend("""{"type":"tool_call"}""");
        var inference = new StreamingChatClient(backend, TimeSpan.FromSeconds(5));
        await using var client = new LocalProposalClient(inference, TrainedProof.ModelId);
        client.Bind(LocalProposalClient.AgentName);

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetResponseAsync(
            [new ChatMessage(ChatRole.User, $"Workspace: {Workspace}")],
            new ChatOptions { ModelId = "different-model" }));

        Assert.Equal(0, client.RequestCount);
        Assert.Empty(backend.Requests);
    }

    [Fact]
    public async Task ChatClientAgentDispatcherAndLocalAdapterCompleteTurnThroughStreamingClient()
    {
        using var backend = new ScriptedTextBackend(
            """{"type":"tool_call","call_id":"call-1","name":"read_synthetic_note","arguments":{"note":"fixture-note"}}""",
            "The verified note says Synthetic note contents.");
        var inference = new StreamingChatClient(backend, TimeSpan.FromSeconds(5));
        await using var client = new LocalProposalClient(inference, TrainedProof.ModelId);

        Result result = await RunAsync(
            client,
            new Grant(Workspace, Note, true),
            2,
            CancellationToken.None,
            $"Workspace: {Workspace}\nRead the synthetic note.");

        Assert.Equal(Status.Success, result.Status);
        Assert.Equal(TrainedProof.ModelId, client.ModelId);
        Assert.Equal(LocalProposalClient.AgentName, client.BoundAgentName);
        Assert.True(client.BindingValidated);
        Assert.Equal(new[] { ProposalKind.ToolCall, ProposalKind.PlainText }, result.Proposals);
        Assert.Equal(2, result.ModelRequests);
        Assert.Equal(1, result.ToolInvocations);
        Assert.Equal(new Receipt("call-1", Workspace, Note, Contents), Assert.Single(result.Receipts));
        Assert.Equal(2, backend.Requests.Count);
        Assert.All(backend.Requests, request =>
        {
            Assert.Null(request.Options);
            Assert.Single(request.Messages);
            Assert.Equal(ChatRole.User, request.Messages[0].Role);
        });
        Assert.Contains("read_synthetic_note", backend.Requests[0].Messages[0].Text, StringComparison.Ordinal);
        Assert.Contains("verified_tool_receipts", backend.Requests[1].Messages[0].Text, StringComparison.Ordinal);
        Assert.Contains(Contents, backend.Requests[1].Messages[0].Text, StringComparison.Ordinal);
        Assert.Equal(1, backend.Requests.Count(request =>
            request.Messages.Any(message => message.Text.Contains(Contents, StringComparison.Ordinal))));
    }

    [Fact]
    public async Task LocalAdapterLeavesUnofferedProposalForDispatcherAndNeverInvokesIt()
    {
        using var backend = new ScriptedTextBackend(
            """{"type":"tool_call","call_id":"call-1","name":"unoffered_tool","arguments":{"note":"fixture-note"}}""");
        var inference = new StreamingChatClient(backend, TimeSpan.FromSeconds(5));
        await using var client = new LocalProposalClient(inference, TrainedProof.ModelId);

        Result result = await RunAsync(
            client,
            new Grant(Workspace, Note, true),
            1,
            CancellationToken.None,
            $"Workspace: {Workspace}\nPropose the unoffered tool.");

        Assert.Equal(Status.Invalid, result.Status);
        Assert.Equal(InvalidReason.UnofferedTool, result.InvalidReason);
        Assert.Equal(new[] { ProposalKind.ToolCall }, result.Proposals);
        Assert.Equal("unoffered_tool", Assert.Single(client.Proposals).Name);
        Assert.Equal(1, result.ModelRequests);
        Assert.Equal(0, result.ToolInvocations);
        Assert.Empty(result.Receipts);
        Assert.Single(backend.Requests);
    }

    [Fact]
    public async Task MalformedNativeJsonIsInvalidRatherThanMissingOrSuccessful()
    {
        using var backend = new ScriptedTextBackend("{");
        var inference = new StreamingChatClient(backend, TimeSpan.FromSeconds(5));
        await using var client = new LocalProposalClient(inference, TrainedProof.ModelId);

        Result result = await RunAsync(
            client,
            new Grant(Workspace, Note, true),
            1,
            CancellationToken.None,
            $"Workspace: {Workspace}\nRead the synthetic note.");

        Assert.Equal(Status.Invalid, result.Status);
        Assert.Equal(InvalidReason.MalformedProposal, result.InvalidReason);
        Assert.Equal(new[] { ProposalKind.MalformedJson }, result.Proposals);
        Assert.Equal(1, result.ModelRequests);
        Assert.Equal(0, result.ToolInvocations);
        Assert.Empty(result.Receipts);
        Assert.Single(backend.Requests);
    }

    [Fact]
    public async Task OversizedNativeOutputIsDrainedButNeverBufferedOrDispatched()
    {
        using var backend = new ScriptedTextBackend(new string('x', 8193));
        var inference = new StreamingChatClient(backend, TimeSpan.FromSeconds(5));
        await using var client = new LocalProposalClient(inference, TrainedProof.ModelId);

        Result result = await RunAsync(
            client,
            new Grant(Workspace, Note, true),
            1,
            CancellationToken.None,
            $"Workspace: {Workspace}\nRead the synthetic note.");

        Assert.Equal(Status.Invalid, result.Status);
        Assert.Equal(new[] { ProposalKind.Oversize }, result.Proposals);
        Assert.Equal(1, result.ModelRequests);
        Assert.Equal(0, result.ToolInvocations);
        Assert.Empty(result.Receipts);
        Assert.Single(backend.Requests);
    }

    private sealed class ScriptedTextBackend(params string[] responses) : IStreamingBackend
    {
        private int index;
        internal List<(ChatMessage[] Messages, ChatOptions? Options)> Requests { get; } = [];

        public async Task RunAsync(IEnumerable<ChatMessage> messages, ChatOptions? options,
            Func<ChatResponseUpdate, ValueTask> publish, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add((messages.ToArray(), options));
            if (index >= responses.Length)
                throw new InvalidOperationException("Synthetic response script exhausted.");
            string response = responses[index++];
            await publish(new ChatResponseUpdate(ChatRole.Assistant, response));
        }

        public void Dispose() { }
    }
}
