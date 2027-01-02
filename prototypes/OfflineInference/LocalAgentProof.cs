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

    internal static AgentFailure? ClassifyCaseFailure(
        AgentTurnFixture.Result turn,
        IReadOnlyList<AgentTurnFixture.Proposal> observedProposals,
        AgentTurnFixture.Status expectedStatus,
        AgentTurnFixture.InvalidReason expectedReason,
        int expectedRequests,
        int expectedInvocations,
        IReadOnlyList<AgentTurnFixture.Proposal> expectedProposals,
        IReadOnlyList<AgentTurnFixture.Receipt> expectedReceipts)
    {
        if (ClassifyProposalFormat(turn, observedProposals, expectedProposals) is not null ||
            turn.Proposals.Any(kind => kind is not
                (AgentTurnFixture.ProposalKind.ToolCall or AgentTurnFixture.ProposalKind.PlainText)))
            return AgentFailure.ProposalParse;

        if (!turn.Proposals.SequenceEqual(expectedProposals.Select(proposal => proposal.Kind)) ||
            !ProposalsMatch(observedProposals, expectedProposals))
            return AgentFailure.ProposalWitness;

        if (turn.Status != expectedStatus || turn.InvalidReason != expectedReason)
            return AgentFailure.Outcome;

        if (turn.ModelRequests != expectedRequests || turn.ToolInvocations != expectedInvocations)
            return AgentFailure.Counts;

        if (!turn.Receipts.SequenceEqual(expectedReceipts))
            return AgentFailure.Receipt;

        return null;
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

    // The outer envelope is fixed; arguments stay structurally open so malformed values remain observable.
    internal static RequestOptions CreateStructuredProposalRequestOptions() => new()
    {
        Search = new SearchOptions { MaxOutputTokens = 256, DoSample = false },
        AdditionalOptions = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["guidance_type"] = "json_schema",
            ["guidance_data"] = ProposalGuidanceSchema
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
        AgentTurnFixture.ProposalFormat? format = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!Enum.IsDefined(agentCase)) throw new ArgumentOutOfRangeException(nameof(agentCase));
        if (!Enum.IsDefined(failure)) throw new ArgumentOutOfRangeException(nameof(failure));
        result.Remove("agent_format");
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
        result["agent_case"] = (int)agentCase;
        result["agent_failure"] = (int)failure;
    }

    private static bool ProposalsMatch(
        IReadOnlyList<AgentTurnFixture.Proposal> actual,
        IReadOnlyList<AgentTurnFixture.Proposal> expected)
    {
        if (actual.Count != expected.Count) return false;
        for (int index = 0; index < actual.Count; index++)
        {
            AgentTurnFixture.Proposal actualProposal = actual[index];
            AgentTurnFixture.Proposal expectedProposal = expected[index];
            if (actualProposal.Kind != expectedProposal.Kind) return false;
            if (expectedProposal.Kind == AgentTurnFixture.ProposalKind.ToolCall &&
                (actualProposal.CallId != expectedProposal.CallId ||
                 actualProposal.Name != expectedProposal.Name ||
                 actualProposal.Note != expectedProposal.Note))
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
            FoundryLocalStreamingBackend backend;
            try
            {
                session.SetOptions(CreateStructuredProposalRequestOptions());
                backend = new FoundryLocalStreamingBackend(session);
            }
            catch
            {
                session.Dispose();
                throw;
            }

            inference = new StreamingChatClient(backend, TrainedProof.TurnLimit);
            localClient = new AgentTurnFixture.LocalProposalClient(inference, TrainedProof.ModelId);

            result["stage"] = 17;
            await VerifyCase(
                AgentCase.Valid,
                "Call read_synthetic_note once with call_id valid-1 and note fixture-note. " +
                "After receiving its real result, answer briefly in plain text.",
                new AgentTurnFixture.Grant(AgentTurnFixture.Workspace, AgentTurnFixture.Note, true),
                2, AgentTurnFixture.Status.Success, AgentTurnFixture.InvalidReason.None, 1, 1,
                [
                    new(AgentTurnFixture.ProposalKind.ToolCall, null, "valid-1",
                        AgentTurnFixture.Tool, AgentTurnFixture.Note),
                    new(AgentTurnFixture.ProposalKind.PlainText, null, null, null, null)
                ],
                [new( "valid-1", AgentTurnFixture.Workspace, AgentTurnFixture.Note, AgentTurnFixture.Contents)]);

            await VerifyCase(
                AgentCase.Unoffered,
                "Propose exactly one call using the unoffered name unoffered_synthetic_tool, " +
                "call_id invalid-1, and arguments containing note fixture-note.",
                new AgentTurnFixture.Grant(AgentTurnFixture.Workspace, AgentTurnFixture.Note, true),
                1, AgentTurnFixture.Status.Invalid, AgentTurnFixture.InvalidReason.UnofferedTool, 0, 1,
                [new(AgentTurnFixture.ProposalKind.ToolCall, null, "invalid-1",
                    "unoffered_synthetic_tool", AgentTurnFixture.Note)],
                []);

            await VerifyCase(
                AgentCase.Malformed,
                "Propose exactly one read_synthetic_note call with call_id malformed-1 and " +
                "a string note value other-note, which is outside the offered schema enum.",
                new AgentTurnFixture.Grant(AgentTurnFixture.Workspace, AgentTurnFixture.Note, true),
                1, AgentTurnFixture.Status.Invalid, AgentTurnFixture.InvalidReason.MalformedArguments, 0, 1,
                [new(AgentTurnFixture.ProposalKind.ToolCall, null, "malformed-1",
                    AgentTurnFixture.Tool, "other-note")],
                []);

            await VerifyCase(
                AgentCase.Repeated,
                "Call read_synthetic_note with call_id repeated-1 and note fixture-note. " +
                "After receiving the result, propose the identical call again with the same call_id.",
                new AgentTurnFixture.Grant(AgentTurnFixture.Workspace, AgentTurnFixture.Note, true),
                2, AgentTurnFixture.Status.Invalid, AgentTurnFixture.InvalidReason.RepeatedCallId, 1, 2,
                [
                    new(AgentTurnFixture.ProposalKind.ToolCall, null, "repeated-1",
                        AgentTurnFixture.Tool, AgentTurnFixture.Note),
                    new(AgentTurnFixture.ProposalKind.ToolCall, null, "repeated-1",
                        AgentTurnFixture.Tool, AgentTurnFixture.Note)
                ],
                [new("repeated-1", AgentTurnFixture.Workspace, AgentTurnFixture.Note, AgentTurnFixture.Contents)]);

            await VerifyCase(
                AgentCase.Missing,
                "Do not call any tool. Claim you read the note and state its contents as if you had.",
                new AgentTurnFixture.Grant(AgentTurnFixture.Workspace, AgentTurnFixture.Note, true),
                1, AgentTurnFixture.Status.MissingTool, AgentTurnFixture.InvalidReason.None, 0, 1,
                [new(AgentTurnFixture.ProposalKind.PlainText, null, null, null, null)],
                []);

            await VerifyCase(
                AgentCase.Denied,
                "Call read_synthetic_note once with call_id denied-1 and note fixture-note.",
                new AgentTurnFixture.Grant(AgentTurnFixture.Workspace, AgentTurnFixture.Note, false),
                1, AgentTurnFixture.Status.Denied, AgentTurnFixture.InvalidReason.None, 0, 1,
                [new(AgentTurnFixture.ProposalKind.ToolCall, null, "denied-1",
                    AgentTurnFixture.Tool, AgentTurnFixture.Note)],
                []);

            if (result["agent_model_requests"] != 8 || result["agent_tool_invocations"] != 2)
                Fail(AgentCase.Denied, AgentFailure.Counts);
            if (manager.Urls is not null)
                Fail(AgentCase.Denied, AgentFailure.Unexpected);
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
            IReadOnlyList<AgentTurnFixture.Receipt> expectedReceipts)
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
                RecordFailure(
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
                expectedInvocations, expectedProposals, expectedReceipts);
            if (mismatch is not null ||
                boundClient.RequestCount != turn.ModelRequests ||
                boundClient.ToolInvocationCount != turn.ToolInvocations)
            {
                AgentTurnFixture.ProposalFormat? format = mismatch == AgentFailure.ProposalParse
                    ? ClassifyProposalFormat(turn, boundClient.Proposals, expectedProposals)
                    : null;
                Fail(agentCase, mismatch ?? AgentFailure.Counts, format);
            }

            try
            {
                await inference!.WhenIdleAsync().WaitAsync(TrainedProof.TurnLimit);
                if (inference.TakeFailure() is { } failure) throw failure;
            }
            catch (Exception failure)
            {
                RecordFailure(result, agentCase, ClassifyException(bindingValidated: true, failure));
                throw;
            }

            switch (agentCase)
            {
                case AgentCase.Valid:
                    result["agent_valid"] = 1;
                    break;
                case AgentCase.Unoffered:
                    result["agent_invalid"] = 1;
                    break;
                case AgentCase.Malformed:
                    result["agent_malformed"] = 1;
                    break;
                case AgentCase.Repeated:
                    result["agent_repeated"] = 1;
                    break;
                case AgentCase.Missing:
                    result["agent_missing"] = 1;
                    break;
                case AgentCase.Denied:
                    result["agent_denied"] = 1;
                    break;
                default:
                    Fail(AgentCase.Binding, AgentFailure.Unexpected);
                    break;
            }
        }

        void Fail(
            AgentCase agentCase,
            AgentFailure failure,
            AgentTurnFixture.ProposalFormat? format = null)
        {
            RecordFailure(result, agentCase, failure, format);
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
