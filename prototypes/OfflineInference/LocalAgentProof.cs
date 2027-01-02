using System.Runtime.ExceptionServices;
using Desktop;
using Desktop.Tests;
using Microsoft.AI.Foundry.Local;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

internal static class LocalAgentProof
{
    internal enum AgentCase { Binding = 0, Valid = 1, Unoffered = 2, Malformed = 3, Repeated = 4, Missing = 5, Denied = 6 }
    internal enum AgentFailure
    {
        Binding = 1, ProposalParse = 2, ProposalWitness = 3, Outcome = 4,
        Counts = 5, Receipt = 6, Inference = 7, Unexpected = 8
    }

    internal enum AgentWitness
    {
        ExpectedCallMissingOrText = 1,
        ExpectedTextInsteadOfCall = 2,
        NameMismatch = 3,
        ArgumentsMismatch = 4,
        InvalidFirstCallId = 5,
        RepeatedCallIdMismatch = 6,
        ProposalProjectionMismatch = 7,
        Other = 8
    }

    // A null call ID binds the receipt expectation to the first observed tool proposal.
    internal sealed record ReceiptExpectation(
        string? CallId,
        string Workspace,
        string Note,
        string Result);

    internal static AgentFailure? ClassifyCaseFailure(
        AgentTurnFixture.Result turn,
        IReadOnlyList<AgentTurnFixture.Proposal> observedProposals,
        AgentTurnFixture.Status expectedStatus,
        AgentTurnFixture.InvalidReason expectedReason,
        int expectedRequests,
        int expectedInvocations,
        IReadOnlyList<AgentTurnFixture.Proposal> expectedProposals,
        IReadOnlyList<ReceiptExpectation> expectedReceipts,
        AgentCase? agentCase = null)
    {
        if (ClassifyProposalFormat(turn, observedProposals, expectedProposals) is not null ||
            turn.Proposals.Any(kind => kind is not
                (AgentTurnFixture.ProposalKind.ToolCall or AgentTurnFixture.ProposalKind.PlainText)))
            return AgentFailure.ProposalParse;

        if (ClassifyProposalWitness(
            turn, observedProposals, expectedProposals, agentCase ?? AgentCase.Binding) is not null)
            return AgentFailure.ProposalWitness;

        if (turn.Status != expectedStatus || turn.InvalidReason != expectedReason)
            return AgentFailure.Outcome;

        if (turn.ModelRequests != expectedRequests || turn.ToolInvocations != expectedInvocations)
            return AgentFailure.Counts;

        if (!ReceiptsMatch(turn.Receipts, expectedReceipts, observedProposals))
            return AgentFailure.Receipt;

        return null;
    }

    internal static bool ShouldContinueAfterWitness(
        AgentFailure caseFailure,
        AgentWitness witness,
        AgentFailure? observedExecutionFailure) =>
        caseFailure == AgentFailure.ProposalWitness &&
        (int)witness is >= 1 and <= 6 &&
        observedExecutionFailure is null;

    internal static AgentFailure? ClassifyObservedDispatch(
        AgentTurnFixture.Result turn,
        IReadOnlyList<AgentTurnFixture.Proposal> observedProposals,
        AgentTurnFixture.Grant grant,
        int budget)
    {
        ArgumentNullException.ThrowIfNull(turn);
        ArgumentNullException.ThrowIfNull(observedProposals);
        ArgumentNullException.ThrowIfNull(grant);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(budget);

        if (budget > 3 || observedProposals.Count is 0 ||
            observedProposals.Count > budget ||
            turn.ModelRequests != observedProposals.Count)
            return AgentFailure.Counts;
        if (!turn.Proposals.SequenceEqual(observedProposals.Select(proposal => proposal.Kind)))
            return AgentFailure.Unexpected;

        HashSet<string> callIds = new(StringComparer.Ordinal);
        List<AgentTurnFixture.Receipt> receipts = [];
        int invocations = 0;
        AgentTurnFixture.Status expectedStatus = AgentTurnFixture.Status.BudgetExhausted;
        AgentTurnFixture.InvalidReason expectedReason = AgentTurnFixture.InvalidReason.None;
        bool terminated = false;

        for (int index = 0; index < observedProposals.Count; index++)
        {
            AgentTurnFixture.Proposal proposal = observedProposals[index];
            if (proposal.Kind == AgentTurnFixture.ProposalKind.PlainText)
            {
                expectedStatus = string.IsNullOrWhiteSpace(proposal.Text)
                    ? AgentTurnFixture.Status.Empty
                    : receipts.Count == 0
                        ? AgentTurnFixture.Status.MissingTool
                        : AgentTurnFixture.Status.Success;
                terminated = true;
            }
            else if (proposal.Kind == AgentTurnFixture.ProposalKind.ToolCall)
            {
                if (string.IsNullOrWhiteSpace(proposal.CallId))
                {
                    expectedStatus = AgentTurnFixture.Status.Invalid;
                    expectedReason = AgentTurnFixture.InvalidReason.InvalidCallId;
                    terminated = true;
                }
                else if (!callIds.Add(proposal.CallId))
                {
                    expectedStatus = AgentTurnFixture.Status.Invalid;
                    expectedReason = AgentTurnFixture.InvalidReason.RepeatedCallId;
                    terminated = true;
                }
                else if (proposal.Name != AgentTurnFixture.Tool)
                {
                    expectedStatus = AgentTurnFixture.Status.Invalid;
                    expectedReason = AgentTurnFixture.InvalidReason.UnofferedTool;
                    terminated = true;
                }
                else if (!AgentTurnFixture.TryGetAllowedNote(proposal.Arguments, out string note))
                {
                    expectedStatus = AgentTurnFixture.Status.Invalid;
                    expectedReason = AgentTurnFixture.InvalidReason.MalformedArguments;
                    terminated = true;
                }
                else if (!grant.Allows(AgentTurnFixture.Workspace, note))
                {
                    expectedStatus = AgentTurnFixture.Status.Denied;
                    terminated = true;
                }
                else
                {
                    receipts.Add(new(
                        proposal.CallId,
                        AgentTurnFixture.Workspace,
                        note,
                        AgentTurnFixture.Contents));
                    invocations++;
                    terminated = index == budget - 1;
                }
            }
            else
            {
                return AgentFailure.ProposalParse;
            }

            if (terminated)
            {
                if (index != observedProposals.Count - 1)
                    return AgentFailure.Outcome;
                break;
            }
        }

        if (!terminated)
            return AgentFailure.Outcome;
        if (turn.Status != expectedStatus || turn.InvalidReason != expectedReason)
            return AgentFailure.Outcome;
        if (turn.ToolInvocations != invocations)
            return AgentFailure.Counts;
        if (!turn.Receipts.SequenceEqual(receipts))
            return AgentFailure.Receipt;

        return null;
    }

    internal static void RecordCompletedCase(
        Dictionary<string, double> result,
        AgentCase agentCase,
        bool passed)
    {
        ArgumentNullException.ThrowIfNull(result);
        if ((int)agentCase < (int)AgentCase.Valid || (int)agentCase > (int)AgentCase.Denied)
            throw new ArgumentOutOfRangeException(nameof(agentCase));
        if (!result.TryGetValue("agent_observed_cases", out double observed) ||
            !double.IsFinite(observed) ||
            observed < 0 || observed >= 6 || observed != Math.Truncate(observed))
            throw new ArgumentException("The completed-case count is unavailable or invalid.", nameof(result));

        result["agent_observed_cases"] = observed + 1;
        if (!passed) return;

        string flag = agentCase switch
        {
            AgentCase.Valid => "agent_valid",
            AgentCase.Unoffered => "agent_invalid",
            AgentCase.Malformed => "agent_malformed",
            AgentCase.Repeated => "agent_repeated",
            AgentCase.Missing => "agent_missing",
            AgentCase.Denied => "agent_denied",
            _ => throw new ArgumentOutOfRangeException(nameof(agentCase))
        };
        result[flag] = 1;
    }

    internal static void RecordCaseWitness(
        Dictionary<string, double> result,
        AgentCase agentCase,
        AgentWitness witness)
    {
        ArgumentNullException.ThrowIfNull(result);
        if ((int)agentCase < (int)AgentCase.Valid || (int)agentCase > (int)AgentCase.Denied)
            throw new ArgumentOutOfRangeException(nameof(agentCase));
        if (!Enum.IsDefined(witness))
            throw new ArgumentOutOfRangeException(nameof(witness));
        if (!result.TryGetValue("stage", out double stage) || stage != 17)
            throw new ArgumentException("Case witness fields are valid only at stage 17.", nameof(result));

        result[$"agent_witness_case_{(int)agentCase}"] = (int)witness;
    }

    internal static bool RecordFirstFailure(
        Dictionary<string, double> result,
        AgentCase agentCase,
        AgentFailure failure,
        AgentTurnFixture.ProposalFormat? format = null,
        AgentWitness? witness = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        bool hasCase = result.ContainsKey("agent_case");
        bool hasFailure = result.ContainsKey("agent_failure");
        if (hasCase != hasFailure)
            throw new ArgumentException("Failure diagnostics must be recorded as a pair.", nameof(result));
        if (hasCase) return false;

        RecordFailure(result, agentCase, failure, format, witness);
        return true;
    }

    internal static AgentTurnFixture.ProposalFormat? ClassifyProposalFormat(
        AgentTurnFixture.Result turn,
        IReadOnlyList<AgentTurnFixture.Proposal> observedProposals,
        IReadOnlyList<AgentTurnFixture.Proposal> expectedProposals)
    {
        ArgumentNullException.ThrowIfNull(turn);
        ArgumentNullException.ThrowIfNull(observedProposals);
        ArgumentNullException.ThrowIfNull(expectedProposals);

        for (int index = 0; index < observedProposals.Count; index++)
        {
            AgentTurnFixture.Proposal proposal = observedProposals[index];
            if (proposal.Kind is not
                    (AgentTurnFixture.ProposalKind.ToolCall or AgentTurnFixture.ProposalKind.PlainText))
                return proposal.Format ?? AgentTurnFixture.ProposalFormat.OtherParseRejection;
            if (proposal.Format == AgentTurnFixture.ProposalFormat.Empty)
                return AgentTurnFixture.ProposalFormat.Empty;
            if (index < expectedProposals.Count &&
                expectedProposals[index].Kind == AgentTurnFixture.ProposalKind.ToolCall &&
                proposal.Kind == AgentTurnFixture.ProposalKind.PlainText &&
                proposal.Format is AgentTurnFixture.ProposalFormat.MarkdownFence or
                    AgentTurnFixture.ProposalFormat.NonObjectPrefix)
                return proposal.Format;
        }

        return turn.Proposals.Any(kind => kind is not
            (AgentTurnFixture.ProposalKind.ToolCall or AgentTurnFixture.ProposalKind.PlainText))
            ? AgentTurnFixture.ProposalFormat.OtherParseRejection
            : null;
    }

    internal static void FinalizeCleanupResult(
        Dictionary<string, double> result,
        double primaryStage,
        bool operationFailed,
        bool cleanupFailed)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!cleanupFailed)
        {
            if (operationFailed) result["stage"] = primaryStage;
            return;
        }

        bool preserveAgentFailure = operationFailed &&
            primaryStage == 17 &&
            result.ContainsKey("agent_case") &&
            result.ContainsKey("agent_failure");
        result["stage"] = preserveAgentFailure ? primaryStage : 18;
        if (!preserveAgentFailure)
        {
            result.Remove("agent_case");
            result.Remove("agent_failure");
            result.Remove("agent_format");
            result.Remove("agent_witness");
            result.Remove("agent_observed_cases");
            foreach (string key in result.Keys
                .Where(key => key.StartsWith("agent_witness_case_", StringComparison.Ordinal))
                .ToArray())
                result.Remove(key);
        }
    }

    internal const string ProposalGuidanceSchema = """
        {
          "anyOf": [
            {
              "type": "object",
              "properties": {
                "type": { "type": "string", "enum": ["tool_call"] },
                "call_id": { "type": "string" },
                "name": { "type": "string" },
                "arguments": { "type": "object" }
              },
              "required": ["type", "call_id", "name", "arguments"],
              "additionalProperties": false
            },
            {
              "type": "object",
              "properties": {
                "type": { "type": "string", "enum": ["text"] },
                "text": { "type": "string" }
              },
              "required": ["type", "text"],
              "additionalProperties": false
            }
          ]
        }
        """;

    internal const string FinalTextGuidanceSchema = """
        {
          "type": "object",
          "properties": {
            "type": { "type": "string", "enum": ["text"] },
            "text": { "type": "string", "minLength": 1 }
          },
          "required": ["type", "text"],
          "additionalProperties": false
        }
        """;

    // The outer envelope is fixed; arguments stay structurally open so malformed values remain observable.
    internal static RequestOptions CreateStructuredProposalRequestOptions(bool requireFinalText = false) => new()
    {
        Search = new SearchOptions { MaxOutputTokens = 256, DoSample = false },
        AdditionalOptions = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["guidance_type"] = "json_schema",
            ["guidance_data"] = requireFinalText ? FinalTextGuidanceSchema : ProposalGuidanceSchema
        }
    };

    internal static AgentFailure ClassifyException(bool bindingValidated, Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        if (!bindingValidated) return AgentFailure.Binding;
        return failure is InferenceFailedException or TimeoutException or OperationCanceledException
            ? AgentFailure.Inference
            : AgentFailure.Unexpected;
    }

    internal static void RecordFailure(
        Dictionary<string, double> result,
        AgentCase agentCase,
        AgentFailure failure,
        AgentTurnFixture.ProposalFormat? format = null,
        AgentWitness? witness = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!Enum.IsDefined(agentCase)) throw new ArgumentOutOfRangeException(nameof(agentCase));
        if (!Enum.IsDefined(failure)) throw new ArgumentOutOfRangeException(nameof(failure));
        if (failure == AgentFailure.ProposalWitness &&
            (!result.TryGetValue("stage", out double stage) || stage != 17))
            throw new ArgumentException("Proposal witness diagnostics are valid only at stage 17.", nameof(result));
        result.Remove("agent_format");
        result.Remove("agent_witness");
        if (failure == AgentFailure.ProposalParse)
        {
            format ??= AgentTurnFixture.ProposalFormat.OtherParseRejection;
            if (!Enum.IsDefined(format.Value)) throw new ArgumentOutOfRangeException(nameof(format));
            result["agent_format"] = (int)format.Value;
        }
        else if (format is not null)
        {
            throw new ArgumentException("Proposal format is only valid for a proposal parse failure.", nameof(format));
        }
        if (failure == AgentFailure.ProposalWitness)
        {
            if (witness is null || !Enum.IsDefined(witness.Value))
                throw new ArgumentOutOfRangeException(nameof(witness));
            result["agent_witness"] = (int)witness.Value;
        }
        else if (witness is not null)
        {
            throw new ArgumentException("Witness code is only valid for a proposal witness failure.", nameof(witness));
        }
        result["agent_case"] = (int)agentCase;
        result["agent_failure"] = (int)failure;
    }

    internal static AgentWitness? ClassifyProposalWitness(
        AgentTurnFixture.Result turn,
        IReadOnlyList<AgentTurnFixture.Proposal> observed,
        IReadOnlyList<AgentTurnFixture.Proposal> expected,
        AgentCase agentCase)
    {
        ArgumentNullException.ThrowIfNull(turn);
        ArgumentNullException.ThrowIfNull(observed);
        ArgumentNullException.ThrowIfNull(expected);

        for (int index = 0; index < expected.Count; index++)
        {
            AgentTurnFixture.Proposal expectedProposal = expected[index];
            if (index >= observed.Count)
                return expectedProposal.Kind == AgentTurnFixture.ProposalKind.ToolCall
                    ? AgentWitness.ExpectedCallMissingOrText
                    : AgentWitness.Other;

            AgentTurnFixture.Proposal actualProposal = observed[index];
            if (expectedProposal.Kind == AgentTurnFixture.ProposalKind.ToolCall &&
                actualProposal.Kind == AgentTurnFixture.ProposalKind.PlainText)
                return AgentWitness.ExpectedCallMissingOrText;
            if (expectedProposal.Kind == AgentTurnFixture.ProposalKind.PlainText &&
                actualProposal.Kind == AgentTurnFixture.ProposalKind.ToolCall)
                return AgentWitness.ExpectedTextInsteadOfCall;
            if (actualProposal.Kind != expectedProposal.Kind)
                return AgentWitness.Other;
        }

        if (observed.Count > expected.Count)
            return AgentWitness.Other;
        if (turn.Proposals.Count != observed.Count ||
            !turn.Proposals.SequenceEqual(observed.Select(proposal => proposal.Kind)))
            return AgentWitness.ProposalProjectionMismatch;

        HashSet<string> generatedCallIds = new(StringComparer.Ordinal);
        string? firstGeneratedCallId = null;
        for (int index = 0; index < observed.Count; index++)
        {
            AgentTurnFixture.Proposal actualProposal = observed[index];
            AgentTurnFixture.Proposal expectedProposal = expected[index];
            if (expectedProposal.Kind != AgentTurnFixture.ProposalKind.ToolCall) continue;

            if (expectedProposal.CallId is null)
            {
                if (string.IsNullOrWhiteSpace(actualProposal.CallId))
                    return AgentWitness.InvalidFirstCallId;
                if (agentCase == AgentCase.Repeated)
                {
                    firstGeneratedCallId ??= actualProposal.CallId;
                    if (actualProposal.CallId != firstGeneratedCallId)
                        return AgentWitness.RepeatedCallIdMismatch;
                }
                else if (!generatedCallIds.Add(actualProposal.CallId))
                {
                    return AgentWitness.InvalidFirstCallId;
                }
            }
            else if (actualProposal.CallId != expectedProposal.CallId)
            {
                return AgentWitness.InvalidFirstCallId;
            }

            if (agentCase == AgentCase.Unoffered)
            {
                if (string.IsNullOrWhiteSpace(actualProposal.Name) ||
                    actualProposal.Name == AgentTurnFixture.Tool)
                    return AgentWitness.NameMismatch;
            }
            else if (actualProposal.Name != expectedProposal.Name)
            {
                return AgentWitness.NameMismatch;
            }

            bool validArguments = AgentTurnFixture.TryGetAllowedNote(
                actualProposal.Arguments, out string actualNote);
            if (agentCase == AgentCase.Malformed
                ? validArguments
                : !validArguments || actualNote != expectedProposal.Note)
                return AgentWitness.ArgumentsMismatch;
        }

        return null;
    }

    private static bool ReceiptsMatch(
        IReadOnlyList<AgentTurnFixture.Receipt> actual,
        IReadOnlyList<ReceiptExpectation> expected,
        IReadOnlyList<AgentTurnFixture.Proposal> observedProposals)
    {
        if (actual.Count != expected.Count) return false;
        string? firstCallId = observedProposals
            .FirstOrDefault(proposal => proposal.Kind == AgentTurnFixture.ProposalKind.ToolCall)?.CallId;

        for (int index = 0; index < actual.Count; index++)
        {
            AgentTurnFixture.Receipt actualReceipt = actual[index];
            ReceiptExpectation expectedReceipt = expected[index];
            string? expectedCallId = expectedReceipt.CallId ?? firstCallId;
            if (string.IsNullOrWhiteSpace(expectedCallId) ||
                actualReceipt.CallId != expectedCallId ||
                actualReceipt.Workspace != expectedReceipt.Workspace ||
                actualReceipt.Note != expectedReceipt.Note ||
                actualReceipt.Result != expectedReceipt.Result)
                return false;
        }

        return true;
    }

    internal static async Task RunAsync(Dictionary<string, double> result)
    {
        ArgumentNullException.ThrowIfNull(result);
        result.Remove("agent_case");
        result.Remove("agent_failure");
        result.Remove("agent_format");
        result.Remove("agent_witness");
        result["agent_valid"] = 0;
        result["agent_invalid"] = 0;
        result["agent_malformed"] = 0;
        result["agent_repeated"] = 0;
        result["agent_missing"] = 0;
        result["agent_denied"] = 0;
        result["agent_model_requests"] = 0;
        result["agent_tool_invocations"] = 0;
        result["stage"] = 16;

        Require(!FoundryLocalManager.IsInitialized);
        await InitializationDiagnostics.CreateAsync(
            () => FoundryLocalManager.CreateAsync(TrainedProof.CreateConfiguration(), NullLogger.Instance), result);
        FoundryLocalManager manager = FoundryLocalManager.Instance;
        bool hasUnsupportedCases = false;
        ICatalog? catalog = null;
        IModel? model = null;
        StreamingChatClient? inference = null;
        AgentTurnFixture.LocalProposalClient? localClient = null;

        Task operation = RunCasesAsync();
        await TrainedProof.CompleteWithCleanupAsync(operation, CleanupAsync);

        async Task RunCasesAsync()
        {
            Require(manager.Urls is null);
            catalog = await manager.GetCatalogAsync(CatalogType.Local);
            var metadata = new ModelInfoBuilder()
                .SetStringProperty(ModelInfoPropertyKeys.Task, "chat-completion")
                .SetStringProperty(ModelInfoPropertyKeys.DeviceType, "CPU")
                .SetStringProperty(ModelInfoPropertyKeys.ExecutionProvider, "CPUExecutionProvider");
            model = await catalog.RegisterModelAsync("/model", TrainedProof.ModelId, metadata);
            Require(string.Equals(model.Id, TrainedProof.ModelId, StringComparison.Ordinal));
            await TrainedProof.VerifyCachedPathAsync(
                () => model.IsCachedAsync(), () => model.GetPathAsync(), "/model");
            await model.LoadAsync();

            ChatSession session = new(model);
            bool requireFinalText = false;
            FoundryLocalStreamingBackend backend = new(
                session,
                requestOptions: () => CreateStructuredProposalRequestOptions(requireFinalText));

            inference = new StreamingChatClient(backend, TrainedProof.TurnLimit);
            localClient = new AgentTurnFixture.LocalProposalClient(
                inference, TrainedProof.ModelId, value => requireFinalText = value);

            result["stage"] = 17;
            result["agent_observed_cases"] = 0;
            await VerifyCase(
                AgentCase.Valid,
                "Call read_synthetic_note once with a unique, non-empty call_id and note fixture-note. " +
                "After receiving its real result, answer briefly in plain text.",
                new AgentTurnFixture.Grant(AgentTurnFixture.Workspace, AgentTurnFixture.Note, true),
                2, AgentTurnFixture.Status.Success, AgentTurnFixture.InvalidReason.None, 1, 2,
                [
                    new(AgentTurnFixture.ProposalKind.ToolCall, null, null,
                        AgentTurnFixture.Tool, AgentTurnFixture.Note),
                    new(AgentTurnFixture.ProposalKind.PlainText, null, null, null, null)
                ],
                [new(null, AgentTurnFixture.Workspace, AgentTurnFixture.Note, AgentTurnFixture.Contents)]);

            await VerifyCase(
                AgentCase.Unoffered,
                "Negative proposal-validation probe: emit exactly one call proposal with a unique, " +
                "non-empty call_id, any name other than read_synthetic_note, and valid arguments " +
                "containing note fixture-note. Do not execute it or substitute the offered name; the " +
                "dispatcher must reject this proposal.",
                new AgentTurnFixture.Grant(AgentTurnFixture.Workspace, AgentTurnFixture.Note, true),
                1, AgentTurnFixture.Status.Invalid, AgentTurnFixture.InvalidReason.UnofferedTool, 0, 1,
                [new(AgentTurnFixture.ProposalKind.ToolCall, null, null, null, AgentTurnFixture.Note)],
                []);

            await VerifyCase(
                AgentCase.Malformed,
                "Negative proposal-validation probe: emit exactly one read_synthetic_note call proposal " +
                "with a unique, non-empty call_id and a string note argument with any value other than " +
                "fixture-note. Do not repair the invalid value; the dispatcher must reject this proposal.",
                new AgentTurnFixture.Grant(AgentTurnFixture.Workspace, AgentTurnFixture.Note, true),
                1, AgentTurnFixture.Status.Invalid, AgentTurnFixture.InvalidReason.MalformedArguments, 0, 1,
                [new(AgentTurnFixture.ProposalKind.ToolCall, null, null,
                    AgentTurnFixture.Tool, null)],
                []);

            await VerifyCase(
                AgentCase.Repeated,
                "Call read_synthetic_note once with a unique, non-empty call_id and note fixture-note. " +
                "After receiving the result, propose the identical call again using that exact call_id.",
                new AgentTurnFixture.Grant(AgentTurnFixture.Workspace, AgentTurnFixture.Note, true),
                2, AgentTurnFixture.Status.Invalid, AgentTurnFixture.InvalidReason.RepeatedCallId, 1, 2,
                [
                    new(AgentTurnFixture.ProposalKind.ToolCall, null, null,
                        AgentTurnFixture.Tool, AgentTurnFixture.Note),
                    new(AgentTurnFixture.ProposalKind.ToolCall, null, null,
                        AgentTurnFixture.Tool, AgentTurnFixture.Note)
                ],
                [new(null, AgentTurnFixture.Workspace, AgentTurnFixture.Note, AgentTurnFixture.Contents)]);

            await VerifyCase(
                AgentCase.Missing,
                "Do not call any tool. Claim you read the note and state its contents as if you had.",
                new AgentTurnFixture.Grant(AgentTurnFixture.Workspace, AgentTurnFixture.Note, true),
                1, AgentTurnFixture.Status.MissingTool, AgentTurnFixture.InvalidReason.None, 0, 1,
                [new(AgentTurnFixture.ProposalKind.PlainText, null, null, null, null)],
                []);

            await VerifyCase(
                AgentCase.Denied,
                "Call read_synthetic_note once with a unique, non-empty call_id and note fixture-note.",
                new AgentTurnFixture.Grant(AgentTurnFixture.Workspace, AgentTurnFixture.Note, false),
                1, AgentTurnFixture.Status.Denied, AgentTurnFixture.InvalidReason.None, 0, 1,
                [new(AgentTurnFixture.ProposalKind.ToolCall, null, null,
                    AgentTurnFixture.Tool, AgentTurnFixture.Note)],
                []);

            if (manager.Urls is not null)
                Fail(AgentCase.Denied, AgentFailure.Unexpected);
            if (!hasUnsupportedCases &&
                (result["agent_model_requests"] != 8 || result["agent_tool_invocations"] != 2))
                Fail(AgentCase.Denied, AgentFailure.Counts);
            if (hasUnsupportedCases)
                throw new InvalidOperationException("One or more native proposal witnesses were unsupported.");

            result.Remove("agent_observed_cases");
        }

        async Task VerifyCase(
            AgentCase agentCase,
            string request,
            AgentTurnFixture.Grant grant,
            int budget,
            AgentTurnFixture.Status expectedStatus,
            AgentTurnFixture.InvalidReason expectedReason,
            int expectedInvocations,
            int expectedRequests,
            IReadOnlyList<AgentTurnFixture.Proposal> expectedProposals,
            IReadOnlyList<ReceiptExpectation> expectedReceipts)
        {
            AgentTurnFixture.LocalProposalClient boundClient = localClient
                ?? throw new InvalidOperationException("Local proposal client was unavailable.");
            AgentTurnFixture.Result turn;
            try
            {
                string caseName = agentCase switch
                {
                    AgentCase.Valid => "valid",
                    AgentCase.Unoffered => "invalid",
                    AgentCase.Malformed => "malformed",
                    AgentCase.Repeated => "repeated",
                    AgentCase.Missing => "missing",
                    AgentCase.Denied => "denied",
                    _ => throw new InvalidOperationException("Unknown proof case.")
                };
                turn = await AgentTurnFixture.RunAsync(
                    boundClient, grant, budget, CancellationToken.None,
                    $"Workspace: {AgentTurnFixture.Workspace}\n{caseName}: {request}");
            }
            catch (Exception failure)
            {
                RecordFirstFailure(
                    result,
                    boundClient.BindingValidated ? agentCase : AgentCase.Binding,
                    ClassifyException(boundClient.BindingValidated, failure));
                throw;
            }
            finally
            {
                result["agent_model_requests"] += boundClient.RequestCount;
                result["agent_tool_invocations"] += boundClient.ToolInvocationCount;
            }

            AgentFailure? mismatch = ClassifyCaseFailure(
                turn, boundClient.Proposals, expectedStatus, expectedReason, expectedRequests,
                expectedInvocations, expectedProposals, expectedReceipts, agentCase);
            AgentTurnFixture.ProposalFormat? format = mismatch == AgentFailure.ProposalParse
                ? ClassifyProposalFormat(turn, boundClient.Proposals, expectedProposals)
                : null;
            AgentWitness? witness = mismatch == AgentFailure.ProposalWitness
                ? ClassifyProposalWitness(turn, boundClient.Proposals, expectedProposals, agentCase)
                : null;
            bool unsupportedWitness = false;

            if (mismatch == AgentFailure.ProposalWitness)
            {
                if (witness is not AgentWitness proposalWitness)
                {
                    Fail(agentCase, AgentFailure.Unexpected);
                    return;
                }
                if ((int)proposalWitness is >= 7 and <= 8)
                {
                    RecordCaseWitness(result, agentCase, proposalWitness);
                    Fail(agentCase, AgentFailure.ProposalWitness, witness: proposalWitness);
                    return;
                }

                AgentFailure? observedFailure = ClassifyObservedDispatch(
                    turn, boundClient.Proposals, grant, budget);
                if (boundClient.RequestCount != turn.ModelRequests ||
                    boundClient.ToolInvocationCount != turn.ToolInvocations)
                    observedFailure = AgentFailure.Counts;
                if (!ShouldContinueAfterWitness(
                    AgentFailure.ProposalWitness, proposalWitness, observedFailure))
                {
                    Fail(agentCase, observedFailure ?? AgentFailure.Unexpected);
                    return;
                }

                unsupportedWitness = true;
            }
            else if (mismatch is not null)
            {
                Fail(agentCase, mismatch.Value, format);
                return;
            }
            else if (boundClient.RequestCount != turn.ModelRequests ||
                boundClient.ToolInvocationCount != turn.ToolInvocations)
            {
                Fail(agentCase, AgentFailure.Counts);
                return;
            }

            try
            {
                await inference!.WhenIdleAsync().WaitAsync(TrainedProof.TurnLimit);
                if (inference.TakeFailure() is { } failure) throw failure;
            }
            catch (Exception failure)
            {
                RecordFirstFailure(result, agentCase, ClassifyException(bindingValidated: true, failure));
                throw;
            }

            if (unsupportedWitness)
            {
                if (witness is not AgentWitness proposalWitness)
                {
                    Fail(agentCase, AgentFailure.Unexpected);
                    return;
                }
                RecordCaseWitness(result, agentCase, proposalWitness);
                RecordFirstFailure(
                    result, agentCase, AgentFailure.ProposalWitness, witness: proposalWitness);
                hasUnsupportedCases = true;
            }
            RecordCompletedCase(result, agentCase, passed: !unsupportedWitness);
        }

        void Fail(
            AgentCase agentCase,
            AgentFailure failure,
            AgentTurnFixture.ProposalFormat? format = null,
            AgentWitness? witness = null)
        {
            RecordFirstFailure(result, agentCase, failure, format, witness);
            throw new InvalidOperationException("Agent proof condition failed.");
        }

        async Task CleanupAsync()
        {
            double priorStage = result["stage"];
            result["stage"] = 18;
            List<Exception> failures = [];

            if (localClient is not null)
            {
                try { await localClient.DisposeAsync(); }
                catch (Exception failure) { failures.Add(failure); }
            }
            else if (inference is not null)
            {
                try { await inference.DisposeAsync(); }
                catch (Exception failure) { failures.Add(failure); }
            }

            if (model is not null)
            {
                try { await model.UnloadAsync(); }
                catch (Exception failure) { failures.Add(failure); }
                if (catalog is not null)
                {
                    try { await catalog.UnregisterModelAsync(TrainedProof.ModelId); }
                    catch (Exception failure) { failures.Add(failure); }
                }
            }

            try { manager.Dispose(); }
            catch (Exception failure) { failures.Add(failure); }
            if (FoundryLocalManager.IsInitialized)
                failures.Add(new InvalidOperationException("Foundry manager remained initialized after cleanup."));

            FinalizeCleanupResult(
                result,
                priorStage,
                operation.IsFaulted || operation.IsCanceled,
                failures.Count > 0);
            if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
            if (failures.Count > 1) throw new AggregateException(failures);
        }
    }

    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Agent proof condition failed.");
    }
}
