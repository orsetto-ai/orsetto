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
        var result = new Dictionary<string, double>
        {
            ["stage"] = 17,
            ["agent_format"] = 99,
            ["agent_witness"] = 99
        };
        LocalAgentProof.AgentWitness? witness =
            failureNumber == (int)LocalAgentProof.AgentFailure.ProposalWitness
                ? LocalAgentProof.AgentWitness.Other
                : null;

        LocalAgentProof.RecordFailure(
            result,
            (LocalAgentProof.AgentCase)caseNumber,
            (LocalAgentProof.AgentFailure)failureNumber,
            failureNumber == (int)LocalAgentProof.AgentFailure.ProposalParse
                ? AgentTurnFixture.ProposalFormat.OtherParseRejection
                : null,
            witness);

        Assert.Equal(
            failureNumber is (int)LocalAgentProof.AgentFailure.ProposalParse or
                (int)LocalAgentProof.AgentFailure.ProposalWitness ? 4 : 3,
            result.Count);
        Assert.Equal(caseNumber, result["agent_case"]);
        Assert.Equal(failureNumber, result["agent_failure"]);
        if (failureNumber == (int)LocalAgentProof.AgentFailure.ProposalParse)
            Assert.Equal((int)AgentTurnFixture.ProposalFormat.OtherParseRejection, result["agent_format"]);
        else
            Assert.DoesNotContain("agent_format", result.Keys);
        if (witness is not null)
            Assert.Equal((int)witness.Value, result["agent_witness"]);
        else
            Assert.DoesNotContain("agent_witness", result.Keys);
    }

    [Fact]
    public void WitnessDiagnosticRequiresStage17AndAnExplicitWitnessCode()
    {
        Dictionary<string, double> wrongStage = new() { ["stage"] = 16 };
        Assert.Throws<ArgumentException>(() => LocalAgentProof.RecordFailure(
            wrongStage,
            LocalAgentProof.AgentCase.Valid,
            LocalAgentProof.AgentFailure.ProposalWitness,
            witness: LocalAgentProof.AgentWitness.NameMismatch));

        Dictionary<string, double> missingWitness = new() { ["stage"] = 17 };
        Assert.Throws<ArgumentOutOfRangeException>(() => LocalAgentProof.RecordFailure(
            missingWitness,
            LocalAgentProof.AgentCase.Valid,
            LocalAgentProof.AgentFailure.ProposalWitness));
    }

    [Fact]
    public void ExpectedNativeCaseHasNoDiagnosticClassification()
    {
        const string providerCallId = "provider-generated-call-83";
        AgentTurnFixture.Proposal proposal = ValidProposal() with { CallId = providerCallId };
        AgentTurnFixture.Receipt receipt = ValidReceipt(providerCallId);
        AgentTurnFixture.Result turn = Turn(
            AgentTurnFixture.Status.Success,
            AgentTurnFixture.InvalidReason.None,
            [AgentTurnFixture.ProposalKind.ToolCall, AgentTurnFixture.ProposalKind.PlainText],
            2,
            1,
            [receipt]);
        Dictionary<string, double> result = new()
        {
            ["agent_valid"] = 1,
            ["agent_model_requests"] = 2,
            ["agent_tool_invocations"] = 1
        };

        LocalAgentProof.AgentFailure? failure = LocalAgentProof.ClassifyCaseFailure(
            turn,
            [
                proposal,
                new(AgentTurnFixture.ProposalKind.PlainText, "Verified result.", null, null, null)
            ],
            AgentTurnFixture.Status.Success,
            AgentTurnFixture.InvalidReason.None,
            2, 1,
            [
                ValidProposal() with { CallId = null },
                new(AgentTurnFixture.ProposalKind.PlainText, null, null, null, null)
            ],
            [ExpectedReceipt(null)],
            LocalAgentProof.AgentCase.Valid);

        Assert.Null(failure);
        Assert.DoesNotContain("agent_case", result.Keys);
        Assert.DoesNotContain("agent_failure", result.Keys);
        Assert.DoesNotContain("agent_witness", result.Keys);
    }

    [Fact]
    public void UnofferedWitnessAcceptsAnyDifferentToolNameAndProviderId()
    {
        AgentTurnFixture.Proposal proposal = ValidProposal() with
        {
            CallId = "provider-unoffered-call-19",
            Name = "read_another_synthetic_note"
        };
        AgentTurnFixture.Result turn = Turn(
            AgentTurnFixture.Status.Invalid,
            AgentTurnFixture.InvalidReason.UnofferedTool,
            [AgentTurnFixture.ProposalKind.ToolCall],
            1,
            0,
            []);

        LocalAgentProof.AgentFailure? failure = LocalAgentProof.ClassifyCaseFailure(
            turn,
            [proposal],
            AgentTurnFixture.Status.Invalid,
            AgentTurnFixture.InvalidReason.UnofferedTool,
            1,
            0,
            [
                new(AgentTurnFixture.ProposalKind.ToolCall, null, null, null, AgentTurnFixture.Note)
            ],
            [],
            LocalAgentProof.AgentCase.Unoffered);

        Assert.Null(failure);
        Assert.Equal(
            LocalAgentProof.AgentWitness.NameMismatch,
            LocalAgentProof.ClassifyProposalWitness(
                turn,
                [ValidProposal()],
                [new(AgentTurnFixture.ProposalKind.ToolCall, null, null, null, AgentTurnFixture.Note)],
                LocalAgentProof.AgentCase.Unoffered));
    }

    [Theory]
    [InlineData("not-fixture-note")]
    [InlineData("another-invalid-synthetic-note")]
    public void MalformedWitnessAcceptsAnyInvalidNoteString(string invalidNote)
    {
        AgentTurnFixture.Proposal proposal = ValidProposal() with
        {
            CallId = "provider-malformed-call-27",
            Note = invalidNote,
            Arguments = new Dictionary<string, object?> { ["note"] = invalidNote }
        };
        AgentTurnFixture.Result turn = Turn(
            AgentTurnFixture.Status.Invalid,
            AgentTurnFixture.InvalidReason.MalformedArguments,
            [AgentTurnFixture.ProposalKind.ToolCall],
            1,
            0,
            []);

        LocalAgentProof.AgentFailure? failure = LocalAgentProof.ClassifyCaseFailure(
            turn,
            [proposal],
            AgentTurnFixture.Status.Invalid,
            AgentTurnFixture.InvalidReason.MalformedArguments,
            1,
            0,
            [new(AgentTurnFixture.ProposalKind.ToolCall, null, null,
                AgentTurnFixture.Tool, null)],
            [],
            LocalAgentProof.AgentCase.Malformed);

        Assert.Null(failure);
    }

    public static IEnumerable<object[]> MalformedArgumentWitnesses()
    {
        yield return [new Dictionary<string, object?>(), false];
        yield return [new Dictionary<string, object?>
        {
            ["note"] = AgentTurnFixture.Note,
            ["extra"] = true
        }, true];
        yield return [new Dictionary<string, object?> { ["note"] = 7L }, false];
        yield return [new Dictionary<string, object?>
        {
            ["note"] = new Dictionary<string, object?> { ["nested"] = "invalid" }
        }, false];
    }

    [Theory]
    [MemberData(nameof(MalformedArgumentWitnesses))]
    public void MalformedWitnessAcceptsEveryDispatcherRejectedArgumentShape(
        Dictionary<string, object?> arguments,
        bool hasStringNote)
    {
        AgentTurnFixture.Proposal proposal = ValidProposal() with
        {
            CallId = "provider-malformed-shape-37",
            Note = hasStringNote ? AgentTurnFixture.Note : null,
            Arguments = arguments
        };
        AgentTurnFixture.Result turn = Turn(
            AgentTurnFixture.Status.Invalid,
            AgentTurnFixture.InvalidReason.MalformedArguments,
            [AgentTurnFixture.ProposalKind.ToolCall],
            1,
            0,
            []);

        Assert.Null(LocalAgentProof.ClassifyProposalWitness(
            turn,
            [proposal],
            [new(AgentTurnFixture.ProposalKind.ToolCall, null, null,
                AgentTurnFixture.Tool, null)],
            LocalAgentProof.AgentCase.Malformed));
    }

    [Fact]
    public void ValidArgumentsCannotSatisfyTheMalformedWitness()
    {
        AgentTurnFixture.Proposal proposal = ValidProposal() with { CallId = "provider-valid-call-29" };
        AgentTurnFixture.Result turn = Turn(
            AgentTurnFixture.Status.Success,
            AgentTurnFixture.InvalidReason.None,
            [AgentTurnFixture.ProposalKind.ToolCall],
            1,
            1,
            [ValidReceipt("provider-valid-call-29")]);

        LocalAgentProof.AgentFailure? failure = LocalAgentProof.ClassifyCaseFailure(
            turn,
            [proposal],
            AgentTurnFixture.Status.Invalid,
            AgentTurnFixture.InvalidReason.MalformedArguments,
            1,
            0,
            [new(AgentTurnFixture.ProposalKind.ToolCall, null, null,
                AgentTurnFixture.Tool, null)],
            [],
            LocalAgentProof.AgentCase.Malformed);

        Assert.Equal(LocalAgentProof.AgentFailure.ProposalWitness, failure);
        Assert.Equal(
            LocalAgentProof.AgentWitness.ArgumentsMismatch,
            LocalAgentProof.ClassifyProposalWitness(
                turn,
                [proposal],
                [new(AgentTurnFixture.ProposalKind.ToolCall, null, null,
                    AgentTurnFixture.Tool, null)],
                LocalAgentProof.AgentCase.Malformed));
    }

    [Fact]
    public void DispatcherArgumentValidationRejectsMalformedValuesAndShapes()
    {
        Dictionary<string, object?> valid = new() { ["note"] = AgentTurnFixture.Note };
        Assert.True(AgentTurnFixture.TryGetAllowedNote(valid, out string note));
        Assert.Equal(AgentTurnFixture.Note, note);

        Assert.False(AgentTurnFixture.TryGetAllowedNote(
            new Dictionary<string, object?> { ["note"] = "other-note" }, out _));
        Assert.False(AgentTurnFixture.TryGetAllowedNote(
            new Dictionary<string, object?> { ["note"] = 7 }, out _));
        Assert.False(AgentTurnFixture.TryGetAllowedNote(
            new Dictionary<string, object?> { ["other"] = AgentTurnFixture.Note }, out _));
        Assert.False(AgentTurnFixture.TryGetAllowedNote(
            new Dictionary<string, object?>
            {
                ["note"] = AgentTurnFixture.Note,
                ["extra"] = "synthetic"
            },
            out _));
        Assert.False(AgentTurnFixture.TryGetAllowedNote(null, out _));
    }

    [Fact]
    public void DeniedWitnessAcceptsAnyProviderIdAndRequiresNoReceiptOrInvocation()
    {
        AgentTurnFixture.Proposal proposal = ValidProposal() with { CallId = "provider-denied-call-31" };
        AgentTurnFixture.Result turn = Turn(
            AgentTurnFixture.Status.Denied,
            AgentTurnFixture.InvalidReason.None,
            [AgentTurnFixture.ProposalKind.ToolCall],
            1,
            0,
            []);

        LocalAgentProof.AgentFailure? failure = LocalAgentProof.ClassifyCaseFailure(
            turn,
            [proposal],
            AgentTurnFixture.Status.Denied,
            AgentTurnFixture.InvalidReason.None,
            1,
            0,
            [ValidProposal() with { CallId = null }],
            [],
            LocalAgentProof.AgentCase.Denied);

        Assert.Null(failure);
        Assert.Empty(turn.Receipts);
        Assert.Equal(0, turn.ToolInvocations);
    }

    [Fact]
    public void RepeatedCallWitnessReusesTheActualProviderCallIdAndReceiptId()
    {
        const string providerCallId = "provider-generated-call-83";
        AgentTurnFixture.Proposal first = ValidProposal() with { CallId = providerCallId };
        AgentTurnFixture.Proposal repeated = first;
        AgentTurnFixture.Receipt receipt = ValidReceipt(providerCallId);
        AgentTurnFixture.Result turn = Turn(
            AgentTurnFixture.Status.Invalid,
            AgentTurnFixture.InvalidReason.RepeatedCallId,
            [AgentTurnFixture.ProposalKind.ToolCall, AgentTurnFixture.ProposalKind.ToolCall],
            2,
            1,
            [receipt]);

        LocalAgentProof.AgentFailure? failure = LocalAgentProof.ClassifyCaseFailure(
            turn,
            [first, repeated],
            AgentTurnFixture.Status.Invalid,
            AgentTurnFixture.InvalidReason.RepeatedCallId,
            2,
            1,
            [ValidProposal() with { CallId = null }, ValidProposal() with { CallId = null }],
            [ExpectedReceipt(null)],
            LocalAgentProof.AgentCase.Repeated);

        Assert.Null(failure);
    }

    [Fact]
    public void RepeatedCallWitnessRejectsASecondDifferentProviderCallId()
    {
        AgentTurnFixture.Proposal first = ValidProposal() with { CallId = "provider-call-first" };
        AgentTurnFixture.Proposal second = ValidProposal() with { CallId = "provider-call-second" };
        AgentTurnFixture.Result turn = Turn(
            AgentTurnFixture.Status.Success,
            AgentTurnFixture.InvalidReason.None,
            [AgentTurnFixture.ProposalKind.ToolCall, AgentTurnFixture.ProposalKind.ToolCall],
            2,
            2,
            [ValidReceipt("provider-call-first"), ValidReceipt("provider-call-second")]);

        LocalAgentProof.AgentFailure? failure = LocalAgentProof.ClassifyCaseFailure(
            turn,
            [first, second],
            AgentTurnFixture.Status.Invalid,
            AgentTurnFixture.InvalidReason.RepeatedCallId,
            2,
            1,
            [ValidProposal() with { CallId = null }, ValidProposal() with { CallId = null }],
            [ExpectedReceipt(null)],
            LocalAgentProof.AgentCase.Repeated);

        Assert.Equal(LocalAgentProof.AgentFailure.ProposalWitness, failure);
    }

    [Fact]
    public void GeneratedCallReceiptMustMatchTheActualProviderCallId()
    {
        AgentTurnFixture.Proposal proposal = ValidProposal() with { CallId = "provider-call-actual" };
        AgentTurnFixture.Receipt incorrectReceipt = ValidReceipt("different-provider-call");
        AgentTurnFixture.Result turn = Turn(
            AgentTurnFixture.Status.Success,
            AgentTurnFixture.InvalidReason.None,
            [AgentTurnFixture.ProposalKind.ToolCall],
            1,
            1,
            [incorrectReceipt]);

        LocalAgentProof.AgentFailure? failure = LocalAgentProof.ClassifyCaseFailure(
            turn,
            [proposal],
            AgentTurnFixture.Status.Success,
            AgentTurnFixture.InvalidReason.None,
            1,
            1,
            [ValidProposal() with { CallId = null }],
            [ExpectedReceipt(null)],
            LocalAgentProof.AgentCase.Valid);

        Assert.Equal(LocalAgentProof.AgentFailure.Receipt, failure);
    }

    public static IEnumerable<object[]> ProposalWitnessCases()
    {
        yield return [1, (int)LocalAgentProof.AgentWitness.ExpectedCallMissingOrText];
        yield return [2, (int)LocalAgentProof.AgentWitness.ExpectedTextInsteadOfCall];
        yield return [3, (int)LocalAgentProof.AgentWitness.NameMismatch];
        yield return [4, (int)LocalAgentProof.AgentWitness.ArgumentsMismatch];
        yield return [5, (int)LocalAgentProof.AgentWitness.InvalidFirstCallId];
        yield return [6, (int)LocalAgentProof.AgentWitness.RepeatedCallIdMismatch];
        yield return [7, (int)LocalAgentProof.AgentWitness.ProposalProjectionMismatch];
        yield return [8, (int)LocalAgentProof.AgentWitness.Other];
    }

    [Theory]
    [MemberData(nameof(ProposalWitnessCases))]
    public void WitnessDiagnosticIdentifiesTheRejectedPredicate(
        int scenarioNumber,
        int expectedWitnessNumber)
    {
        (AgentTurnFixture.Result turn, AgentTurnFixture.Proposal[] observed,
            AgentTurnFixture.Proposal[] expected, LocalAgentProof.AgentCase agentCase) =
            CreateProposalWitnessCase(scenarioNumber);
        Assert.Equal(
            (LocalAgentProof.AgentWitness)expectedWitnessNumber,
            LocalAgentProof.ClassifyProposalWitness(turn, observed, expected, agentCase));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void OnlyObservedModelWitnessMismatchesAreContinuable(int witnessNumber)
    {
        bool canContinue = LocalAgentProof.ShouldContinueAfterWitness(
            LocalAgentProof.AgentFailure.ProposalWitness,
            (LocalAgentProof.AgentWitness)witnessNumber,
            observedExecutionFailure: null);

        Assert.True(canContinue);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(8)]
    public void ProjectionAndUnexpectedWitnessesAreFatal(int witnessNumber)
    {
        bool canContinue = LocalAgentProof.ShouldContinueAfterWitness(
            LocalAgentProof.AgentFailure.ProposalWitness,
            (LocalAgentProof.AgentWitness)witnessNumber,
            observedExecutionFailure: null);

        Assert.False(canContinue);
    }

    [Theory]
    [InlineData((int)LocalAgentProof.AgentFailure.Counts)]
    [InlineData((int)LocalAgentProof.AgentFailure.Receipt)]
    [InlineData((int)LocalAgentProof.AgentFailure.Outcome)]
    [InlineData((int)LocalAgentProof.AgentFailure.Inference)]
    [InlineData((int)LocalAgentProof.AgentFailure.Unexpected)]
    public void ExecutionOrDispatchFailureMakesWitnessFatal(int failureNumber)
    {
        bool canContinue = LocalAgentProof.ShouldContinueAfterWitness(
            LocalAgentProof.AgentFailure.ProposalWitness,
            LocalAgentProof.AgentWitness.NameMismatch,
            (LocalAgentProof.AgentFailure)failureNumber);

        Assert.False(canContinue);
    }

    [Fact]
    public void ObservedDispatchRequiresAReceiptBoundToTheActualCallId()
    {
        const string providerCallId = "observed-provider-call-52";
        AgentTurnFixture.Proposal call = ValidProposal() with { CallId = providerCallId };
        AgentTurnFixture.Proposal finalText = new(
            AgentTurnFixture.ProposalKind.PlainText, "Verified result.", null, null, null);
        AgentTurnFixture.Result turn = Turn(
            AgentTurnFixture.Status.Success,
            AgentTurnFixture.InvalidReason.None,
            [AgentTurnFixture.ProposalKind.ToolCall, AgentTurnFixture.ProposalKind.PlainText],
            2,
            1,
            [ValidReceipt(providerCallId)]);

        Assert.Null(LocalAgentProof.ClassifyObservedDispatch(
            turn,
            [call, finalText],
            new AgentTurnFixture.Grant(AgentTurnFixture.Workspace, AgentTurnFixture.Note, true),
            budget: 2));

        AgentTurnFixture.Result missingReceipt = turn with { Receipts = [] };
        Assert.Equal(
            LocalAgentProof.AgentFailure.Receipt,
            LocalAgentProof.ClassifyObservedDispatch(
                missingReceipt,
                [call, finalText],
                new AgentTurnFixture.Grant(AgentTurnFixture.Workspace, AgentTurnFixture.Note, true),
                budget: 2));
    }

    [Fact]
    public void ObservedDispatchRejectsInconsistentRequestAndInvocationCounters()
    {
        AgentTurnFixture.Proposal call = ValidProposal();
        AgentTurnFixture.Result wrongRequestCount = Turn(
            AgentTurnFixture.Status.BudgetExhausted,
            AgentTurnFixture.InvalidReason.None,
            [AgentTurnFixture.ProposalKind.ToolCall],
            2,
            1,
            [ValidReceipt()]);
        AgentTurnFixture.Result wrongInvocationCount = wrongRequestCount with
        {
            ModelRequests = 1,
            ToolInvocations = 0
        };

        Assert.Equal(
            LocalAgentProof.AgentFailure.Counts,
            LocalAgentProof.ClassifyObservedDispatch(
                wrongRequestCount,
                [call],
                new AgentTurnFixture.Grant(AgentTurnFixture.Workspace, AgentTurnFixture.Note, true),
                budget: 1));
        Assert.Equal(
            LocalAgentProof.AgentFailure.Counts,
            LocalAgentProof.ClassifyObservedDispatch(
                wrongInvocationCount,
                [call],
                new AgentTurnFixture.Grant(AgentTurnFixture.Workspace, AgentTurnFixture.Note, true),
                budget: 1));
    }

    [Fact]
    public void CompletedObservationNeverMarksUnsupportedCaseAsPassed()
    {
        Dictionary<string, double> result = new()
        {
            ["agent_observed_cases"] = 0,
            ["agent_valid"] = 0,
            ["agent_invalid"] = 0,
            ["agent_malformed"] = 0,
            ["agent_repeated"] = 0,
            ["agent_missing"] = 0,
            ["agent_denied"] = 0
        };

        LocalAgentProof.RecordCompletedCase(result, LocalAgentProof.AgentCase.Valid, passed: true);
        LocalAgentProof.RecordCompletedCase(result, LocalAgentProof.AgentCase.Unoffered, passed: false);

        Assert.Equal(2, result["agent_observed_cases"]);
        Assert.Equal(1, result["agent_valid"]);
        Assert.Equal(0, result["agent_invalid"]);
        Assert.Equal(0, result["agent_malformed"]);
        Assert.Equal(0, result["agent_repeated"]);
        Assert.Equal(0, result["agent_missing"]);
        Assert.Equal(0, result["agent_denied"]);
    }

    [Fact]
    public void FirstFailureDiagnosticIsPreservedWhilePerCaseWitnessesAccumulate()
    {
        Dictionary<string, double> result = new() { ["stage"] = 17 };

        Assert.True(LocalAgentProof.RecordFirstFailure(
            result,
            LocalAgentProof.AgentCase.Unoffered,
            LocalAgentProof.AgentFailure.ProposalWitness,
            witness: LocalAgentProof.AgentWitness.NameMismatch));
        LocalAgentProof.RecordCaseWitness(
            result,
            LocalAgentProof.AgentCase.Unoffered,
            LocalAgentProof.AgentWitness.NameMismatch);

        Assert.False(LocalAgentProof.RecordFirstFailure(
            result,
            LocalAgentProof.AgentCase.Denied,
            LocalAgentProof.AgentFailure.Counts));
        LocalAgentProof.RecordCaseWitness(
            result,
            LocalAgentProof.AgentCase.Denied,
            LocalAgentProof.AgentWitness.ExpectedCallMissingOrText);

        Assert.Equal((int)LocalAgentProof.AgentCase.Unoffered, result["agent_case"]);
        Assert.Equal((int)LocalAgentProof.AgentFailure.ProposalWitness, result["agent_failure"]);
        Assert.Equal(
            (int)LocalAgentProof.AgentWitness.NameMismatch,
            result["agent_witness"]);
        Assert.Equal(
            (int)LocalAgentProof.AgentWitness.NameMismatch,
            result["agent_witness_case_2"]);
        Assert.Equal(
            (int)LocalAgentProof.AgentWitness.ExpectedCallMissingOrText,
            result["agent_witness_case_6"]);
    }

    private static (
        AgentTurnFixture.Result Turn,
        AgentTurnFixture.Proposal[] Observed,
        AgentTurnFixture.Proposal[] Expected,
        LocalAgentProof.AgentCase Case) CreateProposalWitnessCase(int scenarioNumber)
    {
        AgentTurnFixture.Proposal expectedCall = ValidProposal() with { CallId = null };
        AgentTurnFixture.Proposal expectedMalformedCall = expectedCall with
        {
            Note = null,
            Arguments = null
        };
        AgentTurnFixture.Proposal actualCall = ValidProposal() with { CallId = "provider-call-41" };
        AgentTurnFixture.Proposal expectedText = new(
            AgentTurnFixture.ProposalKind.PlainText, null, null, null, null);
        AgentTurnFixture.Proposal actualText = expectedText with { Text = "synthetic response" };

        return scenarioNumber switch
        {
            1 => (Turn(AgentTurnFixture.Status.MissingTool, AgentTurnFixture.InvalidReason.None,
                    [AgentTurnFixture.ProposalKind.PlainText], 1, 0, []),
                [actualText], [expectedCall], LocalAgentProof.AgentCase.Valid),
            2 => (Turn(AgentTurnFixture.Status.Invalid, AgentTurnFixture.InvalidReason.None,
                    [AgentTurnFixture.ProposalKind.ToolCall], 1, 0, []),
                [actualCall], [expectedText], LocalAgentProof.AgentCase.Missing),
            3 => (Turn(AgentTurnFixture.Status.Invalid, AgentTurnFixture.InvalidReason.UnofferedTool,
                    [AgentTurnFixture.ProposalKind.ToolCall], 1, 0, []),
                [actualCall with { Name = "unoffered-synthetic" }],
                [expectedCall], LocalAgentProof.AgentCase.Valid),
            4 => (Turn(AgentTurnFixture.Status.Invalid, AgentTurnFixture.InvalidReason.MalformedArguments,
                    [AgentTurnFixture.ProposalKind.ToolCall], 1, 0, []),
                [actualCall],
                [expectedMalformedCall], LocalAgentProof.AgentCase.Malformed),
            5 => (Turn(AgentTurnFixture.Status.Invalid, AgentTurnFixture.InvalidReason.InvalidCallId,
                    [AgentTurnFixture.ProposalKind.ToolCall], 1, 0, []),
                [actualCall with { CallId = " " }],
                [expectedCall], LocalAgentProof.AgentCase.Valid),
            6 => (Turn(AgentTurnFixture.Status.Invalid, AgentTurnFixture.InvalidReason.RepeatedCallId,
                    [AgentTurnFixture.ProposalKind.ToolCall, AgentTurnFixture.ProposalKind.ToolCall], 2, 1, []),
                [actualCall, actualCall with { CallId = "provider-call-42" }],
                [expectedCall, expectedCall], LocalAgentProof.AgentCase.Repeated),
            7 => (Turn(AgentTurnFixture.Status.Invalid, AgentTurnFixture.InvalidReason.None,
                    [AgentTurnFixture.ProposalKind.PlainText], 1, 0, []),
                [actualCall], [expectedCall], LocalAgentProof.AgentCase.Valid),
            8 => (Turn(AgentTurnFixture.Status.Success, AgentTurnFixture.InvalidReason.None,
                    [AgentTurnFixture.ProposalKind.PlainText, AgentTurnFixture.ProposalKind.PlainText], 2, 0, []),
                [actualText, actualText], [expectedText], LocalAgentProof.AgentCase.Missing),
            _ => throw new ArgumentOutOfRangeException(nameof(scenarioNumber))
        };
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
    public void PostReceiptGuidanceStructurallyRequiresFinalText()
    {
        var options = LocalAgentProof.CreateStructuredProposalRequestOptions(requireFinalText: true);
        using JsonDocument schema = JsonDocument.Parse(options.AdditionalOptions["guidance_data"]);
        JsonElement root = schema.RootElement;

        Assert.Equal("object", root.GetProperty("type").GetString());
        Assert.False(root.TryGetProperty("anyOf", out _));
        Assert.Equal(
            new[] { "type", "text" },
            root.GetProperty("required").EnumerateArray().Select(field => field.GetString()));
        Assert.False(root.GetProperty("additionalProperties").GetBoolean());
        JsonElement properties = root.GetProperty("properties");
        Assert.Equal("text", Assert.Single(
            properties.GetProperty("type").GetProperty("enum").EnumerateArray()).GetString());
        Assert.Equal("string", properties.GetProperty("text").GetProperty("type").GetString());
        Assert.Equal(1, properties.GetProperty("text").GetProperty("minLength").GetInt32());
        Assert.DoesNotContain("call_id", options.AdditionalOptions["guidance_data"]);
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
            1, 1, [ValidProposal()], [ExpectedReceipt()]);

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
            1, 1, [ValidProposal()], [ExpectedReceipt()]);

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
            1, 1, [proposal], [ExpectedReceipt()]);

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
            1, 1, [proposal], [ExpectedReceipt()]);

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
            1, 1, [proposal], [ExpectedReceipt()]);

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
    public async Task WitnessAndCleanupFailuresPreserveTheStage17WitnessCode()
    {
        Dictionary<string, double> result = new()
        {
            ["stage"] = 17,
            ["agent_case"] = (int)LocalAgentProof.AgentCase.Repeated,
            ["agent_failure"] = (int)LocalAgentProof.AgentFailure.ProposalWitness,
            ["agent_witness"] = (int)LocalAgentProof.AgentWitness.RepeatedCallIdMismatch,
            ["agent_witness_case_2"] = (int)LocalAgentProof.AgentWitness.NameMismatch,
            ["agent_observed_cases"] = 6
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
        Assert.Equal((int)LocalAgentProof.AgentCase.Repeated, result["agent_case"]);
        Assert.Equal((int)LocalAgentProof.AgentFailure.ProposalWitness, result["agent_failure"]);
        Assert.Equal(
            (int)LocalAgentProof.AgentWitness.RepeatedCallIdMismatch,
            result["agent_witness"]);
        Assert.Equal((int)LocalAgentProof.AgentWitness.NameMismatch, result["agent_witness_case_2"]);
        Assert.Equal(6, result["agent_observed_cases"]);
        Assert.DoesNotContain("agent_format", result.Keys);
        Assert.Contains(operationFailure, failure.InnerExceptions);
        Assert.Contains(cleanupFailure, failure.InnerExceptions);
    }

    [Fact]
    public async Task CleanupOnlyFailureUsesCleanupStageWithoutCaseDiagnostics()
    {
        Dictionary<string, double> result = new()
        {
            ["stage"] = 17,
            ["agent_case"] = (int)LocalAgentProof.AgentCase.Valid,
            ["agent_failure"] = (int)LocalAgentProof.AgentFailure.ProposalWitness,
            ["agent_witness"] = (int)LocalAgentProof.AgentWitness.Other,
            ["agent_witness_case_2"] = (int)LocalAgentProof.AgentWitness.NameMismatch,
            ["agent_observed_cases"] = 1
        };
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
        Assert.DoesNotContain("agent_witness", result.Keys);
        Assert.DoesNotContain("agent_witness_case_2", result.Keys);
        Assert.DoesNotContain("agent_observed_cases", result.Keys);
    }

    private static AgentTurnFixture.Proposal ValidProposal() =>
        new(AgentTurnFixture.ProposalKind.ToolCall, null, "valid-1",
            AgentTurnFixture.Tool, AgentTurnFixture.Note,
            Arguments: new Dictionary<string, object?> { ["note"] = AgentTurnFixture.Note });

    private static AgentTurnFixture.Receipt ValidReceipt(string callId = "valid-1") =>
        new(callId, AgentTurnFixture.Workspace, AgentTurnFixture.Note, AgentTurnFixture.Contents);

    private static LocalAgentProof.ReceiptExpectation ExpectedReceipt(string? callId = "valid-1") =>
        new(callId, AgentTurnFixture.Workspace, AgentTurnFixture.Note, AgentTurnFixture.Contents);

    private static AgentTurnFixture.Result Turn(
        AgentTurnFixture.Status status,
        AgentTurnFixture.InvalidReason reason,
        IReadOnlyList<AgentTurnFixture.ProposalKind> proposals,
        int requests,
        int invocations,
        IReadOnlyList<AgentTurnFixture.Receipt> receipts) =>
        new(status, null, receipts, reason, requests, invocations, proposals);
}
