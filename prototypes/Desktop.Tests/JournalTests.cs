using System.Diagnostics;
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

        var expected = approveFirst ? RunEvent.SimulationEnded : RunEvent.Declined;
        Assert.Equal(expected, winner.Last);
        var reopened = Assert.IsType<DraftRun>(await new DraftJournal(directory).RecoverAsync(default));
        Assert.Equal(run.Id, reopened.Id);
        Assert.Equal(new[] { RunEvent.Drafting, RunEvent.Pending, expected }, reopened.Events);
        Assert.Equal(approveFirst ? 1 : 0, recorder.Count);
        Assert.Equal(approveFirst ? proposal : null, recorder.Last);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(directory, "selected")));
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

    // Only the child executable enters here; the test runner discovers tests via the adapter.
    internal static async Task Main(string[] args)
    {
        if (args is not [var directory, var id, "before" or "after"]) return;
        var journal = new DraftJournal(directory);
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
