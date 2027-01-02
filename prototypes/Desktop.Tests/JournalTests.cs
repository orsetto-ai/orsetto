using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Desktop.Tests;

public sealed class JournalTests : IDisposable
{
    private const string Proposal = "Pending\r\nStopped\nDecisions: café 🐻\n\n";
    private readonly string directory = Path.GetFullPath(Guid.NewGuid().ToString("N"));
    private string Destination => Path.Combine(directory, "selected", "weekly-report.md");

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }

    private void ExecuteFixtureSql(string sql)
    {
        Directory.CreateDirectory(directory);
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "drafts.sqlite"), Pooling = false
        }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$path", Destination);
        command.Parameters.AddWithValue("$draft", Proposal);
        command.ExecuteNonQuery();
    }

    [Fact]
    public async Task LegacyPendingJournalReopensWithoutFolderAccessOrApproval()
    {
        // Freeze the #30 schema independently of the current journal writer.
        ExecuteFixtureSql("""
            CREATE TABLE runs(id TEXT PRIMARY KEY NOT NULL, destination TEXT NOT NULL);
            CREATE TABLE events(run TEXT NOT NULL REFERENCES runs(id), sequence INTEGER NOT NULL,
                state TEXT NOT NULL, PRIMARY KEY(run, sequence));
            CREATE TABLE summaries(run TEXT PRIMARY KEY NOT NULL REFERENCES runs(id), draft TEXT NOT NULL);
            INSERT INTO runs VALUES ('00000000-0000-0000-0000-000000000030', $path);
            INSERT INTO events SELECT id, 1, 'Drafting' FROM runs;
            INSERT INTO events SELECT id, 2, 'Pending' FROM runs;
            INSERT INTO summaries SELECT id, $draft FROM runs;
            """);
        var recorder = new RecordingWriter();
        using var model = new DraftViewModel(_ => throw new InvalidOperationException(),
            _ => throw new InvalidOperationException(), new DraftJournal(directory), recorder);
        await model.RecoverAsync();
        Assert.Equal(DraftState.Pending, model.State);
        Assert.Equal(Proposal, model.Draft);
        Assert.Contains(Destination, model.RunDetails);
        Assert.False(model.ApproveCommand.CanExecute(null));
        await model.ApproveCommand.ExecuteAsync(null);
        Assert.Equal(0, recorder.Count);
        Assert.True(model.DenyCommand.CanExecute(null));
        await model.DenyCommand.ExecuteAsync(null);
        Assert.Equal(RunEvent.Declined, (await new DraftJournal(directory).RecoverAsync(default))?.Last);
        Assert.False(File.Exists(Destination));
    }

    private async Task<DraftRun> CreatePendingAsync()
    {
        Directory.CreateDirectory(Path.Combine(directory, "selected"));
        var journal = new DraftJournal(directory);
        var run = await journal.BeginAsync(Destination, default);
        return await journal.FinishAsync(run.Id, RunEvent.Pending, Proposal, default);
    }

    private async Task AssertRolledBackAsync(DraftRun original, RecordingWriter recorder)
    {
        Assert.Equal(0, recorder.Count);
        Assert.Null(recorder.Last);
        var reopened = await new DraftJournal(directory).RecoverAsync(default);
        Assert.Equal(original.Id, reopened?.Id);
        Assert.Equal(RunEvent.Pending, reopened?.Last);
        Assert.Equal(Proposal, reopened?.Draft);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(directory, "selected")));
    }

    [NtfsTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CompetingJournalsCommitOnlyTheFirstDecision(bool approveFirst)
    {
        var run = await CreatePendingAsync();
        var first = new DraftJournal(directory);
        var second = new DraftJournal(directory);
        var otherPreview = Assert.IsType<DraftRun>(await second.RecoverAsync(default));
        using var grant = ReportGrant.ForFolder(Path.Combine(directory, "selected"), default);
        var proposal = Desktop.Proposal.For(run, grant, TargetState.Absent);
        var approval = new ExactApproval(proposal, grant);
        var recorder = new RecordingWriter();

        // Submit the competing decision while the first transaction still owns
        // the pending run, without waiting for a lock holder or relying on sleeps.
        Task<DraftRun>? competing = null;
        var winner = await first.DecideAsync(run, approveFirst ? approval : null, recorder, default,
            () => competing = second.DecideAsync(otherPreview, approveFirst ? null : approval, recorder, default));
        Assert.NotNull(competing);
        await Assert.ThrowsAsync<InvalidTransitionException>(() => competing);

        var expected = approveFirst ? RunEvent.Verified : RunEvent.Declined;
        Assert.Equal(expected, winner.Last);
        var reopened = Assert.IsType<DraftRun>(await new DraftJournal(directory).RecoverAsync(default));
        Assert.Equal(run.Id, reopened.Id);
        RunEvent[] history = approveFirst
            ? [RunEvent.Drafting, RunEvent.Pending, RunEvent.WriteIntent, RunEvent.Verified]
            : [RunEvent.Drafting, RunEvent.Pending, RunEvent.Declined];
        Assert.Equal(history, reopened.Events);
        Assert.Equal(approveFirst ? 1 : 0, recorder.Count);
        Assert.Equal(approveFirst ? proposal : null, recorder.Last);
        Assert.Equal(approveFirst, File.Exists(Destination));
    }

    [NtfsFact]
    public async Task CancellationAfterScopeCheckLeavesNoRecording()
    {
        var run = await CreatePendingAsync();
        using var grant = ReportGrant.ForFolder(Path.Combine(directory, "selected"), default);
        var approval = new ExactApproval(Desktop.Proposal.For(run, grant, TargetState.Absent), grant);
        var recorder = new RecordingWriter();
        using var source = new CancellationTokenSource();
        var journal = new DraftJournal(directory);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            journal.DecideAsync(run, approval, recorder, source.Token, () =>
            {
                Assert.Equal(0, recorder.Count);
                Assert.Null(recorder.Last);
                source.Cancel();
            }));
        Assert.True(source.IsCancellationRequested);
        await AssertRolledBackAsync(run, recorder);
        await Assert.ThrowsAsync<InvalidTransitionException>(() =>
            journal.DecideAsync(run, approval, recorder, default));
        await AssertRolledBackAsync(run, recorder);
    }

    [NtfsFact]
    public async Task DeferredConstraintFailureAtCommitLeavesNoRecording()
    {
        var run = await CreatePendingAsync();
        ExecuteFixtureSql("""
            CREATE TABLE deferred_check(
                parent TEXT REFERENCES runs(id) DEFERRABLE INITIALLY DEFERRED);
            CREATE TRIGGER fail_commit AFTER INSERT ON events WHEN NEW.sequence = 3
            BEGIN
                INSERT INTO deferred_check VALUES ('missing-parent');
            END;
            """);
        using var grant = ReportGrant.ForFolder(Path.Combine(directory, "selected"), default);
        var approval = new ExactApproval(Desktop.Proposal.For(run, grant, TargetState.Absent), grant);
        var recorder = new RecordingWriter();
        var reachedCommit = false;
        var error = await Assert.ThrowsAsync<JournalException>(() =>
            new DraftJournal(directory).DecideAsync(run, approval, recorder, default, () =>
            {
                Assert.Equal(0, recorder.Count);
                Assert.Null(recorder.Last);
                reachedCommit = true;
            }));
        Assert.True(reachedCommit);
        Assert.Equal(787, Assert.IsType<SqliteException>(error.InnerException).SqliteExtendedErrorCode);
        await AssertRolledBackAsync(run, recorder);
    }

    [Fact]
    public async Task CancelBeforeCommitRollsBackBothEventAndSummary()
    {
        using var source = new CancellationTokenSource();
        var journal = new DraftJournal(directory);
        var run = await journal.BeginAsync(Destination, default);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            journal.FinishAsync(run.Id, RunEvent.Pending, Proposal, source.Token, source.Cancel));
        var recovered = await new DraftJournal(directory).RecoverAsync(default);
        Assert.Equal(new[] { RunEvent.Drafting }, recovered!.Events);
        Assert.Null(recovered.Draft);
        await journal.FinishAsync(run.Id, RunEvent.Pending, Proposal, default);
        await Assert.ThrowsAsync<InvalidTransitionException>(() =>
            journal.FinishAsync(run.Id, RunEvent.Stopped, null, default));
        recovered = await new DraftJournal(directory).RecoverAsync(default);
        Assert.Equal(new[] { RunEvent.Drafting, RunEvent.Pending }, recovered!.Events);
        Assert.Equal(Proposal, recovered.Draft);
    }

    [Theory]
    [InlineData("before")]
    [InlineData("after")]
    public async Task ForcedExitRecoversOnlyCommittedEventsTwice(string checkpoint)
    {
        var run = await new DraftJournal(directory).BeginAsync(Destination, default);
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            ArgumentList = { typeof(JournalTests).Assembly.Location, directory, run.Id.ToString(), checkpoint }
        };
        using var child = Process.Start(start)!;
        try
        {
            Assert.Equal(checkpoint, await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)));
            Assert.False(child.HasExited);
        }
        finally
        {
            if (!child.HasExited) child.Kill();
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }

        for (int i = 0; i < 2; i++)
        {
            var recovered = await new DraftJournal(directory).RecoverAsync(default);
            Assert.Equal(run.Id, recovered!.Id);
            Assert.Equal(Destination, recovered.Destination);
            RunEvent[] expected = checkpoint == "after"
                ? [RunEvent.Drafting, RunEvent.Pending] : [RunEvent.Drafting];
            Assert.Equal(expected, recovered.Events);
            Assert.Equal(checkpoint == "after" ? Proposal : null, recovered.Draft);
            Assert.False(File.Exists(Destination));
        }
    }

    private Process StartWriter(Guid run, string checkpoint)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            ArgumentList = { typeof(JournalTests).Assembly.Location, directory, run.ToString(), checkpoint }
        };
        return Process.Start(start) ?? throw new InvalidOperationException();
    }

    private static async Task AwaitCheckpointAsync(Process child, string checkpoint, int writes)
    {
        for (int i = 0; i < writes; i++)
            Assert.Equal("Created", await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Equal(checkpoint, await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.False(child.HasExited);
    }

    [NtfsFact]
    public async Task IncompatibleKernelObjectCannotAuthorizeAcknowledgment()
    {
        var intent = await InterruptAsync(WritePoint.BeforeCreate);
        var journal = new DraftJournal(directory);
        // Windows shares names between events and semaphores. A failed event
        // creation must not be interpreted as evidence that the writer exited.
        using (var collision = new Semaphore(0, 1, $@"Global\Orsetto.DraftPrototype.Write.{intent.Id:N}"))
        {
            await Assert.ThrowsAsync<JournalException>(() => journal.AcknowledgeUnresolvedAsync(intent, default));
            await Assert.ThrowsAsync<InvalidTransitionException>(() => journal.BeginAsync(Destination, default));
            Assert.Equal(RunEvent.WriteIntent, (await journal.RecoverAsync(default))?.Last);
        }
        var closed = await journal.AcknowledgeUnresolvedAsync(intent, default);
        Assert.Equal(RunEvent.ClosedUnresolved, closed.Last);
        Assert.False(File.Exists(Destination));
    }

    [NtfsTheory]
    [InlineData("BeforeCreate", 0, false)]
    [InlineData("BeforeCreate", 0, true)]
    [InlineData("Saved", 1, false)]
    [InlineData("Saved", 1, true)]
    [InlineData("Receipt", 1, false)]
    public async Task LiveWriterExcludesAcknowledgmentAndNewRunsAcrossProcesses(
        string checkpoint, int writes, bool crash)
    {
        var pending = await CreatePendingAsync();
        var other = new DraftJournal(directory);
        using var child = StartWriter(pending.Id, checkpoint);
        DraftRun observed;
        try
        {
            await AwaitCheckpointAsync(child, checkpoint, writes);
            // These reads must succeed: contention isn't just a SQLite timeout.
            observed = Assert.IsType<DraftRun>(await other.RecoverAsync(default));
            Assert.Equal(pending.Id, observed.Id);
            Assert.Equal(checkpoint == "Receipt" ? RunEvent.Verified : RunEvent.WriteIntent, observed.Last);
            await Assert.ThrowsAsync<InvalidTransitionException>(() =>
                other.AcknowledgeUnresolvedAsync(observed, default));
            await Assert.ThrowsAsync<InvalidTransitionException>(() => other.BeginAsync(Destination, default));
            Assert.Equal(observed.Events, (await other.RecoverAsync(default))?.Events);
            Assert.False(child.HasExited);
            if (crash) child.Kill();
            else await child.StandardInput.WriteLineAsync("continue");
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            if (!child.HasExited) child.Kill();
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        var remaining = await child.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(!crash && writes == 0 ? "Created" : "", remaining.Trim());
        if (crash)
        {
            Assert.Equal(RunEvent.WriteIntent, (await other.RecoverAsync(default))?.Last);
            await Assert.ThrowsAsync<InvalidTransitionException>(() => other.BeginAsync(Destination, default));
            var closed = await other.AcknowledgeUnresolvedAsync(observed, default);
            Assert.Equal(RunEvent.ClosedUnresolved, closed.Last);
        }
        else
        {
            Assert.Equal(0, child.ExitCode);
            Assert.Equal(RunEvent.Verified, (await other.RecoverAsync(default))?.Last);
            await Assert.ThrowsAsync<InvalidTransitionException>(() =>
                other.AcknowledgeUnresolvedAsync(observed, default));
        }
        var next = await other.BeginAsync(Destination, default);
        Assert.NotEqual(pending.Id, next.Id);
        var expected = !crash || writes == 1;
        Assert.Equal(expected ? new[] { Destination } : Array.Empty<string>(),
            Directory.GetFileSystemEntries(Path.Combine(directory, "selected")));
        if (expected) Assert.Equal(Proposal, File.ReadAllText(Destination));
    }

    [NtfsTheory]
    [InlineData("BeforeCreate", 0)]
    [InlineData("Flushed", 1)]
    [InlineData("Saved", 1)]
    [InlineData("Receipt", 1)]
    public async Task InterruptedCreateNeverReplays(string checkpoint, int writes)
    {
        var run = await CreatePendingAsync();
        using var child = StartWriter(run.Id, checkpoint);
        try
        {
            await AwaitCheckpointAsync(child, checkpoint, writes);
        }
        finally
        {
            if (!child.HasExited) child.Kill();
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        // Also wait for the child to close its pipe and reject extra create notifications.
        Assert.Empty(await child.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(writes == 1, File.Exists(Destination));
        var expected = checkpoint == "Receipt" ? RunEvent.Verified : RunEvent.WriteIntent;
        var journal = new DraftJournal(directory);
        var recovered = Assert.IsType<DraftRun>(await journal.RecoverAsync(default));
        Assert.Equal(expected, recovered.Last);
        if (checkpoint is "Saved" or "Receipt")
        {
            // Even a successful comparison of all persisted evidence is not a live handle.
            using var grant = ReportGrant.ForFolder(Path.Combine(directory, "selected"), default);
            await journal.CompareReportAsync(recovered, grant, default);
        }

        for (int i = 0; i < 2; i++)
        {
            await CheckRecoveryAsync();
            Assert.Equal(expected, (await journal.RecoverAsync(default))?.Last);
            Assert.Equal(writes == 1, File.Exists(Destination));
            if (writes == 1) Assert.Equal(System.Text.Encoding.UTF8.GetBytes(Proposal), File.ReadAllBytes(Destination));
        }
    }

    private async Task<DraftRun> InterruptAsync(WritePoint checkpoint)
    {
        var pending = await CreatePendingAsync();
        using var grant = ReportGrant.ForFolder(Path.Combine(directory, "selected"), default);
        var approval = new ExactApproval(Desktop.Proposal.For(pending, grant, TargetState.Absent), grant);
        using var source = new CancellationTokenSource();
        var recorder = new RecordingWriter(point =>
        {
            if (point == checkpoint) source.Cancel();
        });
        var intent = await new DraftJournal(directory).DecideAsync(pending, approval, recorder, source.Token);
        Assert.True(source.IsCancellationRequested);
        Assert.Equal(RunEvent.WriteIntent, intent.Last);
        return intent;
    }

    private DraftViewModel ReviewModel() => new(_ => throw new InvalidOperationException(),
        _ => Task.FromResult(Path.GetDirectoryName(Destination)), new DraftJournal(directory));

    private async Task<DraftRun> CrashBeforeSavedStatusAsync(string checkpoint)
    {
        var pending = await CreatePendingAsync();
        using var child = StartWriter(pending.Id, checkpoint);
        try
        {
            await AwaitCheckpointAsync(child, checkpoint, 1);
        }
        finally
        {
            if (!child.HasExited) child.Kill();
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        Assert.Empty(await child.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        return Assert.IsType<DraftRun>(await new DraftJournal(directory).RecoverAsync(default));
    }

    [NtfsTheory]
    [InlineData("Receipt", true)]
    [InlineData("Saved", false)]
    public async Task RecoverAsync_CrashBeforeSavedStatus_DistinguishesEarlierReceiptFromCurrentMatch(
        string checkpoint, bool hasReceipt)
    {
        var recovered = await CrashBeforeSavedStatusAsync(checkpoint);

        await AssertRecoveredReviewAsync(recovered, hasReceipt, "matched at comparison time");

        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(Proposal), File.ReadAllBytes(Destination));
        Assert.Equal(new[] { Destination }, Directory.GetFileSystemEntries(Path.Combine(directory, "selected")));
    }

    [NtfsTheory]
    [InlineData("Receipt", true)]
    [InlineData("Saved", false)]
    public async Task RecoverAsync_ReplacedReport_PreservesEarlierReceiptWithoutVerifyingReplacement(
        string checkpoint, bool hasReceipt)
    {
        var recovered = await CrashBeforeSavedStatusAsync(checkpoint);
        File.Move(Destination, Destination + ".old");
        File.WriteAllText(Destination, Proposal);

        await AssertRecoveredReviewAsync(recovered, hasReceipt, "did not match");

        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(Proposal), File.ReadAllBytes(Destination));
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(Proposal), File.ReadAllBytes(Destination + ".old"));
        Assert.Equal(2, Directory.GetFileSystemEntries(Path.Combine(directory, "selected")).Length);
    }

    [NtfsTheory]
    [InlineData("Receipt", true)]
    [InlineData("Saved", false)]
    public async Task RecoverAsync_ChangedReport_PreservesEarlierReceiptWithoutVerifyingChangedContents(
        string checkpoint, bool hasReceipt)
    {
        var recovered = await CrashBeforeSavedStatusAsync(checkpoint);
        File.WriteAllText(Destination, "changed");

        await AssertRecoveredReviewAsync(recovered, hasReceipt, "did not match");

        Assert.Equal("changed", File.ReadAllText(Destination));
        Assert.Equal(new[] { Destination }, Directory.GetFileSystemEntries(Path.Combine(directory, "selected")));
    }

    [NtfsTheory]
    [InlineData("Receipt", true)]
    [InlineData("Saved", false)]
    public async Task RecoverAsync_UnavailableReport_PreservesEarlierReceiptWithoutClaimingCurrentVerification(
        string checkpoint, bool hasReceipt)
    {
        var recovered = await CrashBeforeSavedStatusAsync(checkpoint);

        using (File.Open(Destination, FileMode.Open, FileAccess.Read, FileShare.None))
            await AssertRecoveredReviewAsync(recovered, hasReceipt, "unavailable");

        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(Proposal), File.ReadAllBytes(Destination));
        Assert.Equal(new[] { Destination }, Directory.GetFileSystemEntries(Path.Combine(directory, "selected")));
    }

    private async Task AssertRecoveredReviewAsync(
        DraftRun recovered, bool hasReceipt, string comparisonMessage)
    {
        Assert.Equal(hasReceipt ? RunEvent.Verified : RunEvent.WriteIntent, recovered.Last);
        for (int reopen = 0; reopen < 2; reopen++)
        {
            var recorder = new RecordingWriter();
            using var model = new DraftViewModel(_ => throw new InvalidOperationException(),
                _ => Task.FromResult(Path.GetDirectoryName(Destination)), new DraftJournal(directory), recorder);
            await model.RecoverAsync();
            Assert.Equal(DraftState.ReviewWrite, model.State);
            Assert.Equal(Proposal, model.Draft);
            AssertReceiptStatus(model, hasReceipt);
            Assert.Contains("current report is unverified", model.Status);
            var canConfigure = model.CanConfigure;
            var canAcknowledge = model.CanAcknowledge;

            await model.VerifyCommand.ExecuteAsync(null);
            Assert.Contains(comparisonMessage, model.Status);
            AssertReceiptStatus(model, hasReceipt);
            Assert.Equal(DraftState.ReviewWrite, model.State);
            Assert.Equal(canConfigure, model.CanConfigure);
            Assert.Equal(hasReceipt, model.CanConfigure);
            Assert.Equal(canAcknowledge, model.CanAcknowledge);
            Assert.Equal(!hasReceipt, model.CanAcknowledge);
            Assert.False(model.ApproveCommand.CanExecute(null));
            await model.ApproveCommand.ExecuteAsync(null);
            Assert.Equal(0, recorder.Count);
            Assert.Equal(recovered.Events, (await new DraftJournal(directory).RecoverAsync(default))?.Events);
        }
    }

    private static void AssertReceiptStatus(DraftViewModel model, bool hasReceipt)
    {
        Assert.Equal(hasReceipt, model.Status.Contains("journal records earlier verification", StringComparison.Ordinal));
        Assert.Equal(hasReceipt, model.Status.Contains("does not prove continuity", StringComparison.Ordinal));
        Assert.Equal(hasReceipt, model.Status.Contains("current report is unverified and still requires review", StringComparison.Ordinal));
        Assert.DoesNotContain("Saved.", model.Status);
        Assert.Contains("No write will be retried.", model.Status);
    }

    [NtfsFact]
    public async Task ComparisonDistinguishesMatchMismatchAndUnavailableWithoutResolving()
    {
        await InterruptAsync(WritePoint.Saved);
        using var model = ReviewModel();
        await model.RecoverAsync();
        await model.VerifyCommand.ExecuteAsync(null);
        Assert.Contains("matched at comparison time", model.Status);
        Assert.Contains("does not prove", model.Status);
        Assert.False(model.CanConfigure);

        File.WriteAllText(Destination, "changed");
        await model.VerifyCommand.ExecuteAsync(null);
        Assert.Contains("did not match", model.Status);
        Assert.Contains("does not establish", model.Status);
        Assert.False(model.CanConfigure);
        using (File.Open(Destination, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await model.VerifyCommand.ExecuteAsync(null);
            Assert.Contains("unavailable", model.Status);
        }
        Assert.Equal("changed", File.ReadAllText(Destination));
        Assert.Equal(RunEvent.WriteIntent, (await new DraftJournal(directory).RecoverAsync(default))?.Last);
        Assert.True(model.AcknowledgeUnresolvedCommand.CanExecute(null));
    }

    [NtfsFact]
    public async Task AcknowledgmentClosesOnceWithoutAccessingReportAndSurvivesRestart()
    {
        var intent = await InterruptAsync(WritePoint.Saved);
        File.WriteAllText(Destination, "preserve");
        var journal = new DraftJournal(directory);
        using var model = new DraftViewModel(_ => throw new InvalidOperationException(),
            _ => throw new InvalidOperationException(), journal);
        await model.RecoverAsync();
        Assert.Contains("as unresolved", model.AcknowledgeUnresolvedLabel);
        Assert.Contains("unverified", model.AcknowledgeUnresolvedLabel);
        Assert.Contains("will not verify, retry or delete", model.UnresolvedWarning);
        Assert.True(model.CanAcknowledge);
        Assert.False(model.CanConfigure);
        await Assert.ThrowsAsync<InvalidTransitionException>(() => journal.BeginAsync(Destination, default));
        var entries = 0;
        var announcements = new List<string>();
        var visibility = new List<bool>();
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(model.Status)) announcements.Add(model.Status);
            if (e.PropertyName == nameof(model.CanAcknowledge)) visibility.Add(model.CanAcknowledge);
            if (e.PropertyName != nameof(model.State) || model.State != DraftState.Acknowledging) return;
            entries++;
            Assert.False(model.AcknowledgeUnresolvedCommand.CanExecute(null));
            Assert.False(model.VerifyCommand.CanExecute(null));
            model.AcknowledgeUnresolvedCommand.Execute(null);
        };
        using (File.Open(Destination, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            await model.AcknowledgeUnresolvedCommand.ExecuteAsync(null);
            await model.AcknowledgeUnresolvedCommand.ExecuteAsync(null);
        }
        Assert.Equal(1, entries);
        Assert.Equal(DraftState.ClosedUnresolved, model.State);
        Assert.All(visibility, visible => Assert.False(visible));
        Assert.NotEmpty(visibility);
        Assert.Collection(announcements,
            progress => Assert.Contains("Recording the acknowledgment", progress),
            result => Assert.Contains("Closed as unresolved", result));
        Assert.True(model.CanConfigure);
        Assert.Equal("preserve", File.ReadAllText(Destination));
        var closed = Assert.IsType<DraftRun>(await new DraftJournal(directory).RecoverAsync(default));
        Assert.Equal(intent.Id, closed.Id);
        Assert.Equal(new[] { RunEvent.Drafting, RunEvent.Pending, RunEvent.WriteIntent, RunEvent.ClosedUnresolved },
            closed.Events);
        using var reopened = ReviewModel();
        await reopened.RecoverAsync();
        Assert.Equal(DraftState.ClosedUnresolved, reopened.State);
        Assert.False(reopened.CanAcknowledge);
        Assert.Equal(Proposal, reopened.Draft);
        Assert.False(reopened.ApproveCommand.CanExecute(null));
        Assert.False(reopened.AcknowledgeUnresolvedCommand.CanExecute(null));
        Assert.True(reopened.CanConfigure);
        var next = await journal.BeginAsync(Destination, default);
        Assert.NotEqual(intent.Id, next.Id);
        await Assert.ThrowsAsync<InvalidTransitionException>(() => journal.AcknowledgeUnresolvedAsync(intent, default));
        Assert.Equal(next.Id, (await journal.RecoverAsync(default))?.Id);
    }

    [NtfsFact]
    public async Task CancelledAcknowledgmentLeavesIntentAndConfigurationBlockIntact()
    {
        var intent = await InterruptAsync(WritePoint.BeforeCreate);
        using var source = new CancellationTokenSource();
        var journal = new DraftJournal(directory);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            journal.AcknowledgeUnresolvedAsync(intent, source.Token, source.Cancel));
        using var model = ReviewModel();
        await model.RecoverAsync();
        var cancel = model.CancelAcknowledgmentCommand;
        Assert.False(cancel.CanExecute(null));
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(model.State) || model.State != DraftState.Acknowledging) return;
            Assert.True(model.CanCancelAcknowledgment);
            Assert.True(cancel.CanExecute(null));
            Assert.False(model.CancelExistingReportCommand.CanExecute(null));
            cancel.Execute(null);
            Assert.False(cancel.CanExecute(null));
            Assert.Equal(DraftState.Acknowledging, model.State);
            Assert.False(model.CanConfigure);
        };
        await model.AcknowledgeUnresolvedCommand.ExecuteAsync(null);
        Assert.Equal(DraftState.ReviewWrite, model.State);
        Assert.False(cancel.CanExecute(null));
        Assert.True(model.CanAcknowledge);
        Assert.True(model.AcknowledgeUnresolvedCommand.CanExecute(null));
        Assert.False(model.CanConfigure);
        Assert.Equal(RunEvent.WriteIntent, (await journal.RecoverAsync(default))?.Last);
        Assert.False(File.Exists(Destination));
    }

    [NtfsFact]
    public async Task StaleAcknowledgmentCannotReplaceALiveReceipt()
    {
        var pending = await CreatePendingAsync();
        using var grant = ReportGrant.ForFolder(Path.Combine(directory, "selected"), default);
        var approval = new ExactApproval(Desktop.Proposal.For(pending, grant, TargetState.Absent), grant);
        var journal = new DraftJournal(directory);
        var saved = await journal.DecideAsync(pending, approval, new RecordingWriter(), default);
        Assert.Equal(RunEvent.Verified, saved.Last);
        var stale = pending with { Events = [.. pending.Events, RunEvent.WriteIntent] };
        await Assert.ThrowsAsync<InvalidTransitionException>(() => journal.AcknowledgeUnresolvedAsync(stale, default));
        using var model = ReviewModel();
        await model.RecoverAsync();
        Assert.False(model.CanAcknowledge);
        Assert.False(model.AcknowledgeUnresolvedCommand.CanExecute(null));
        await model.AcknowledgeUnresolvedCommand.ExecuteAsync(null);
        Assert.Equal(RunEvent.Verified, (await journal.RecoverAsync(default))?.Last);
        Assert.Equal(Proposal, File.ReadAllText(Destination));
    }

    [NtfsFact]
    public async Task CompetingAcknowledgmentsRejectChangedPreviewAndStaleDecision()
    {
        var intent = await InterruptAsync(WritePoint.BeforeCreate);
        var first = new DraftJournal(directory);
        var second = new DraftJournal(directory);
        await Assert.ThrowsAsync<InvalidTransitionException>(() =>
            first.AcknowledgeUnresolvedAsync(intent with { Draft = "changed" }, default));
        using var stale = ReviewModel();
        await stale.RecoverAsync();
        Task<DraftRun>? competing = null;
        var closed = await first.AcknowledgeUnresolvedAsync(intent, default,
            () => competing = second.AcknowledgeUnresolvedAsync(intent, default));
        Assert.NotNull(competing);
        await Assert.ThrowsAsync<InvalidTransitionException>(() => competing);
        await stale.AcknowledgeUnresolvedCommand.ExecuteAsync(null);
        Assert.Equal(DraftState.InvalidTransition, stale.State);
        Assert.Equal(RunEvent.ClosedUnresolved, closed.Last);
        Assert.Equal(closed.Events, (await second.RecoverAsync(default))?.Events);
        Assert.False(File.Exists(Destination));
    }

    private async Task CheckRecoveryAsync()
    {
        var recorder = new RecordingWriter();
        using var model = new DraftViewModel(_ => throw new InvalidOperationException(),
            _ => Task.FromResult(Path.GetDirectoryName(Destination)), new DraftJournal(directory), recorder);
        await model.RecoverAsync();
        Assert.Equal(DraftState.ReviewWrite, model.State);
        Assert.Equal(Proposal, model.Draft);
        Assert.False(model.ApproveCommand.CanExecute(null));
        await model.ApproveCommand.ExecuteAsync(null);
        await model.VerifyCommand.ExecuteAsync(null);
        Assert.Equal(DraftState.ReviewWrite, model.State);
        Assert.Equal(0, recorder.Count);
    }

    [NtfsFact]
    public async Task LateIdenticalCollisionCannotBecomeAReceipt()
    {
        var run = await CreatePendingAsync();
        using var grant = ReportGrant.ForFolder(Path.Combine(directory, "selected"), default);
        var approval = new ExactApproval(Desktop.Proposal.For(run, grant, TargetState.Absent), grant);
        var recorder = new RecordingWriter(point =>
        {
            if (point == WritePoint.BeforeCreate) File.WriteAllText(Destination, Proposal);
        });
        var result = await new DraftJournal(directory).DecideAsync(run, approval, recorder, default);
        Assert.Equal(RunEvent.WriteIntent, result.Last);
        Assert.Equal(0, recorder.Count);
        await CheckRecoveryAsync();
        Assert.Equal(RunEvent.WriteIntent, (await new DraftJournal(directory).RecoverAsync(default))?.Last);
        Assert.Equal(Proposal, File.ReadAllText(Destination));
    }

    [NtfsFact]
    public async Task ExclusiveCreateBlocksEditsAndReplacementThroughReceiptCommit()
    {
        var run = await CreatePendingAsync();
        using var grant = ReportGrant.ForFolder(Path.Combine(directory, "selected"), default);
        var approval = new ExactApproval(Desktop.Proposal.For(run, grant, TargetState.Absent), grant);
        var observed = new List<WritePoint>();
        var recorder = new RecordingWriter(point =>
        {
            if (point is not (WritePoint.Saved or WritePoint.Receipt)) return;
            Assert.Throws<IOException>(() => File.Move(Destination, Destination + ".old"));
            Assert.Throws<IOException>(() => File.WriteAllText(Destination, "changed"));
            observed.Add(point);
        });
        var result = await new DraftJournal(directory).DecideAsync(run, approval, recorder, default);
        Assert.Equal(RunEvent.Verified, result.Last);
        Assert.Equal(new[] { WritePoint.Saved, WritePoint.Receipt }, observed);
        Assert.Equal(Proposal, File.ReadAllText(Destination));
        File.Move(Destination, Destination + ".old");
    }

    [NtfsFact]
    public async Task IdenticalRecreationAfterInterruptedSaveCannotDisplaceOrResolveIntent()
    {
        var run = await CreatePendingAsync();
        using var grant = ReportGrant.ForFolder(Path.Combine(directory, "selected"), default);
        var approval = new ExactApproval(Desktop.Proposal.For(run, grant, TargetState.Absent), grant);
        using var source = new CancellationTokenSource();
        var recorder = new RecordingWriter(point =>
        {
            if (point == WritePoint.Saved) source.Cancel();
        });
        var result = await new DraftJournal(directory).DecideAsync(run, approval, recorder, source.Token);
        Assert.Equal(RunEvent.WriteIntent, result.Last);
        Assert.Equal(1, recorder.Count);
        File.Delete(Destination);
        File.WriteAllText(Destination, Proposal);

        // Do not assume whether NTFS reused the index or tunneled timestamps.
        var other = new DraftJournal(directory);
        using var model = new DraftViewModel(_ => throw new InvalidOperationException(),
            _ => Task.FromResult(Path.GetDirectoryName(Destination)), other);
        await model.RecoverAsync();
        Assert.False(model.CanConfigure);
        Assert.False(model.SelectCommand.CanExecute(null));
        await model.SelectCommand.ExecuteAsync(null);
        await model.VerifyCommand.ExecuteAsync(null);
        Assert.Equal(DraftState.ReviewWrite, model.State);
        Assert.True(model.VerifyCommand.CanExecute(null));
        Assert.False(model.CanConfigure);
        await Assert.ThrowsAsync<InvalidTransitionException>(() => other.BeginAsync(Destination, default));
        var latest = Assert.IsType<DraftRun>(await other.RecoverAsync(default));
        Assert.Equal(run.Id, latest.Id);
        Assert.Equal(RunEvent.WriteIntent, latest.Last);
        Assert.Equal(Proposal, File.ReadAllText(Destination));
    }

    [NtfsTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExplicitExistingReportAcceptanceRecordsOnlyCurrentState(bool recreate)
    {
        var intent = await InterruptAsync(WritePoint.Saved);
        if (recreate)
        {
            File.Delete(Destination);
            File.WriteAllText(Destination, Proposal);
        }
        var expected = File.ReadAllBytes(Destination);
        var lastWrite = File.GetLastWriteTimeUtc(Destination);
        var journal = new DraftJournal(directory);
        var grant = ReportGrant.ForFolder(Path.Combine(directory, "selected"), default);
        using var review = await journal.PrepareExistingReportAsync(intent, grant, default);
        Assert.Equal(RunEvent.WriteIntent, (await journal.RecoverAsync(default))?.Last);
        Assert.Throws<IOException>(() => File.Move(Destination, Destination + ".old"));
        Assert.Throws<IOException>(() => File.WriteAllText(Destination, "changed"));
        var accepted = await journal.AcceptExistingReportAsync(intent, review, default, () =>
        {
            Assert.Throws<IOException>(() => File.Move(Destination, Destination + ".old"));
            Assert.Throws<IOException>(() => File.WriteAllText(Destination, "changed"));
        });
        Assert.Equal(RunEvent.ReconciledExisting, accepted.Last);
        Assert.Equal(expected, File.ReadAllBytes(Destination));
        Assert.Equal(lastWrite, File.GetLastWriteTimeUtc(Destination));
        Assert.Equal(new[] { Destination }, Directory.GetFileSystemEntries(Path.Combine(directory, "selected")));
        var recovered = Assert.IsType<DraftRun>(await journal.RecoverAsync(default));
        Assert.Equal(new[]
        {
            RunEvent.Drafting, RunEvent.Pending, RunEvent.WriteIntent, RunEvent.ReconciledExisting
        }, recovered.Events);
        await Assert.ThrowsAsync<InvalidTransitionException>(() => journal.BeginAsync(Destination, default));
        var closed = await journal.AcknowledgeUnresolvedAsync(recovered, default);
        Assert.Equal(RunEvent.ClosedUnresolved, closed.Last);
        Assert.Equal(closed.Events, (await journal.RecoverAsync(default))?.Events);
        Assert.Equal(expected, File.ReadAllBytes(Destination));
    }

    [NtfsTheory]
    [InlineData("missing")]
    [InlineData("changed")]
    [InlineData("locked")]
    [InlineData("file-grant")]
    public async Task PreparingExistingReportRejectsUnverifiedCandidate(string failure)
    {
        var intent = await InterruptAsync(WritePoint.Saved);
        var folder = Path.Combine(directory, "selected");
        if (failure == "missing") File.Delete(Destination);
        if (failure == "changed") File.WriteAllText(Destination, "changed");
        if (failure == "file-grant") File.WriteAllText(Path.Combine(folder, "meeting-one.md"), "fixture");
        using var locked = failure == "locked"
            ? new FileStream(Destination, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null;
        using var grant = failure == "file-grant"
            ? ReportGrant.ForFile(Path.Combine(folder, "meeting-one.md"), default)
            : ReportGrant.ForFolder(folder, default);
        var journal = new DraftJournal(directory);
        await Assert.ThrowsAsync<NoteException>(() => journal.PrepareExistingReportAsync(intent, grant, default));
        Assert.Equal(RunEvent.WriteIntent, (await journal.RecoverAsync(default))?.Last);
        await Assert.ThrowsAsync<InvalidTransitionException>(() => journal.BeginAsync(Destination, default));
        if (failure == "changed") Assert.Equal("changed", File.ReadAllText(Destination));
    }

    [NtfsFact]
    public async Task PreparingExistingReportRejectsDifferentDestination()
    {
        var intent = await InterruptAsync(WritePoint.Saved);
        var folder = Path.Combine(directory, "other");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "weekly-report.md"), Proposal);
        using var grant = ReportGrant.ForFolder(folder, default);
        var journal = new DraftJournal(directory);
        await Assert.ThrowsAsync<InvalidTransitionException>(() =>
            journal.PrepareExistingReportAsync(intent, grant, default));
        Assert.Equal(RunEvent.WriteIntent, (await journal.RecoverAsync(default))?.Last);
        Assert.Equal(Proposal, File.ReadAllText(Destination));
    }

    [NtfsFact]
    public async Task PreparingExistingReportRejectsExistingWritableMapping()
    {
        var intent = await InterruptAsync(WritePoint.Saved);
        using var mapping = MemoryMappedFile.CreateFromFile(Destination, FileMode.Open, null, 0,
            MemoryMappedFileAccess.ReadWrite);
        using var view = mapping.CreateViewAccessor();
        mapping.Dispose();
        using var grant = ReportGrant.ForFolder(Path.Combine(directory, "selected"), default);
        var journal = new DraftJournal(directory);
        await Assert.ThrowsAsync<NoteException>(() => journal.PrepareExistingReportAsync(intent, grant, default));
        Assert.Equal(RunEvent.WriteIntent, (await journal.RecoverAsync(default))?.Last);
    }

    [NtfsFact]
    public async Task ExistingReportDecisionCannotOutliveAnUnresolvedAcknowledgment()
    {
        var intent = await InterruptAsync(WritePoint.Saved);
        var journal = new DraftJournal(directory);
        var grant = ReportGrant.ForFolder(Path.Combine(directory, "selected"), default);
        using var review = await journal.PrepareExistingReportAsync(intent, grant, default);
        var closed = await journal.AcknowledgeUnresolvedAsync(intent, default);
        await Assert.ThrowsAsync<InvalidTransitionException>(() =>
            journal.AcceptExistingReportAsync(intent, review, default));
        Assert.Equal(closed.Events, (await journal.RecoverAsync(default))?.Events);
        Assert.Equal(Proposal, File.ReadAllText(Destination));
    }

    [NtfsFact]
    public async Task ExistingReportReviewRequiresFreshExplicitAcceptance()
    {
        await InterruptAsync(WritePoint.Saved);
        var recorder = new RecordingWriter();
        using var model = new DraftViewModel(_ => throw new InvalidOperationException(),
            _ => Task.FromResult(Path.GetDirectoryName(Destination)), new DraftJournal(directory), recorder);
        await model.RecoverAsync();
        Assert.False(model.AcceptExistingReportCommand.CanExecute(null));
        Assert.Equal(RunEvent.WriteIntent, (await new DraftJournal(directory).RecoverAsync(default))?.Last);

        await model.PrepareExistingReportCommand.ExecuteAsync(null);
        Assert.Equal(DraftState.ReviewingExisting, model.State);
        Assert.Contains("does not prove who created the file", model.Status);
        Assert.Contains("original write remains uncertain", model.Status);
        Assert.Contains(Destination, model.RunDetails);
        Assert.Equal(Proposal, model.Draft);
        Assert.Equal(RunEvent.WriteIntent, (await new DraftJournal(directory).RecoverAsync(default))?.Last);
        Assert.True(model.AcceptExistingReportCommand.CanExecute(null));
        await model.AcceptExistingReportCommand.ExecuteAsync(null);
        Assert.Equal(DraftState.ReviewWrite, model.State);
        Assert.Contains("original write remains uncertain", model.Status);
        Assert.True(model.CanAcknowledge);
        Assert.False(model.CanConfigure);
        Assert.Equal(0, recorder.Count);
        Assert.Equal(Proposal, File.ReadAllText(Destination));

        using var reopened = ReviewModel();
        await reopened.RecoverAsync();
        Assert.Equal(DraftState.ReviewWrite, reopened.State);
        Assert.Contains("does not prove who created", reopened.Status);
        Assert.True(reopened.CanAcknowledge);
        Assert.False(reopened.CanConfigure);
        Assert.False(reopened.AcceptExistingReportCommand.CanExecute(null));
    }

    [NtfsFact]
    public async Task CancellingExistingReportReviewReleasesLockWithoutAcceptance()
    {
        await InterruptAsync(WritePoint.Saved);
        var recorder = new RecordingWriter();
        using var model = new DraftViewModel(_ => throw new InvalidOperationException(),
            _ => Task.FromResult(Path.GetDirectoryName(Destination)), new DraftJournal(directory), recorder);
        await model.RecoverAsync();
        await model.PrepareExistingReportCommand.ExecuteAsync(null);
        Assert.Equal(DraftState.ReviewingExisting, model.State);
        model.CancelExistingReportCommand.Execute(null);
        Assert.Equal(DraftState.ReviewWrite, model.State);
        Assert.False(model.AcceptExistingReportCommand.CanExecute(null));
        Assert.Equal(RunEvent.WriteIntent, (await new DraftJournal(directory).RecoverAsync(default))?.Last);
        Assert.Equal(Proposal, File.ReadAllText(Destination));
        Assert.Equal(0, recorder.Count);
    }

    [NtfsFact]
    public async Task StaleExistingAcceptanceReportsThatTheJournalMustBeReopened()
    {
        var intent = await InterruptAsync(WritePoint.Saved);
        using var model = ReviewModel();
        await model.RecoverAsync();
        await model.PrepareExistingReportCommand.ExecuteAsync(null);
        Assert.Equal(DraftState.ReviewingExisting, model.State);
        await new DraftJournal(directory).AcknowledgeUnresolvedAsync(intent, default);

        await model.AcceptExistingReportCommand.ExecuteAsync(null);
        Assert.Equal(DraftState.ReviewWrite, model.State);
        Assert.Contains("Could not confirm whether the local journal recorded your acceptance", model.Status);
        Assert.Contains("Reopen the app to check the journal", model.Status);
        Assert.False(model.AcceptExistingReportCommand.CanExecute(null));
        Assert.Equal(RunEvent.ClosedUnresolved, (await new DraftJournal(directory).RecoverAsync(default))?.Last);
        Assert.Equal(Proposal, File.ReadAllText(Destination));
    }

    [NtfsTheory]
    [InlineData("missing")]
    [InlineData("changed")]
    [InlineData("locked")]
    [InlineData("cancelled")]
    public async Task FailedExistingReportReviewNeverOffersAcceptance(string failure)
    {
        await InterruptAsync(WritePoint.Saved);
        if (failure == "missing") File.Delete(Destination);
        if (failure == "changed") File.WriteAllText(Destination, "changed");
        using var locked = failure == "locked"
            ? new FileStream(Destination, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null;
        var recorder = new RecordingWriter();
        using var model = new DraftViewModel(_ => throw new InvalidOperationException(),
            _ => Task.FromResult(failure == "cancelled" ? null : Path.GetDirectoryName(Destination)),
            new DraftJournal(directory), recorder);
        await model.RecoverAsync();
        await model.PrepareExistingReportCommand.ExecuteAsync(null);
        Assert.Equal(DraftState.ReviewWrite, model.State);
        Assert.False(model.AcceptExistingReportCommand.CanExecute(null));
        Assert.Equal(RunEvent.WriteIntent, (await new DraftJournal(directory).RecoverAsync(default))?.Last);
        Assert.Equal(0, recorder.Count);
        if (failure == "changed") Assert.Equal("changed", File.ReadAllText(Destination));
    }

    [NtfsTheory]
    [InlineData("ReconcileBefore", false)]
    [InlineData("ReconcileAfter", true)]
    public async Task ForcedExitDuringExistingAcceptanceDoesNotWriteReport(string checkpoint, bool accepted)
    {
        var intent = await InterruptAsync(WritePoint.Saved);
        var bytes = File.ReadAllBytes(Destination);
        var lastWrite = File.GetLastWriteTimeUtc(Destination);
        using var child = StartWriter(intent.Id, checkpoint);
        try
        {
            await AwaitCheckpointAsync(child, checkpoint, 0);
        }
        finally
        {
            if (!child.HasExited) child.Kill();
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        Assert.Empty(await child.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        var journal = new DraftJournal(directory);
        for (int i = 0; i < 2; i++)
        {
            var recovered = Assert.IsType<DraftRun>(await journal.RecoverAsync(default));
            Assert.Equal(accepted ? RunEvent.ReconciledExisting : RunEvent.WriteIntent, recovered.Last);
            Assert.Contains(RunEvent.WriteIntent, recovered.Events);
            await Assert.ThrowsAsync<InvalidTransitionException>(() => journal.BeginAsync(Destination, default));
            Assert.Equal(bytes, File.ReadAllBytes(Destination));
            Assert.Equal(lastWrite, File.GetLastWriteTimeUtc(Destination));
        }
    }

    [Fact]
    public void ReadFullyContinuesAfterShortReadsAtTheCorrectOffset()
    {
        byte[] bytes = new byte[5];
        ReportGrant.ReadFully(bytes, (buffer, offset) =>
        {
            int count = Math.Min(buffer.Length, 2);
            "abcde"u8.Slice(offset, count).CopyTo(buffer);
            return count;
        }, default);
        Assert.Equal("abcde"u8.ToArray(), bytes);
    }

    [Fact]
    public void ReadFullyRejectsEarlyEndOfFile()
    {
        var error = Assert.Throws<NoteException>(() =>
            ReportGrant.ReadFully(new byte[3], (_, offset) => offset == 0 ? 1 : 0, default));
        Assert.Equal(ReadFailure.Unreadable, error.Failure);
    }

    [Fact]
    public void ReadFullyChecksCancellationBetweenShortReads()
    {
        using var source = new CancellationTokenSource();
        int reads = 0;
        Assert.ThrowsAny<OperationCanceledException>(() => ReportGrant.ReadFully(new byte[3], (_, _) =>
        {
            reads++;
            source.Cancel();
            return 1;
        }, source.Token));
        Assert.Equal(1, reads);
    }

    [NtfsFact]
    public async Task CancellationAfterIntentDoesNotCreateOrRestoreApproval()
    {
        var run = await CreatePendingAsync();
        using var grant = ReportGrant.ForFolder(Path.Combine(directory, "selected"), default);
        var approval = new ExactApproval(Desktop.Proposal.For(run, grant, TargetState.Absent), grant);
        using var source = new CancellationTokenSource();
        var recorder = new RecordingWriter(point =>
        {
            if (point == WritePoint.BeforeCreate) source.Cancel();
        });
        var result = await new DraftJournal(directory).DecideAsync(run, approval, recorder, source.Token);
        Assert.Equal(RunEvent.WriteIntent, result.Last);
        Assert.Equal(0, recorder.Count);
        await CheckRecoveryAsync();
        Assert.False(File.Exists(Destination));
    }

    [NtfsTheory]
    [InlineData("missing")]
    [InlineData("replacement")]
    [InlineData("changed")]
    [InlineData("folder")]
    [InlineData("unbound")]
    public async Task UncertainReportRequiresReviewEvenAfterReceipt(string change)
    {
        var run = await CreatePendingAsync();
        var folder = Path.Combine(directory, "selected");
        using var grant = ReportGrant.ForFolder(folder, default);
        var approval = new ExactApproval(Desktop.Proposal.For(run, grant, TargetState.Absent), grant);
        var recorder = new RecordingWriter();
        var saved = await new DraftJournal(directory).DecideAsync(run, approval, recorder, default);
        Assert.Equal(RunEvent.Verified, saved.Last);
        Assert.Equal(1, recorder.Count);
        switch (change)
        {
            case "missing": File.Delete(Destination); break;
            case "replacement":
                File.Move(Destination, Destination + ".old");
                File.WriteAllText(Destination, Proposal);
                break;
            case "changed": File.WriteAllText(Destination, Proposal.Replace("café", "CAfé")); break;
            case "folder":
                Directory.Move(folder, folder + "-old");
                Directory.CreateDirectory(folder);
                File.Move(Path.Combine(folder + "-old", "weekly-report.md"), Destination);
                break;
            case "unbound": ExecuteFixtureSql("UPDATE report_intents SET created_file = NULL"); break;
        }
        var baseline = File.Exists(Destination) ? File.ReadAllBytes(Destination) : null;
        using var fresh = ReportGrant.ForFolder(folder, default);
        var journal = new DraftJournal(directory);
        if (change == "unbound")
            await Assert.ThrowsAsync<InvalidTransitionException>(() => journal.CompareReportAsync(saved, fresh, default));
        else
            await Assert.ThrowsAsync<NoteException>(() => journal.CompareReportAsync(saved, fresh, default));
        await CheckRecoveryAsync();
        Assert.Equal(RunEvent.Verified, (await journal.RecoverAsync(default))?.Last);
        Assert.Equal(baseline, File.Exists(Destination) ? File.ReadAllBytes(Destination) : null);
    }

    // Only the child executable enters here; the test runner discovers tests via the adapter.
    internal static async Task Main(string[] args)
    {
        if (args is not [var directory, var id, var checkpoint]) return;
        var journal = new DraftJournal(directory);
        if (checkpoint is "BeforeCreate" or "Flushed" or "Saved" or "Receipt")
        {
            var run = await journal.RecoverAsync(default);
            if (run is null || run.Id != Guid.Parse(id) || run.Draft != Proposal) return;
            using var grant = ReportGrant.ForFolder(Path.Combine(directory, "selected"), default);
            var approval = new ExactApproval(Desktop.Proposal.For(run, grant, TargetState.Absent), grant);
            await journal.DecideAsync(run, approval, new RecordingWriter(point =>
            {
                if (point == WritePoint.Created) Console.WriteLine(point);
                if (point.ToString() == checkpoint) Pause();
            }), default);
            return;
        }
        if (checkpoint is "ReconcileBefore" or "ReconcileAfter")
        {
            var run = await journal.RecoverAsync(default);
            if (run is null || run.Id != Guid.Parse(id) || run.Draft != Proposal) return;
            using var grant = ReportGrant.ForFolder(Path.Combine(directory, "selected"), default);
            using var review = await journal.PrepareExistingReportAsync(run, grant, default);
            await journal.AcceptExistingReportAsync(run, review, default,
                checkpoint == "ReconcileBefore" ? Pause : null);
            if (checkpoint == "ReconcileAfter") Pause();
            return;
        }
        if (checkpoint is not ("before" or "after")) return;
        await journal.FinishAsync(Guid.Parse(id), RunEvent.Pending, Proposal, default,
            args[2] == "before" ? Pause : null);
        if (args[2] == "after") Pause();

        void Pause()
        {
            Console.WriteLine(args[2]);
            Console.Out.Flush();
            Console.ReadLine();
        }
    }
}
