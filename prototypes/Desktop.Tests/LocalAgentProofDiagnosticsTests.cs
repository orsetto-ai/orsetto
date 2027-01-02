using System.Text.Json;
using Desktop;
using Desktop.Tests;
using Xunit;

namespace Desktop.Tests;

public sealed class LocalAgentProofDiagnosticsTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 3)]
    [InlineData(3, 4)]
    [InlineData(4, 5)]
    [InlineData(5, 6)]
    [InlineData(6, 7)]
    [InlineData(6, 8)]
    public void FailureDiagnosticsContainOnlyBoundedNumericFields(int caseNumber, int failureNumber)
    {
        var result = new Dictionary<string, double> { ["agent_format"] = 99 };

        LocalAgentProof.RecordFailure(
            result,
            (LocalAgentProof.AgentCase)caseNumber,
            (LocalAgentProof.AgentFailure)failureNumber,
            failureNumber == (int)LocalAgentProof.AgentFailure.ProposalParse
                ? AgentTurnFixture.ProposalFormat.OtherParseRejection
                : null);

        Assert.Equal(failureNumber == (int)LocalAgentProof.AgentFailure.ProposalParse ? 3 : 2, result.Count);
        Assert.Equal(caseNumber, result["agent_case"]);
        Assert.Equal(failureNumber, result["agent_failure"]);
        if (failureNumber == (int)LocalAgentProof.AgentFailure.ProposalParse)
            Assert.Equal((int)AgentTurnFixture.ProposalFormat.OtherParseRejection, result["agent_format"]);
        else
            Assert.DoesNotContain("agent_format", result.Keys);
    }

    [Fact]
    public void ExpectedNativeCaseHasNoDiagnosticClassification()
    {
        AgentTurnFixture.Proposal proposal = ValidProposal();
        AgentTurnFixture.Receipt receipt = ValidReceipt();
        AgentTurnFixture.Result turn = Turn(
            AgentTurnFixture.Status.Success,
            AgentTurnFixture.InvalidReason.None,
            [AgentTurnFixture.ProposalKind.ToolCall],
            1,
            1,
            [receipt]);
        Dictionary<string, double> result = new()
        {
            ["agent_valid"] = 1,
            ["agent_model_requests"] = 1,
            ["agent_tool_invocations"] = 1
        };

        LocalAgentProof.AgentFailure? failure = LocalAgentProof.ClassifyCaseFailure(
            turn, [proposal], AgentTurnFixture.Status.Success, AgentTurnFixture.InvalidReason.None,
            1, 1, [proposal], [receipt]);

        Assert.Null(failure);
        Assert.DoesNotContain("agent_case", result.Keys);
        Assert.DoesNotContain("agent_failure", result.Keys);
    }

    [Fact]
    public void LocalAgentNativeOptionsConstrainOnlyTheTwoProposalEnvelopes()
    {
        var options = LocalAgentProof.CreateStructuredProposalRequestOptions();

        Assert.Equal(256, options.Search.MaxOutputTokens);
        Assert.False(options.Search.DoSample);
        Assert.Equal(2, options.AdditionalOptions.Count);
        Assert.Equal("json_schema", options.AdditionalOptions["guidance_type"]);

        using JsonDocument schema = JsonDocument.Parse(options.AdditionalOptions["guidance_data"]);
        JsonElement branches = schema.RootElement.GetProperty("anyOf");
        Assert.Equal(2, branches.GetArrayLength());

        JsonElement tool = branches[0];
        Assert.Equal("object", tool.GetProperty("type").GetString());
        Assert.Equal(
            new[] { "type", "call_id", "name", "arguments" },
            tool.GetProperty("required").EnumerateArray().Select(field => field.GetString()));
        Assert.False(tool.GetProperty("additionalProperties").GetBoolean());
        JsonElement toolProperties = tool.GetProperty("properties");
        Assert.Equal("tool_call", Assert.Single(
            toolProperties.GetProperty("type").GetProperty("enum").EnumerateArray()).GetString());
        JsonElement callId = toolProperties.GetProperty("call_id");
        Assert.Equal("string", callId.GetProperty("type").GetString());
        Assert.Equal("type", Assert.Single(callId.EnumerateObject()).Name);
        JsonElement name = toolProperties.GetProperty("name");
        Assert.Equal("string", name.GetProperty("type").GetString());
        Assert.Equal("type", Assert.Single(name.EnumerateObject()).Name);
        JsonElement arguments = toolProperties.GetProperty("arguments");
        Assert.Equal("object", arguments.GetProperty("type").GetString());
        Assert.Equal("type", Assert.Single(arguments.EnumerateObject()).Name);

        JsonElement text = branches[1];
        Assert.Equal("object", text.GetProperty("type").GetString());
        Assert.Equal(
            new[] { "type", "text" },
            text.GetProperty("required").EnumerateArray().Select(field => field.GetString()));
        Assert.False(text.GetProperty("additionalProperties").GetBoolean());
        JsonElement textProperties = text.GetProperty("properties");
        Assert.Equal("text", Assert.Single(
            textProperties.GetProperty("type").GetProperty("enum").EnumerateArray()).GetString());
        Assert.Equal("string", textProperties.GetProperty("text").GetProperty("type").GetString());

        Assert.DoesNotContain(AgentTurnFixture.Tool, options.AdditionalOptions["guidance_data"]);
        Assert.DoesNotContain(AgentTurnFixture.Note, options.AdditionalOptions["guidance_data"]);
    }

    [Fact]
    public void MalformedProposalIsClassifiedAsParseFailure()
    {
        AgentTurnFixture.Proposal malformed = new(
            AgentTurnFixture.ProposalKind.MalformedJson, null, null, null, null,
            AgentTurnFixture.ProposalFormat.MissingObjectClose);
        AgentTurnFixture.Result turn = Turn(
            AgentTurnFixture.Status.Invalid,
            AgentTurnFixture.InvalidReason.MalformedProposal,
            [AgentTurnFixture.ProposalKind.MalformedJson],
            1,
            0,
            []);

        LocalAgentProof.AgentFailure? failure = LocalAgentProof.ClassifyCaseFailure(
            turn, [malformed], AgentTurnFixture.Status.Success, AgentTurnFixture.InvalidReason.None,
            1, 1, [ValidProposal()], [ValidReceipt()]);

        Assert.Equal(LocalAgentProof.AgentFailure.ProposalParse, failure);
        Assert.Equal(
            AgentTurnFixture.ProposalFormat.MissingObjectClose,
            LocalAgentProof.ClassifyProposalFormat(turn, [malformed], [ValidProposal()]));
    }

    [Theory]
    [InlineData((int)AgentTurnFixture.ProposalFormat.MarkdownFence)]
    [InlineData((int)AgentTurnFixture.ProposalFormat.NonObjectPrefix)]
    public void ToolProposalWithNonObjectOutputReportsItsBoundedFormat(int formatNumber)
    {
        AgentTurnFixture.ProposalFormat format = (AgentTurnFixture.ProposalFormat)formatNumber;
        AgentTurnFixture.Proposal actual = new(
            AgentTurnFixture.ProposalKind.PlainText, null, null, null, null, format);
        AgentTurnFixture.Result turn = Turn(
            AgentTurnFixture.Status.MissingTool,
            AgentTurnFixture.InvalidReason.None,
            [AgentTurnFixture.ProposalKind.PlainText],
            1,
            0,
            []);

        LocalAgentProof.AgentFailure? failure = LocalAgentProof.ClassifyCaseFailure(
            turn, [actual], AgentTurnFixture.Status.Success, AgentTurnFixture.InvalidReason.None,
            1, 1, [ValidProposal()], [ValidReceipt()]);

        Assert.Equal(LocalAgentProof.AgentFailure.ProposalParse, failure);
        Assert.Equal(
            format,
            LocalAgentProof.ClassifyProposalFormat(turn, [actual], [ValidProposal()]));
    }

    [Fact]
    public void OrdinaryPlainTextRemainsMissingToolRatherThanParseSuccess()
    {
        AgentTurnFixture.Proposal actual = new(
            AgentTurnFixture.ProposalKind.PlainText, null, null, null, null,
            AgentTurnFixture.ProposalFormat.NonObjectPrefix);
        AgentTurnFixture.Result turn = Turn(
            AgentTurnFixture.Status.MissingTool,
            AgentTurnFixture.InvalidReason.None,
            [AgentTurnFixture.ProposalKind.PlainText],
            1,
            0,
            []);

        LocalAgentProof.AgentFailure? failure = LocalAgentProof.ClassifyCaseFailure(
            turn, [actual], AgentTurnFixture.Status.MissingTool, AgentTurnFixture.InvalidReason.None,
            1, 0, [new(AgentTurnFixture.ProposalKind.PlainText, null, null, null, null)], []);

        Assert.Null(failure);
        Assert.Equal(AgentTurnFixture.ProposalFormat.NonObjectPrefix, actual.Format);
        Assert.Empty(turn.Receipts);
    }

    [Fact]
    public void EmptyResponseIsClassifiedAsParseFailureWithEmptyFormat()
    {
        AgentTurnFixture.Proposal actual = new(
            AgentTurnFixture.ProposalKind.PlainText, null, null, null, null,
            AgentTurnFixture.ProposalFormat.Empty);
        AgentTurnFixture.Result turn = Turn(
            AgentTurnFixture.Status.Empty,
            AgentTurnFixture.InvalidReason.None,
            [AgentTurnFixture.ProposalKind.PlainText],
            1,
            0,
            []);
        AgentTurnFixture.Proposal expected = new(
            AgentTurnFixture.ProposalKind.PlainText, null, null, null, null);

        LocalAgentProof.AgentFailure? failure = LocalAgentProof.ClassifyCaseFailure(
            turn, [actual], AgentTurnFixture.Status.Empty, AgentTurnFixture.InvalidReason.None,
            1, 0, [expected], []);

        Assert.Equal(LocalAgentProof.AgentFailure.ProposalParse, failure);
        Assert.Equal(
            AgentTurnFixture.ProposalFormat.Empty,
            LocalAgentProof.ClassifyProposalFormat(turn, [actual], [expected]));
    }

    [Fact]
    public void ValidButWrongProposalIsClassifiedAsWitnessFailure()
    {
        AgentTurnFixture.Proposal actual = ValidProposal() with { Name = "unoffered_tool" };
        AgentTurnFixture.Result turn = Turn(
            AgentTurnFixture.Status.Invalid,
            AgentTurnFixture.InvalidReason.UnofferedTool,
            [AgentTurnFixture.ProposalKind.ToolCall],
            1,
            0,
            []);

        LocalAgentProof.AgentFailure? failure = LocalAgentProof.ClassifyCaseFailure(
            turn, [actual], AgentTurnFixture.Status.Invalid, AgentTurnFixture.InvalidReason.UnofferedTool,
            1, 0, [ValidProposal()], []);

        Assert.Equal(LocalAgentProof.AgentFailure.ProposalWitness, failure);
    }

    [Fact]
    public void UnexpectedDispatcherStateIsClassifiedAsOutcomeFailure()
    {
        AgentTurnFixture.Proposal proposal = ValidProposal();
        AgentTurnFixture.Result turn = Turn(
            AgentTurnFixture.Status.MissingTool,
            AgentTurnFixture.InvalidReason.None,
            [AgentTurnFixture.ProposalKind.ToolCall],
            1,
            1,
            [ValidReceipt()]);

        LocalAgentProof.AgentFailure? failure = LocalAgentProof.ClassifyCaseFailure(
            turn, [proposal], AgentTurnFixture.Status.Success, AgentTurnFixture.InvalidReason.None,
            1, 1, [proposal], [ValidReceipt()]);

        Assert.Equal(LocalAgentProof.AgentFailure.Outcome, failure);
    }

    [Fact]
    public void RequestMismatchIsClassifiedAsCountFailure()
    {
        AgentTurnFixture.Proposal proposal = ValidProposal();
        AgentTurnFixture.Result turn = Turn(
            AgentTurnFixture.Status.Success,
            AgentTurnFixture.InvalidReason.None,
            [AgentTurnFixture.ProposalKind.ToolCall],
            2,
            1,
            [ValidReceipt()]);

        LocalAgentProof.AgentFailure? failure = LocalAgentProof.ClassifyCaseFailure(
            turn, [proposal], AgentTurnFixture.Status.Success, AgentTurnFixture.InvalidReason.None,
            1, 1, [proposal], [ValidReceipt()]);

        Assert.Equal(LocalAgentProof.AgentFailure.Counts, failure);
    }

    [Fact]
    public void ReceiptMismatchIsClassifiedSeparately()
    {
        AgentTurnFixture.Proposal proposal = ValidProposal();
        AgentTurnFixture.Result turn = Turn(
            AgentTurnFixture.Status.Success,
            AgentTurnFixture.InvalidReason.None,
            [AgentTurnFixture.ProposalKind.ToolCall],
            1,
            1,
            []);

        LocalAgentProof.AgentFailure? failure = LocalAgentProof.ClassifyCaseFailure(
            turn, [proposal], AgentTurnFixture.Status.Success, AgentTurnFixture.InvalidReason.None,
            1, 1, [proposal], [ValidReceipt()]);

        Assert.Equal(LocalAgentProof.AgentFailure.Receipt, failure);
    }

    [Fact]
    public void ExceptionsAreReducedToBindingInferenceOrUnexpectedCategories()
    {
        Assert.Equal(
            LocalAgentProof.AgentFailure.Binding,
            LocalAgentProof.ClassifyException(false, new InvalidOperationException("synthetic prompt")));
        Assert.Equal(
            LocalAgentProof.AgentFailure.Inference,
            LocalAgentProof.ClassifyException(true, new InferenceFailedException()));
        Assert.Equal(
            LocalAgentProof.AgentFailure.Unexpected,
            LocalAgentProof.ClassifyException(true, new InvalidOperationException("synthetic prompt")));
    }

    [Fact]
    public async Task CaseAndCleanupFailuresKeepStageDiagnosticsAndBothExceptions()
    {
        Dictionary<string, double> result = new()
        {
            ["stage"] = 17,
            ["agent_case"] = (int)LocalAgentProof.AgentCase.Valid,
            ["agent_failure"] = (int)LocalAgentProof.AgentFailure.ProposalParse,
            ["agent_format"] = (int)AgentTurnFixture.ProposalFormat.InvalidJsonSyntax
        };
        InvalidOperationException operationFailure = new("synthetic operation");
        IOException cleanupFailure = new("synthetic cleanup");

        AggregateException failure = await Assert.ThrowsAsync<AggregateException>(() =>
            TrainedProof.CompleteWithCleanupAsync(
                Task.FromException(operationFailure),
                () =>
                {
                    LocalAgentProof.FinalizeCleanupResult(result, 17, operationFailed: true, cleanupFailed: true);
                    return Task.FromException(cleanupFailure);
                }));

        Assert.Equal(17, result["stage"]);
        Assert.Equal((int)LocalAgentProof.AgentCase.Valid, result["agent_case"]);
        Assert.Equal((int)LocalAgentProof.AgentFailure.ProposalParse, result["agent_failure"]);
        Assert.Equal((int)AgentTurnFixture.ProposalFormat.InvalidJsonSyntax, result["agent_format"]);
        Assert.Contains(operationFailure, failure.InnerExceptions);
        Assert.Contains(cleanupFailure, failure.InnerExceptions);
    }

    [Fact]
    public async Task CleanupOnlyFailureUsesCleanupStageWithoutCaseDiagnostics()
    {
        Dictionary<string, double> result = new() { ["stage"] = 17 };
        IOException cleanupFailure = new("synthetic cleanup");

        IOException failure = await Assert.ThrowsAsync<IOException>(() =>
            TrainedProof.CompleteWithCleanupAsync(
                Task.CompletedTask,
                () =>
                {
                    LocalAgentProof.FinalizeCleanupResult(result, 17, operationFailed: false, cleanupFailed: true);
                    return Task.FromException(cleanupFailure);
                }));

        Assert.Same(cleanupFailure, failure);
        Assert.Equal(18, result["stage"]);
        Assert.DoesNotContain("agent_case", result.Keys);
        Assert.DoesNotContain("agent_failure", result.Keys);
        Assert.DoesNotContain("agent_format", result.Keys);
    }

    private static AgentTurnFixture.Proposal ValidProposal() =>
        new(AgentTurnFixture.ProposalKind.ToolCall, null, "valid-1",
            AgentTurnFixture.Tool, AgentTurnFixture.Note);

    private static AgentTurnFixture.Receipt ValidReceipt() =>
        new("valid-1", AgentTurnFixture.Workspace, AgentTurnFixture.Note, AgentTurnFixture.Contents);

    private static AgentTurnFixture.Result Turn(
        AgentTurnFixture.Status status,
        AgentTurnFixture.InvalidReason reason,
        IReadOnlyList<AgentTurnFixture.ProposalKind> proposals,
        int requests,
        int invocations,
        IReadOnlyList<AgentTurnFixture.Receipt> receipts) =>
        new(status, null, receipts, reason, requests, invocations, proposals);
}
