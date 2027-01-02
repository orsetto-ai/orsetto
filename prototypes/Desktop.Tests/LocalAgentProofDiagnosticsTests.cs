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
        var result = new Dictionary<string, double>();

        LocalAgentProof.RecordFailure(
            result,
            (LocalAgentProof.AgentCase)caseNumber,
            (LocalAgentProof.AgentFailure)failureNumber);

        Assert.Equal(2, result.Count);
        Assert.Equal(caseNumber, result["agent_case"]);
        Assert.Equal(failureNumber, result["agent_failure"]);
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
    public void MalformedProposalIsClassifiedAsParseFailure()
    {
        AgentTurnFixture.Proposal malformed = new(
            AgentTurnFixture.ProposalKind.MalformedJson, null, null, null, null);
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
