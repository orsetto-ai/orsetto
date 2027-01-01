using Microsoft.Data.Sqlite;
using Xunit;

namespace Desktop.Tests;

public sealed class RecoveryViewModelTests
{
    [Theory]
    [InlineData("timeout")]
    [InlineData("empty")]
    [InlineData("truncated")]
    [InlineData("cancel")]
    public async Task FailureKeepsOriginalsAndNextTurnWithoutRepeatingTheMarker(string scenario)
    {
        using var model = new RecoveryViewModel();
        Assert.False(model.NextCommand.CanExecute(null));
        Assert.False(model.TimeoutCommand.CanExecute(null));
        await model.PrepareCommand.ExecuteAsync(null);
        Assert.Equal(DemoState.Ready, model.State);
        var store = Assert.IsType<ConversationStore>(model.Store);
        var before = store.Entries();
        Assert.Equal(82, before.Count);
        Assert.Equal(RecoveryViewModel.Text("Constraint"), before[40].Content);
        var previous = Assert.IsType<ConversationSummary>(store.CurrentSummary());
        Assert.Contains(before[40].Content, previous.Text);
        var (command, state, status) = scenario switch
        {
            "empty" => (model.EmptyCommand, DemoState.Empty, SummaryStatus.Empty),
            "truncated" => (model.TruncateCommand, DemoState.Truncated, SummaryStatus.Truncated),
            "cancel" => (model.TimeoutCommand, DemoState.Cancelled, SummaryStatus.Cancelled),
            _ => (model.TimeoutCommand, DemoState.TimedOut, SummaryStatus.TimedOut)
        };
        var announcements = new List<string>();
        model.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(model.Announcement)) announcements.Add(model.Announcement);
        };
        var run = command.ExecuteAsync(null);
        Assert.True(model.CancelCommand.CanExecute(null));
        Assert.False(model.PrepareCommand.CanExecute(null));
        Assert.False(model.NextCommand.CanExecute(null));
        Assert.False(model.EmptyCommand.CanExecute(null));
        if (scenario == "cancel")
        {
            await model.AttemptStarted!.WaitAsync(TimeSpan.FromSeconds(4));
            Assert.Equal(SummaryStatus.Started, store.LatestStatus());
            model.CancelCommand.Execute(null);
        }
        await run.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(state, model.State);
        Assert.Equal(status, store.LatestStatus());
        Assert.Equal(before, store.Entries());
        Assert.Contains(previous.Text, model.Details);
        Assert.Contains(model.Status, model.Announcement);
        Assert.Contains(model.Details, model.Announcement);
        Assert.Contains(before[80].Content, model.Announcement);
        Assert.Contains(before[81].Content, model.Announcement);
        Assert.Equal(model.Announcement, Assert.Single(announcements, text => text.Contains(previous.Text)));
        Assert.False(model.CancelCommand.CanExecute(null));
        Assert.True(model.NextCommand.CanExecute(null));
        announcements.Clear();
        await model.NextCommand.ExecuteAsync(null);
        Assert.Equal(DemoState.Next, model.State);
        Assert.False(model.NextCommand.CanExecute(null));
        var context = store.NextTurn();
        Assert.Equal(previous.Attempt, context.Summary?.Attempt);
        Assert.Equal(previous.Text, context.Summary?.Text);
        Assert.Equal(previous.Sources, context.Summary?.Sources);
        Assert.Equal(before[80], Assert.Single(context.Pins));
        Assert.Equal(before[81], Assert.Single(context.ToolResults));
        var turn = Assert.Single(context.UncoveredMessages);
        Assert.Equal(RecoveryViewModel.Text("Turn"), turn.Content);
        Assert.Contains(turn.Content, model.Details);
        Assert.Contains(turn.Content, model.Announcement);
        Assert.Equal(model.Announcement, Assert.Single(announcements, text => text.Contains(previous.Text)));
        Assert.Equal(before.Append(turn), store.Entries());
    }

    [Fact]
    public async Task CloseCancelsAndInvalidatesTheStore()
    {
        using var model = new RecoveryViewModel();
        await model.PrepareCommand.ExecuteAsync(null);
        var store = Assert.IsType<ConversationStore>(model.Store);
        var run = model.TimeoutCommand.ExecuteAsync(null);
        await model.AttemptStarted!.WaitAsync(TimeSpan.FromSeconds(4));
        Assert.Equal(SummaryStatus.Started, store.LatestStatus());
        model.Dispose();
        await run.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(model.PrepareCommand.CanExecute(null));
        Assert.False(model.NextCommand.CanExecute(null));
        Assert.Throws<ObjectDisposedException>(() => store.Entries());
    }

    [Fact]
    public async Task CannotReportRetentionWhenAnExtraToolResultAppears()
    {
        using var model = new RecoveryViewModel();
        await model.PrepareCommand.ExecuteAsync(null);
        model.Store!.Append(ConversationEntryKind.ToolResult, "Unexpected second marker.");
        await model.EmptyCommand.ExecuteAsync(null);
        Assert.Equal(DemoState.VerificationFailed, model.State);
        Assert.Equal(RecoveryViewModel.Text("VerificationFailed"), model.Announcement);
        Assert.Empty(model.Details);
        Assert.False(model.NextCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(false, "SummaryFailed")]
    [InlineData(true, "CleanupFailed")]
    public async Task GeneratorFaultReportsOnlyItsLocalizedCategory(bool late, string category)
    {
        using var model = new RecoveryViewModel(new FaultingGenerator(late));
        await model.PrepareCommand.ExecuteAsync(null);
        var store = Assert.IsType<ConversationStore>(model.Store);
        var original = store.Entries();
        var run = model.TimeoutCommand.ExecuteAsync(null);
        if (late)
        {
            await model.AttemptStarted!.WaitAsync(TimeSpan.FromSeconds(4));
            model.CancelCommand.Execute(null);
        }
        await run.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(late ? SummaryStatus.Cancelled : SummaryStatus.Failed, store.LatestStatus());
        Assert.Equal(original, store.Entries());
        Assert.Equal(RecoveryViewModel.Text(category), model.Announcement);
        Assert.DoesNotContain("synthetic diagnostic", model.Announcement);
        Assert.Empty(model.Details);
        Assert.False(model.NextCommand.CanExecute(null));
        Assert.True(model.PrepareCommand.CanExecute(null));
    }

    private sealed class FaultingGenerator(bool late) : ISummaryGenerator
    {
        public async Task<SummaryResponse> GenerateAsync(SummaryRequest request, CancellationToken token)
        {
            if (late)
            {
                // Only the abandoned-work cleanup cancels the generator's own token.
                var stopping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var registration = token.Register(() => stopping.TrySetResult());
                await stopping.Task;
            }
            throw new InvalidOperationException("synthetic diagnostic: " + request.Messages[40].Content);
        }
    }

    [Fact]
    public void MemoryJournalsAreIsolatedAndVanishAfterTheLastLease()
    {
        using var first = new MemoryConversation();
        using var second = new MemoryConversation();
        var settings = new SqliteConnectionStringBuilder(first.ConnectionString);
        Assert.Equal(SqliteOpenMode.Memory, settings.Mode);
        Assert.Equal(SqliteCacheMode.Shared, settings.Cache);
        Assert.False(settings.Pooling);
        Assert.NotEqual(first.ConnectionString, second.ConnectionString);
        first.Store.Append(ConversationEntryKind.Pin, "Synthetic pin");
        Assert.Single(first.Store.Entries());
        Assert.Empty(second.Store.Entries());
        first.Dispose();
        Assert.Throws<ObjectDisposedException>(() => first.Store.Append(ConversationEntryKind.User, "Stale"));
        using var fresh = new SqliteConnection(settings.ToString());
        fresh.Open();
        using var check = fresh.CreateCommand();
        check.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table'";
        Assert.Equal(0L, check.ExecuteScalar());
    }
}
