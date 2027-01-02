using Microsoft.Data.Sqlite;
using Xunit;

namespace Desktop.Tests;

public sealed class RecoveredApprovalTests : IDisposable
{
    private readonly string root = Directory.CreateDirectory(Path.GetFullPath(Guid.NewGuid().ToString("N"))).FullName;
    private string Selected => Path.Combine(root, "selected");
    private string Storage => Path.Combine(root, "journal");
    private string Destination => Path.Combine(Selected, "weekly-report.md");

    private async Task<DraftRun> PendingAsync()
    {
        Directory.CreateDirectory(Selected);
        var journal = new DraftJournal(Storage);
        var run = await journal.BeginAsync(Destination, default);
        return await journal.FinishAsync(run.Id, RunEvent.Pending, "Reviewed synthetic draft", default);
    }

    private DraftViewModel Model(string folder, RecordingWriter? recorder = null) =>
        new(_ => throw new InvalidOperationException("The recovered draft must not regenerate."),
            _ => Task.FromResult<string?>(folder), new DraftJournal(Storage), recorder);

    [NtfsFact]
    public async Task Scripted_fixture_draft_survives_reopen_and_creates_exact_reviewed_bytes()
    {
        Directory.CreateDirectory(Selected);
        File.WriteAllText(Path.Combine(Selected, "meeting-one.md"), Fixture.First);
        File.WriteAllText(Path.Combine(Selected, "meeting-two.md"), Fixture.Second);
        string draft;
        using (var original = new DraftViewModel(fail => new FixtureClient(fail),
            _ => Task.FromResult<string?>(Selected), new DraftJournal(Storage)))
        {
            await original.SelectCommand.ExecuteAsync(null);
            await original.StartAsync();
            draft = original.Draft;
        }
        var run = await new DraftJournal(Storage).RecoverAsync(default);
        Assert.NotNull(run);
        Assert.Contains("publish the guide on Friday", draft);
        Assert.Contains("postpone the demo until Monday", draft);
        Assert.Contains("Who will review the guide?", draft);
        Assert.Contains("Is a rehearsal needed?", draft);
        using var reopened = Model(Selected);
        await reopened.RecoverAsync();
        Assert.Equal(draft, reopened.Draft);
        Assert.False(reopened.ApproveCommand.CanExecute(null));

        await reopened.ReauthorizeCommand.ExecuteAsync(null);
        Assert.False(File.Exists(Destination));
        await reopened.ApproveCommand.ExecuteAsync(null);

        Assert.Equal(DraftState.Verified, reopened.State);
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(draft), File.ReadAllBytes(Destination));
        Assert.Equal(run.Id, (await new DraftJournal(Storage).RecoverAsync(default))?.Id);
    }

    [NtfsFact]
    public async Task Current_selection_and_separate_approval_preserve_the_recovered_run()
    {
        var run = await PendingAsync();
        using var model = Model(Selected);
        await model.RecoverAsync();
        Assert.False(model.ApproveCommand.CanExecute(null));
        Assert.True(model.CanReauthorize);

        await model.ReauthorizeCommand.ExecuteAsync(null);

        Assert.True(model.ApproveCommand.CanExecute(null));
        Assert.False(File.Exists(Destination));
        Assert.Equal(run.Id, (await new DraftJournal(Storage).RecoverAsync(default))?.Id);
        await model.ApproveCommand.ExecuteAsync(null);
        Assert.Equal(DraftState.Verified, model.State);
        Assert.Equal(Destination, model.VerifiedReportReference);
        Assert.Equal("No action required.", model.RecoveryAction);
        Assert.Equal(run.Draft, File.ReadAllText(Destination));
        var reopened = await new DraftJournal(Storage).RecoverAsync(default);
        Assert.Equal(run.Id, reopened?.Id);
        Assert.Equal(RunEvent.Verified, reopened?.Last);
        using var historical = Model(Selected);
        await historical.RecoverAsync();
        Assert.Null(historical.VerifiedReportReference);
        Assert.Contains("read-only comparison", historical.RecoveryAction);
        Assert.DoesNotContain("No action required", historical.RecoveryAction);
    }

    [NtfsFact]
    public async Task Current_recreated_folder_may_be_explicitly_selected_without_claiming_origin()
    {
        var run = await PendingAsync();
        Directory.Move(Selected, Selected + "-old");
        Directory.CreateDirectory(Selected);
        using var model = Model(Selected);
        await model.RecoverAsync();

        await model.ReauthorizeCommand.ExecuteAsync(null);

        Assert.True(model.ApproveCommand.CanExecute(null));
        Assert.False(File.Exists(Destination));
        await model.ApproveCommand.ExecuteAsync(null);
        Assert.Equal(run.Draft, File.ReadAllText(Destination));
        Assert.False(File.Exists(Path.Combine(Selected + "-old", "weekly-report.md")));
    }

    [NtfsFact]
    public async Task Different_destination_does_not_authorize_or_change_files()
    {
        var run = await PendingAsync();
        var other = Directory.CreateDirectory(Path.Combine(root, "other")).FullName;
        using var model = Model(other);
        await model.RecoverAsync();

        await model.ReauthorizeCommand.ExecuteAsync(null);

        Assert.False(model.ApproveCommand.CanExecute(null));
        Assert.True(model.CanReauthorize);
        var recovered = await new DraftJournal(Storage).RecoverAsync(default);
        Assert.Equal(run.Id, recovered?.Id);
        Assert.Equal(RunEvent.Pending, recovered?.Last);
        Assert.Equal(run.Draft, recovered?.Draft);
        Assert.Empty(Directory.GetFiles(other));
        Assert.Empty(Directory.GetFiles(Selected));
    }

    [NtfsFact]
    public async Task Existing_target_blocks_reauthorization()
    {
        var run = await PendingAsync();
        File.WriteAllText(Destination, "Existing report");
        using var model = Model(Selected);
        await model.RecoverAsync();

        await model.ReauthorizeCommand.ExecuteAsync(null);

        Assert.False(model.ApproveCommand.CanExecute(null));
        Assert.Equal("Existing report", File.ReadAllText(Destination));
        var recovered = await new DraftJournal(Storage).RecoverAsync(default);
        Assert.Equal(run.Id, recovered?.Id);
        Assert.Equal(RunEvent.Pending, recovered?.Last);
        Assert.Equal(run.Draft, recovered?.Draft);
    }

    [NtfsFact]
    public async Task Changed_durable_draft_cannot_use_the_reviewed_approval()
    {
        await PendingAsync();
        var recorder = new RecordingWriter();
        using var model = Model(Selected, recorder);
        await model.RecoverAsync();
        await model.ReauthorizeCommand.ExecuteAsync(null);
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(Storage, "drafts.sqlite"), Pooling = false
        }.ToString()))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "UPDATE summaries SET draft = 'changed'";
            command.ExecuteNonQuery();
        }

        await model.ApproveCommand.ExecuteAsync(null);

        Assert.Equal(DraftState.InvalidTransition, model.State);
        Assert.Equal(0, recorder.Count);
        Assert.False(File.Exists(Destination));
    }

    [NtfsFact]
    public async Task Replaced_folder_after_selection_blocks_approval()
    {
        await PendingAsync();
        using var model = Model(Selected);
        await model.RecoverAsync();
        await model.ReauthorizeCommand.ExecuteAsync(null);
        Directory.Move(Selected, Selected + "-old");
        Directory.CreateDirectory(Selected);

        await model.ApproveCommand.ExecuteAsync(null);

        Assert.False(File.Exists(Destination));
        Assert.False(File.Exists(Path.Combine(Selected + "-old", "weekly-report.md")));
        Assert.Equal(RunEvent.Pending, (await new DraftJournal(Storage).RecoverAsync(default))?.Last);
    }

    [NtfsFact]
    public async Task Target_created_after_selection_is_not_replaced()
    {
        await PendingAsync();
        using var model = Model(Selected);
        await model.RecoverAsync();
        await model.ReauthorizeCommand.ExecuteAsync(null);
        File.WriteAllText(Destination, "Existing report");

        await model.ApproveCommand.ExecuteAsync(null);

        Assert.Equal("Existing report", File.ReadAllText(Destination));
        Assert.Equal(RunEvent.Pending, (await new DraftJournal(Storage).RecoverAsync(default))?.Last);
        Assert.False(model.ApproveCommand.CanExecute(null));
    }

    [NtfsFact]
    public async Task Interrupted_write_is_not_reauthorized_or_retried()
    {
        var run = await PendingAsync();
        DraftViewModel? model = null;
        var recorder = new RecordingWriter(point =>
        {
            if (point == WritePoint.Saved) model?.Stop();
        });
        using (model = Model(Selected, recorder))
        {
            await model.RecoverAsync();
            await model.ReauthorizeCommand.ExecuteAsync(null);
            await model.ApproveCommand.ExecuteAsync(null);
        }
        using var reopened = Model(Selected, recorder);
        await reopened.RecoverAsync();

        Assert.Equal(DraftState.ReviewWrite, reopened.State);
        Assert.False(reopened.CanReauthorize);
        Assert.False(reopened.ReauthorizeCommand.CanExecute(null));
        Assert.False(reopened.ApproveCommand.CanExecute(null));
        Assert.Null(reopened.VerifiedReportReference);
        Assert.Equal(RunEvent.WriteIntent, (await new DraftJournal(Storage).RecoverAsync(default))?.Last);
        Assert.Equal(1, recorder.Count);
        Assert.Equal(run.Draft, File.ReadAllText(Destination));
    }

    [NtfsFact]
    public async Task Denial_after_reopening_needs_no_folder_access()
    {
        var run = await PendingAsync();
        using var model = Model(Path.Combine(root, "not-selected"));
        await model.RecoverAsync();
        Directory.Move(Selected, Selected + "-old");

        await model.DenyCommand.ExecuteAsync(null);

        Assert.Equal(DraftState.Declined, model.State);
        Assert.Equal(RunEvent.Declined, (await new DraftJournal(Storage).RecoverAsync(default))?.Last);
        Assert.Equal(run.Id, (await new DraftJournal(Storage).RecoverAsync(default))?.Id);
        Assert.Empty(Directory.GetFiles(Selected + "-old"));
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
