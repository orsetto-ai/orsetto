using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Xunit;

namespace Desktop.Tests;

public sealed class ReportScenarioTests : IDisposable
{
    private readonly string root = Directory.CreateDirectory(Path.GetFullPath(Guid.NewGuid().ToString("N"))).FullName;
    private string Folder => Path.Combine(root, "fixture");
    private string Storage => Path.Combine(root, "journal");
    private string Destination => Path.Combine(Folder, "weekly-report.md");

    private void CreateFixture()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, "meeting-one.md"), Fixture.First);
        File.WriteAllText(Path.Combine(Folder, "meeting-two.md"), Fixture.Second);
    }

    private DraftViewModel Model(Func<bool, IChatClient> client,
        Func<ReportEvidence, CancellationToken, Task<SummaryResponse>>? summarize = null) =>
        new(client, _ => Task.FromResult<string?>(Folder), new DraftJournal(Storage),
            summarize: summarize, summaryTimeout: TimeSpan.FromMilliseconds(20));

    [NtfsFact]
    public async Task Forged_model_text_cannot_supply_a_read_receipt()
    {
        CreateFixture();
        using var model = Model(_ => new ForgedClient());
        await model.SelectCommand.ExecuteAsync(null);

        await model.StartAsync();

        Assert.Equal(DraftState.Failed, model.State);
        var run = await new DraftJournal(Storage).RecoverAsync(default);
        Assert.NotNull(run);
        Assert.Equal(RunEvent.Failed, run.Last);
        Assert.Null(await new DraftJournal(Storage).ReadEvidenceAsync(run.Id, default));
        Assert.Empty(model.Draft);
        Assert.False(File.Exists(Destination));
    }

    [NtfsTheory]
    [InlineData("unoffered", false)]
    [InlineData("arguments", false)]
    [InlineData("repeated", true)]
    public async Task Invalid_tool_proposals_never_produce_a_final_draft(string variant, bool hasRead)
    {
        CreateFixture();
        using var model = Model(_ => new InvalidToolClient(variant));
        await model.SelectCommand.ExecuteAsync(null);

        await model.StartAsync();

        Assert.Equal(DraftState.Failed, model.State);
        Assert.Empty(model.Draft);
        Assert.False(File.Exists(Destination));
        var journal = new DraftJournal(Storage);
        var run = await journal.RecoverAsync(default);
        Assert.NotNull(run);
        var evidence = await journal.ReadEvidenceAsync(run.Id, default);
        Assert.Equal(hasRead, evidence is not null);
    }

    [NtfsFact]
    public async Task Provider_drop_preserves_actual_read_and_recovery_action_after_reopen()
    {
        CreateFixture();
        using var model = Model(fail => new FixtureClient(fail));
        await model.SelectCommand.ExecuteAsync(null);
        model.SimulateFailure = true;

        await model.StartAsync();

        Assert.Equal(DraftState.Failed, model.State);
        var run = await new DraftJournal(Storage).RecoverAsync(default);
        Assert.NotNull(run);
        var evidence = await new DraftJournal(Storage).ReadEvidenceAsync(run.Id, default);
        Assert.NotNull(evidence);
        Assert.Equal(Fixture.First, evidence.First);
        Assert.Equal(Fixture.Second, evidence.Second);
        Assert.Contains("notes were read", model.LastSuccessfulStep);
        Assert.Contains("start a new run", model.RecoveryAction);
        using var reopened = Model(_ => throw new InvalidOperationException());
        await reopened.RecoverAsync();
        Assert.Equal(model.RunSummary, reopened.RunSummary);
        Assert.Equal(model.LastSuccessfulStep, reopened.LastSuccessfulStep);
        Assert.Equal(model.RecoveryAction, reopened.RecoveryAction);
        Assert.Equal(run.Id, (await new DraftJournal(Storage).RecoverAsync(default))?.Id);
        Assert.False(reopened.ApproveCommand.CanExecute(null));
        Assert.False(File.Exists(Destination));
    }

    [NtfsFact]
    public async Task Provider_timeout_after_read_is_durably_failed()
    {
        CreateFixture();
        using var model = Model(_ => new TimeoutClient());
        await model.SelectCommand.ExecuteAsync(null);

        await model.StartAsync();

        var journal = new DraftJournal(Storage);
        var run = await journal.RecoverAsync(default);
        Assert.NotNull(run);
        Assert.Equal(RunEvent.Failed, run.Last);
        Assert.NotNull(await journal.ReadEvidenceAsync(run.Id, default));
        Assert.False(File.Exists(Destination));
    }

    [NtfsFact]
    public async Task Provider_argument_failure_is_sanitized_and_remains_failed_after_reopen()
    {
        const string privatePayload = "SYNTHETIC PRIVATE PROVIDER PAYLOAD";
        CreateFixture();
        using var model = Model(_ => new ArgumentFailureClient(privatePayload));
        await model.SelectCommand.ExecuteAsync(null);

        await model.StartAsync();

        Assert.Equal(DraftState.Failed, model.State);
        Assert.DoesNotContain(privatePayload, model.Status);
        Assert.Empty(model.Draft);
        Assert.False(File.Exists(Destination));
        Assert.Null(model.VerifiedReportReference);
        var journal = new DraftJournal(Storage);
        var run = await journal.RecoverAsync(default);
        Assert.NotNull(run);
        Assert.Equal(RunEvent.Failed, run.Last);
        Assert.Null(await journal.ReadEvidenceAsync(run.Id, default));
        using var reopened = Model(_ => throw new InvalidOperationException());
        await reopened.RecoverAsync();
        Assert.Equal(DraftState.Failed, reopened.State);
        Assert.DoesNotContain(privatePayload, reopened.Status);
        Assert.Equal(run.Id, (await new DraftJournal(Storage).RecoverAsync(default))?.Id);
        Assert.False(reopened.ApproveCommand.CanExecute(null));
        Assert.Null(reopened.VerifiedReportReference);
    }

    [NtfsFact]
    public async Task Caller_cancellation_takes_precedence_over_provider_argument_failure()
    {
        CreateFixture();
        var client = new CancellationFailureClient();
        using var model = Model(_ => client);
        await model.SelectCommand.ExecuteAsync(null);

        var operation = model.StartAsync();
        await client.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        model.Stop();
        await operation.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(DraftState.Stopped, model.State);
        Assert.Equal(RunEvent.Stopped, (await new DraftJournal(Storage).RecoverAsync(default))?.Last);
        Assert.False(File.Exists(Destination));
    }

    [NtfsFact]
    public async Task Dispatcher_does_not_convert_read_receipt_storage_failure_to_provider_failure()
    {
        CreateFixture();
        using var grant = ReportGrant.ForFolder(Folder, default);
        using var client = new FixtureClient(false);

        await Assert.ThrowsAsync<JournalException>(() => ReportAgent.RunAsync(client, grant,
            (_, _, _) => Task.FromException(new JournalException(new IOException("Synthetic storage failure"))), default));

        Assert.False(File.Exists(Destination));
    }

    [NtfsFact]
    public async Task Denying_a_grounded_run_preserves_the_fixture_and_same_run_id()
    {
        CreateFixture();
        using var model = Model(fail => new FixtureClient(fail));
        await model.SelectCommand.ExecuteAsync(null);
        await model.StartAsync();
        var journal = new DraftJournal(Storage);
        var pending = await journal.RecoverAsync(default);
        Assert.NotNull(pending);
        Assert.Contains("publish the guide on Friday", model.Draft);
        Assert.Contains("rehearsal needed", model.Draft);

        await model.DenyCommand.ExecuteAsync(null);

        var denied = await new DraftJournal(Storage).RecoverAsync(default);
        Assert.Equal(pending.Id, denied?.Id);
        Assert.Equal(RunEvent.Declined, denied?.Last);
        Assert.Equal(Fixture.First, File.ReadAllText(Path.Combine(Folder, "meeting-one.md")));
        Assert.Equal(Fixture.Second, File.ReadAllText(Path.Combine(Folder, "meeting-two.md")));
        Assert.False(File.Exists(Destination));
        Assert.Null(model.VerifiedReportReference);
    }

    [NtfsFact]
    public async Task Interrupted_grounded_write_reopens_under_same_id_without_retry_or_reference()
    {
        CreateFixture();
        DraftViewModel? model = null;
        var recorder = new RecordingWriter(point =>
        {
            if (point == WritePoint.Saved) model?.Stop();
        });
        using (model = new DraftViewModel(fail => new FixtureClient(fail),
            _ => Task.FromResult<string?>(Folder), new DraftJournal(Storage), recorder))
        {
            await model.SelectCommand.ExecuteAsync(null);
            await model.StartAsync();
            var pending = await new DraftJournal(Storage).RecoverAsync(default);
            Assert.NotNull(pending);
            await model.ApproveCommand.ExecuteAsync(null);
            using var reopened = Model(_ => throw new InvalidOperationException());

            await reopened.RecoverAsync();

            var interrupted = await new DraftJournal(Storage).RecoverAsync(default);
            Assert.Equal(pending.Id, interrupted?.Id);
            Assert.Equal(RunEvent.WriteIntent, interrupted?.Last);
            Assert.Equal(DraftState.ReviewWrite, reopened.State);
            Assert.False(reopened.ApproveCommand.CanExecute(null));
            Assert.Null(reopened.VerifiedReportReference);
            Assert.Equal(1, recorder.Count);
            Assert.Equal(pending.Draft, File.ReadAllText(Destination));
        }
    }

    [NtfsFact]
    public async Task Summary_timeout_retains_successful_summary_context_and_pending_draft_after_reopen()
    {
        CreateFixture();
        using var model = Model(fail => new FixtureClient(fail),
            (context, _) => Task.FromResult(new SummaryResponse(context.First + "\n" + context.Second, SummaryCompletion.Complete)));
        await model.SelectCommand.ExecuteAsync(null);
        await model.StartAsync();
        var run = await new DraftJournal(Storage).RecoverAsync(default);
        Assert.NotNull(run);
        var draft = model.Draft;
        await model.SummarizeCommand.ExecuteAsync(null);
        var successful = model.RunSummary;
        model.SimulateSummaryTimeout = true;

        await model.SummarizeCommand.ExecuteAsync(null);

        Assert.Equal(DraftState.Pending, model.State);
        Assert.Equal(successful, model.RunSummary);
        Assert.Equal(draft, model.Draft);
        Assert.Contains("summary completed", model.LastSuccessfulStep);
        Assert.Contains("Retry the summary", model.RecoveryAction);
        var journal = new DraftJournal(Storage);
        var evidence = await journal.ReadEvidenceAsync(run.Id, default);
        Assert.NotNull(evidence);
        Assert.Equal(ReportSummaryState.TimedOut, evidence.SummaryState);
        Assert.Equal(Fixture.First, evidence.First);
        Assert.Equal(Fixture.Second, evidence.Second);
        using var reopened = Model(_ => throw new InvalidOperationException());
        await reopened.RecoverAsync();
        Assert.Equal(successful, reopened.RunSummary);
        Assert.Equal(draft, reopened.Draft);
        Assert.Equal(run.Id, (await journal.RecoverAsync(default))?.Id);
        Assert.False(reopened.ApproveCommand.CanExecute(null));
        Assert.False(File.Exists(Destination));
    }

    [NtfsFact]
    public async Task Superseded_summary_attempt_cannot_replace_the_latest_result()
    {
        CreateFixture();
        using var model = Model(fail => new FixtureClient(fail));
        await model.SelectCommand.ExecuteAsync(null);
        await model.StartAsync();
        var journal = new DraftJournal(Storage);
        var run = await journal.RecoverAsync(default);
        Assert.NotNull(run);
        var first = await journal.StartSummaryAsync(run, default);
        var second = await journal.StartSummaryAsync(run, default);
        await journal.FinishSummaryAsync(run, second, ReportSummaryState.Updated, "New summary", default);

        await Assert.ThrowsAsync<InvalidTransitionException>(() =>
            journal.FinishSummaryAsync(run, first, ReportSummaryState.Updated, "Old summary", default));

        Assert.Equal("New summary", (await journal.ReadEvidenceAsync(run.Id, default))?.Summary);
    }

    [NtfsFact]
    public async Task Interrupted_summary_attempt_reopens_without_inferred_result_or_approval()
    {
        CreateFixture();
        using var model = Model(fail => new FixtureClient(fail));
        await model.SelectCommand.ExecuteAsync(null);
        await model.StartAsync();
        var summary = model.RunSummary;
        var draft = model.Draft;
        var journal = new DraftJournal(Storage);
        var run = await journal.RecoverAsync(default);
        Assert.NotNull(run);
        await journal.StartSummaryAsync(run, default);
        using var reopened = Model(_ => throw new InvalidOperationException());

        await reopened.RecoverAsync();

        Assert.Equal(summary, reopened.RunSummary);
        Assert.Equal(draft, reopened.Draft);
        Assert.Equal(DraftState.Pending, reopened.State);
        Assert.True(reopened.CanSummarize);
        Assert.False(reopened.ApproveCommand.CanExecute(null));
        Assert.Contains("Retry the summary", reopened.RecoveryAction);
        Assert.False(File.Exists(Destination));
    }

    [NtfsFact]
    public async Task Truncated_summary_keeps_prior_summary_and_draft()
    {
        CreateFixture();
        using var model = Model(fail => new FixtureClient(fail),
            (_, _) => Task.FromResult(new SummaryResponse("partial", SummaryCompletion.Truncated)));
        await model.SelectCommand.ExecuteAsync(null);
        await model.StartAsync();
        var summary = model.RunSummary;
        var draft = model.Draft;

        await model.SummarizeCommand.ExecuteAsync(null);

        Assert.Equal(summary, model.RunSummary);
        Assert.Equal(draft, model.Draft);
        Assert.Contains("Retry the summary", model.RecoveryAction);
        Assert.False(File.Exists(Destination));
    }

    [NtfsFact]
    public async Task Cancellation_before_summary_commit_rolls_back_replacement()
    {
        CreateFixture();
        using var model = Model(fail => new FixtureClient(fail));
        await model.SelectCommand.ExecuteAsync(null);
        await model.StartAsync();
        var journal = new DraftJournal(Storage);
        var run = await journal.RecoverAsync(default);
        Assert.NotNull(run);
        var started = await journal.StartSummaryAsync(run, default);
        using var cancellation = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            journal.FinishSummaryAsync(run, started, ReportSummaryState.Updated, "Replacement",
                cancellation.Token, beforeCommit: cancellation.Cancel));

        var reopened = await new DraftJournal(Storage).ReadEvidenceAsync(run.Id, default);
        Assert.Equal(started.Summary, reopened?.Summary);
        Assert.Equal(ReportSummaryState.Started, reopened?.SummaryState);
        Assert.Equal(run.Draft, (await journal.RecoverAsync(default))?.Draft);
    }

    [NtfsFact]
    public async Task Two_noncooperative_timeouts_are_bounded_and_retry_after_cleanup()
    {
        CreateFixture();
        var completion = new TaskCompletionSource<SummaryResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var model = Model(fail => new FixtureClient(fail), (_, _) => completion.Task);
        await model.SelectCommand.ExecuteAsync(null);
        await model.StartAsync();
        string previous = model.RunSummary;
        try
        {
            await model.SummarizeCommand.ExecuteAsync(null);
            await model.SummarizeCommand.ExecuteAsync(null);
            await model.SummarizeCommand.ExecuteAsync(null);
            var run = await new DraftJournal(Storage).RecoverAsync(default);
            Assert.NotNull(run);
            var busy = await new DraftJournal(Storage).ReadEvidenceAsync(run.Id, default);
            Assert.Equal(ReportSummaryState.Busy, busy?.SummaryState);
            Assert.Equal(previous, model.RunSummary);
            Assert.True(model.CanSummarize);
            Assert.Contains("capacity is busy", model.Status);
        }
        finally
        {
            completion.TrySetResult(new SummaryResponse("Late", SummaryCompletion.Complete));
            await model.WhenSummaryIdleAsync();
        }
        await model.SummarizeCommand.ExecuteAsync(null);
        Assert.Equal("Late", model.RunSummary);
    }

    [NtfsFact]
    public async Task Late_summary_fault_is_observable_and_does_not_replace_the_prior_summary()
    {
        CreateFixture();
        var completion = new TaskCompletionSource<SummaryResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var model = Model(fail => new FixtureClient(fail), (_, _) => completion.Task);
        await model.SelectCommand.ExecuteAsync(null);
        await model.StartAsync();
        var previous = model.RunSummary;
        await model.SummarizeCommand.ExecuteAsync(null);

        completion.SetException(new InvalidOperationException("Synthetic late fault"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => model.WhenSummaryIdleAsync());
        Assert.Equal(previous, model.RunSummary);
        Assert.Equal(DraftState.Pending, model.State);
    }

    [NtfsFact]
    public async Task Blocking_cancellation_callback_does_not_delay_recording_timeout()
    {
        CreateFixture();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completion = new TaskCompletionSource<SummaryResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var model = Model(fail => new FixtureClient(fail), (_, token) =>
        {
            token.Register(() =>
            {
                entered.TrySetResult();
                release.WaitHandle.WaitOne();
            });
            return completion.Task;
        });
        await model.SelectCommand.ExecuteAsync(null);
        await model.StartAsync();
        try
        {
            await model.SummarizeCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(5));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var run = await new DraftJournal(Storage).RecoverAsync(default);
            Assert.NotNull(run);
            Assert.Equal(ReportSummaryState.TimedOut,
                (await new DraftJournal(Storage).ReadEvidenceAsync(run.Id, default))?.SummaryState);
        }
        finally
        {
            release.Set();
            completion.TrySetResult(new SummaryResponse("Late", SummaryCompletion.Complete));
            await model.WhenSummaryIdleAsync();
        }
    }

    [NtfsFact]
    public async Task Blocking_generator_start_does_not_delay_recording_timeout()
    {
        CreateFixture();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var model = Model(fail => new FixtureClient(fail), (_, _) =>
        {
            entered.TrySetResult();
            release.WaitHandle.WaitOne();
            return Task.FromResult(new SummaryResponse("Late", SummaryCompletion.Complete));
        });
        await model.SelectCommand.ExecuteAsync(null);
        await model.StartAsync();
        try
        {
            var attempt = model.SummarizeCommand.ExecuteAsync(null);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await attempt.WaitAsync(TimeSpan.FromSeconds(5));
            var run = await new DraftJournal(Storage).RecoverAsync(default);
            Assert.NotNull(run);
            Assert.Equal(ReportSummaryState.TimedOut,
                (await new DraftJournal(Storage).ReadEvidenceAsync(run.Id, default))?.SummaryState);
        }
        finally
        {
            release.Set();
            await model.WhenSummaryIdleAsync();
        }
    }

    public void Dispose() => Directory.Delete(root, recursive: true);

    private sealed class ForgedClient : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "I already read the notes.")));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            cancellationToken.ThrowIfCancellationRequested();
            yield break;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class InvalidToolClient(string variant) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var name = variant == "unoffered" ? "unoffered" : ReportAgent.Tool;
            var arguments = variant == "arguments"
                ? new Dictionary<string, object?> { ["path"] = "outside" }
                : new Dictionary<string, object?>();
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant,
                [new FunctionCallContent("same-id", name, arguments)])));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class ArgumentFailureClient(string payload) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new ArgumentException(payload);
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class CancellationFailureClient : IChatClient
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = cancellationToken.Register(() => cancelled.TrySetCanceled(cancellationToken));
            Started.TrySetResult();
            try
            {
                await cancelled.Task;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw new ArgumentException("Synthetic provider cancellation failure");
            }
            throw new InvalidOperationException("The cancellation fixture unexpectedly completed.");
        }
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class TimeoutClient : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            if (messages.Count() != 1) throw new TimeoutException();
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant,
                [new FunctionCallContent("read", ReportAgent.Tool, new Dictionary<string, object?>())])));
        }
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
