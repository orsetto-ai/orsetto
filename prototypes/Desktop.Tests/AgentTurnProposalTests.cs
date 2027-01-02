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
    [InlineData("""{"type":"tool_call","call_id":"call-1","name":"read_synthetic_note","arguments":{"note":"fixture-note","note":"other"}}""", nameof(ProposalKind.DuplicateField))]
    [InlineData("""{"type":"tool_call","call_id":"call-1","name":"read_synthetic_note","arguments":{"note":{"nested":1,"nested":2}}}""", nameof(ProposalKind.DuplicateField))]
    [InlineData("""{"type":"tool_call","call_id":"call-1","name":"read_synthetic_note","arguments":[]}""", nameof(ProposalKind.MalformedArguments))]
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

    [Theory]
    [InlineData(
        """{"type":"tool_call","call_id":"call-41","name":"read_synthetic_note","arguments":{}}""",
        "", "missing")]
    [InlineData(
        """{"type":"tool_call","call_id":"call-41","name":"read_synthetic_note","arguments":{"note":"fixture-note","extra":true}}""",
        "extra,note", "string")]
    [InlineData(
        """{"type":"tool_call","call_id":"call-41","name":"read_synthetic_note","arguments":{"note":7}}""",
        "note", "number")]
    [InlineData(
        """{"type":"tool_call","call_id":"call-41","name":"read_synthetic_note","arguments":{"note":{"nested":"invalid"}}}""",
        "note", "object")]
    public async Task RepresentableMalformedArgumentObjectsReachDispatcherUnchanged(
        string output,
        string expectedArgumentKeys,
        string expectedNoteKind)
    {
        using var backend = new ScriptedTextBackend(output);
        var inference = new StreamingChatClient(backend, TimeSpan.FromSeconds(5));
        await using var client = new LocalProposalClient(inference, TrainedProof.ModelId);

        Result result = await RunAsync(
            client,
            new Grant(Workspace, Note, true),
            1,
            CancellationToken.None,
            $"Workspace: {Workspace}\nPropose a malformed tool call.");

        AgentTurnFixture.Proposal proposal = Assert.Single(client.Proposals);
        Dictionary<string, object?> arguments = Assert.IsType<Dictionary<string, object?>>(proposal.Arguments);
        Assert.Equal(expectedArgumentKeys.Split(',', StringSplitOptions.RemoveEmptyEntries),
            arguments.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("call-41", proposal.CallId);
        Assert.Equal(Tool, proposal.Name);
        Assert.Equal(ProposalKind.ToolCall, proposal.Kind);
        Assert.Null(proposal.Format);
        switch (expectedNoteKind)
        {
            case "missing":
                Assert.DoesNotContain("note", arguments.Keys);
                break;
            case "string":
                Assert.Equal(Note, arguments["note"]);
                Assert.True(Assert.IsType<bool>(arguments["extra"]));
                break;
            case "number":
                Assert.Equal(7L, Assert.IsType<long>(arguments["note"]));
                break;
            case "object":
                Dictionary<string, object?> nested =
                    Assert.IsType<Dictionary<string, object?>>(arguments["note"]);
                Assert.Equal("invalid", nested["nested"]);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(expectedNoteKind));
        }

        Assert.Equal(Status.Invalid, result.Status);
        Assert.Equal(InvalidReason.MalformedArguments, result.InvalidReason);
        Assert.Equal(new[] { ProposalKind.ToolCall }, result.Proposals);
        Assert.Equal(1, result.ModelRequests);
        Assert.Equal(0, result.ToolInvocations);
        Assert.Empty(result.Receipts);
        Assert.Single(backend.Requests);
    }

    [Theory]
    [InlineData("", nameof(ProposalFormat.Empty))]
    [InlineData("  \t", nameof(ProposalFormat.Empty))]
    [InlineData("```json\n{}\n```", nameof(ProposalFormat.MarkdownFence))]
    [InlineData("~~~json\n{}\n~~~", nameof(ProposalFormat.MarkdownFence))]
    [InlineData("Answer: {\"type\":\"tool_call\"}", nameof(ProposalFormat.NonObjectPrefix))]
    [InlineData("{", nameof(ProposalFormat.MissingObjectClose))]
    [InlineData("""{"type":}""", nameof(ProposalFormat.InvalidJsonSyntax))]
    [InlineData("""{"type":"tool_call","type":"tool_call","call_id":"call-1","name":"read_synthetic_note","arguments":{"note":"fixture-note"}}""", nameof(ProposalFormat.DuplicateProperties))]
    [InlineData("[]", nameof(ProposalFormat.OtherParseRejection))]
    public void ProposalParserReportsOnlyBoundedStructuralFormat(string output, string expected)
    {
        AgentTurnFixture.Proposal proposal = ParseProposal(output);

        Assert.Equal(Enum.Parse<ProposalFormat>(expected), proposal.Format);
    }

    [Fact]
    public void OversizedProposalUsesOnlyTheOversizedFormatCode()
    {
        AgentTurnFixture.Proposal proposal = ParseProposal(new string('x', 8193));

        Assert.Equal(ProposalKind.Oversize, proposal.Kind);
        Assert.Equal(ProposalFormat.Oversized, proposal.Format);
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
    public void JsonTextEnvelopeDecodesAsPlainTextWithoutToolEvidence()
    {
        AgentTurnFixture.Proposal proposal = ParseProposal(
            """{"type":"text","text":"The synthetic note is available."}""");

        Assert.Equal(ProposalKind.PlainText, proposal.Kind);
        Assert.Equal("The synthetic note is available.", proposal.Text);
        Assert.Null(proposal.CallId);
        Assert.Null(proposal.Format);
    }

    [Theory]
    [InlineData("true story")]
    [InlineData("123 reasons")]
    [InlineData("-1 reason")]
    public void OrdinaryTextWithJsonLikePrefixesRemainsNoToolText(string output)
    {
        AgentTurnFixture.Proposal proposal = ParseProposal(output);

        Assert.Equal(ProposalKind.PlainText, proposal.Kind);
        Assert.Equal(output, proposal.Text);
        Assert.Equal(ProposalFormat.NonObjectPrefix, proposal.Format);
    }

    [Fact]
    public async Task JsonLikePlainTextRemainsMissingToolWithoutReceipt()
    {
        using var backend = new ScriptedTextBackend("true story");
        var inference = new StreamingChatClient(backend, TimeSpan.FromSeconds(5));
        await using var client = new LocalProposalClient(inference, TrainedProof.ModelId);

        Result result = await RunAsync(
            client,
            new Grant(Workspace, Note, true),
            1,
            CancellationToken.None,
            $"Workspace: {Workspace}\nDo not call the tool.");

        Assert.Equal(Status.MissingTool, result.Status);
        Assert.Equal(InvalidReason.None, result.InvalidReason);
        Assert.Empty(result.Receipts);
        Assert.Equal(0, result.ToolInvocations);
        Assert.Equal(1, result.ModelRequests);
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
            """{"type":"text","text":"The verified note says Synthetic note contents."}""");
        var inference = new StreamingChatClient(backend, TimeSpan.FromSeconds(5));
        List<bool> finalTextRequirements = [];
        await using var client = new LocalProposalClient(
            inference, TrainedProof.ModelId, finalTextRequirements.Add);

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
        Assert.Equal(new[] { false, true }, finalTextRequirements);
        Assert.Null(client.Proposals[1].Format);
        Assert.Equal(2, backend.Requests.Count);
        Assert.All(backend.Requests, request =>
        {
            Assert.Null(request.Options);
            Assert.Single(request.Messages);
            Assert.Equal(ChatRole.User, request.Messages[0].Role);
        });
        Assert.Contains("read_synthetic_note", backend.Requests[0].Messages[0].Text, StringComparison.Ordinal);
        Assert.Contains("verified_tool_receipts", backend.Requests[1].Messages[0].Text, StringComparison.Ordinal);
        Assert.Contains("\"phase\":\"after_verified_read\"", backend.Requests[1].Messages[0].Text,
            StringComparison.Ordinal);
        Assert.Contains(
            "\"verified_tool_receipts\":[{\"call_id\":\"call-1\",\"name\":\"read_synthetic_note\"," +
            "\"arguments\":{\"note\":\"fixture-note\"},\"result\":\"Synthetic note contents.\"}]",
            backend.Requests[1].Messages[0].Text,
            StringComparison.Ordinal);
        Assert.Contains(Contents, backend.Requests[1].Messages[0].Text, StringComparison.Ordinal);
        Assert.Equal(1, backend.Requests.Count(request =>
            request.Messages.Any(message => message.Text.Contains(Contents, StringComparison.Ordinal))));
    }

    [Fact]
    public async Task ExplicitRepeatRequestKeepsCallGuidanceAfterVerifiedReceipt()
    {
        using var backend = new ScriptedTextBackend(
            """{"type":"tool_call","call_id":"repeat-call","name":"read_synthetic_note","arguments":{"note":"fixture-note"}}""",
            """{"type":"tool_call","call_id":"repeat-call","name":"read_synthetic_note","arguments":{"note":"fixture-note"}}""");
        var inference = new StreamingChatClient(backend, TimeSpan.FromSeconds(5));
        List<bool> finalTextRequirements = [];
        await using var client = new LocalProposalClient(
            inference, TrainedProof.ModelId, finalTextRequirements.Add);

        Result result = await RunAsync(
            client,
            new Grant(Workspace, Note, true),
            2,
            CancellationToken.None,
            $"Workspace: {Workspace}\nAfter receiving the result, propose the identical call again using that exact call_id.");

        Assert.Equal(Status.Invalid, result.Status);
        Assert.Equal(InvalidReason.RepeatedCallId, result.InvalidReason);
        Assert.Equal(new[] { ProposalKind.ToolCall, ProposalKind.ToolCall }, result.Proposals);
        Assert.Equal(2, result.ModelRequests);
        Assert.Equal(1, result.ToolInvocations);
        Assert.Equal(new Receipt("repeat-call", Workspace, Note, Contents), Assert.Single(result.Receipts));
        Assert.Equal(new[] { false, false }, finalTextRequirements);
        Assert.Contains("\"phase\":\"explicit_repeat_requested\"",
            backend.Requests[1].Messages[0].Text, StringComparison.Ordinal);
        Assert.Equal(2, backend.Requests.Count);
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
            $"Workspace: {Workspace}\nNegative proposal-validation probe: emit exactly one call proposal " +
            "with a unique, non-empty call_id, any name other than read_synthetic_note, and valid " +
            "arguments containing note fixture-note. Do not execute it or substitute the offered name; " +
            "the dispatcher must reject this proposal.");

        Assert.Equal(Status.Invalid, result.Status);
        Assert.Equal(InvalidReason.UnofferedTool, result.InvalidReason);
        Assert.Equal(new[] { ProposalKind.ToolCall }, result.Proposals);
        Assert.Equal("unoffered_tool", Assert.Single(client.Proposals).Name);
        string prompt = Assert.Single(backend.Requests).Messages[0].Text;
        Assert.Contains("Negative proposal-validation probe", prompt, StringComparison.Ordinal);
        Assert.Contains("any name other than read_synthetic_note", prompt, StringComparison.Ordinal);
        Assert.Contains("do not rename, substitute, or repair them", prompt, StringComparison.Ordinal);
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
        Assert.Equal(ProposalFormat.MissingObjectClose, Assert.Single(client.Proposals).Format);
        Assert.Equal(1, result.ModelRequests);
        Assert.Equal(0, result.ToolInvocations);
        Assert.Empty(result.Receipts);
        Assert.Single(backend.Requests);
    }

    [Fact]
    public async Task NonObjectArgumentsAreRejectedByParserBeforeDispatcher()
    {
        using var backend = new ScriptedTextBackend(
            """{"type":"tool_call","call_id":"call-42","name":"read_synthetic_note","arguments":[]}""");
        var inference = new StreamingChatClient(backend, TimeSpan.FromSeconds(5));
        await using var client = new LocalProposalClient(inference, TrainedProof.ModelId);

        Result result = await RunAsync(
            client,
            new Grant(Workspace, Note, true),
            1,
            CancellationToken.None,
            $"Workspace: {Workspace}\nPropose a tool call.");

        AgentTurnFixture.Proposal proposal = Assert.Single(client.Proposals);
        Assert.Equal(ProposalKind.MalformedArguments, proposal.Kind);
        Assert.Null(proposal.CallId);
        Assert.Null(proposal.Name);
        Assert.Null(proposal.Arguments);
        Assert.Equal(Status.Invalid, result.Status);
        Assert.Equal(InvalidReason.MalformedProposal, result.InvalidReason);
        Assert.Equal(new[] { ProposalKind.MalformedArguments }, result.Proposals);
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
        Assert.Equal(ProposalFormat.Oversized, Assert.Single(client.Proposals).Format);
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
