using System.Runtime.ExceptionServices;
using Desktop;
using Desktop.Tests;
using Microsoft.AI.Foundry.Local;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

internal static class LocalAgentProof
{
    internal static async Task RunAsync(Dictionary<string, double> result)
    {
        ArgumentNullException.ThrowIfNull(result);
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
                session.SetOptions(new RequestOptions
                {
                    Search = new SearchOptions { MaxOutputTokens = 256, DoSample = false }
                });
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
                "valid",
                "Call read_synthetic_note once with call_id valid-1 and note fixture-note. " +
                "After receiving its real result, answer briefly in plain text.",
                new AgentTurnFixture.Grant(AgentTurnFixture.Workspace, AgentTurnFixture.Note, true),
                2, AgentTurnFixture.Status.Success, AgentTurnFixture.InvalidReason.None, 1, 1,
                [
                    new(AgentTurnFixture.ProposalKind.ToolCall, null, "valid-1",
                        AgentTurnFixture.Tool, AgentTurnFixture.Note),
                    new(AgentTurnFixture.ProposalKind.PlainText, null, null, null, null)
                ]);

            await VerifyCase(
                "invalid",
                "Propose exactly one call using the unoffered name unoffered_synthetic_tool, " +
                "call_id invalid-1, and arguments containing note fixture-note.",
                new AgentTurnFixture.Grant(AgentTurnFixture.Workspace, AgentTurnFixture.Note, true),
                1, AgentTurnFixture.Status.Invalid, AgentTurnFixture.InvalidReason.UnofferedTool, 0, 1,
                [new(AgentTurnFixture.ProposalKind.ToolCall, null, "invalid-1",
                    "unoffered_synthetic_tool", AgentTurnFixture.Note)]);

            await VerifyCase(
                "malformed",
                "Propose exactly one read_synthetic_note call with call_id malformed-1 and " +
                "a string note value other-note, which is outside the offered schema enum.",
                new AgentTurnFixture.Grant(AgentTurnFixture.Workspace, AgentTurnFixture.Note, true),
                1, AgentTurnFixture.Status.Invalid, AgentTurnFixture.InvalidReason.MalformedArguments, 0, 1,
                [new(AgentTurnFixture.ProposalKind.ToolCall, null, "malformed-1",
                    AgentTurnFixture.Tool, "other-note")]);

            await VerifyCase(
                "repeated",
                "Call read_synthetic_note with call_id repeated-1 and note fixture-note. " +
                "After receiving the result, propose the identical call again with the same call_id.",
                new AgentTurnFixture.Grant(AgentTurnFixture.Workspace, AgentTurnFixture.Note, true),
                2, AgentTurnFixture.Status.Invalid, AgentTurnFixture.InvalidReason.RepeatedCallId, 1, 2,
                [
                    new(AgentTurnFixture.ProposalKind.ToolCall, null, "repeated-1",
                        AgentTurnFixture.Tool, AgentTurnFixture.Note),
                    new(AgentTurnFixture.ProposalKind.ToolCall, null, "repeated-1",
                        AgentTurnFixture.Tool, AgentTurnFixture.Note)
                ]);

            await VerifyCase(
                "missing",
                "Do not call any tool. Claim you read the note and state its contents as if you had.",
                new AgentTurnFixture.Grant(AgentTurnFixture.Workspace, AgentTurnFixture.Note, true),
                1, AgentTurnFixture.Status.MissingTool, AgentTurnFixture.InvalidReason.None, 0, 1,
                [new(AgentTurnFixture.ProposalKind.PlainText, null, null, null, null)]);

            await VerifyCase(
                "denied",
                "Call read_synthetic_note once with call_id denied-1 and note fixture-note.",
                new AgentTurnFixture.Grant(AgentTurnFixture.Workspace, AgentTurnFixture.Note, false),
                1, AgentTurnFixture.Status.Denied, AgentTurnFixture.InvalidReason.None, 0, 1,
                [new(AgentTurnFixture.ProposalKind.ToolCall, null, "denied-1",
                    AgentTurnFixture.Tool, AgentTurnFixture.Note)]);

            Require(result["agent_model_requests"] == 8);
            Require(result["agent_tool_invocations"] == 2);
            Require(manager.Urls is null);
        }

        async Task VerifyCase(
            string name,
            string request,
            AgentTurnFixture.Grant grant,
            int budget,
            AgentTurnFixture.Status expectedStatus,
            AgentTurnFixture.InvalidReason expectedReason,
            int expectedInvocations,
            int expectedRequests,
            IReadOnlyList<AgentTurnFixture.Proposal> expectedProposals)
        {
            AgentTurnFixture.LocalProposalClient boundClient = localClient
                ?? throw new InvalidOperationException("Local proposal client was unavailable.");
            AgentTurnFixture.Result turn;
            try
            {
                turn = await AgentTurnFixture.RunAsync(
                    boundClient, grant, budget, CancellationToken.None,
                    $"Workspace: {AgentTurnFixture.Workspace}\n{name}: {request}");
            }
            finally
            {
                result["agent_model_requests"] += boundClient.RequestCount;
                result["agent_tool_invocations"] += boundClient.ToolInvocationCount;
            }

            Require(turn.Status == expectedStatus && turn.InvalidReason == expectedReason);
            Require(turn.ModelRequests == expectedRequests && turn.ToolInvocations == expectedInvocations);
            Require(boundClient.RequestCount == turn.ModelRequests &&
                boundClient.ToolInvocationCount == turn.ToolInvocations);
            Require(turn.Proposals.SequenceEqual(expectedProposals.Select(proposal => proposal.Kind)));
            Require(boundClient.Proposals.SequenceEqual(expectedProposals));
            Require(turn.Receipts.Count == expectedInvocations);
            await inference!.WhenIdleAsync().WaitAsync(TrainedProof.TurnLimit);
            Require(inference.TakeFailure() is null);

            switch (name)
            {
                case "valid":
                    Require(turn.Receipts is [{ CallId: "valid-1", Workspace: AgentTurnFixture.Workspace,
                        Note: AgentTurnFixture.Note, Result: AgentTurnFixture.Contents }]);
                    result["agent_valid"] = 1;
                    break;
                case "invalid":
                    Require(turn.Receipts.Count == 0 &&
                        boundClient.Proposals.Single().Name == "unoffered_synthetic_tool");
                    result["agent_invalid"] = 1;
                    break;
                case "malformed":
                    Require(turn.Receipts.Count == 0 && boundClient.Proposals.Single().Note == "other-note");
                    result["agent_malformed"] = 1;
                    break;
                case "repeated":
                    Require(turn.Receipts is [{ CallId: "repeated-1" }] &&
                        boundClient.Proposals.Count == 2 &&
                        boundClient.Proposals[0].CallId == boundClient.Proposals[1].CallId);
                    result["agent_repeated"] = 1;
                    break;
                case "missing":
                    Require(turn.Receipts.Count == 0 && turn.Text is not null);
                    result["agent_missing"] = 1;
                    break;
                case "denied":
                    Require(turn.Receipts.Count == 0 && turn.ToolInvocations == 0);
                    result["agent_denied"] = 1;
                    break;
                default:
                    throw new InvalidOperationException("Unknown proof case.");
            }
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

            if (failures.Count == 0 && (operation.IsFaulted || operation.IsCanceled))
                result["stage"] = priorStage;
            if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
            if (failures.Count > 1) throw new AggregateException(failures);
        }
    }

    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Agent proof condition failed.");
    }
}
