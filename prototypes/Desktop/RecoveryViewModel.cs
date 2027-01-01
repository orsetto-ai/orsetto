using System.Globalization;
using System.Resources;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Data.Sqlite;

namespace Desktop;

internal enum DemoState
{
    Initial, Preparing, Ready, Running, Cancelling, Empty, Truncated, TimedOut, Cancelled, Reading, Next,
    JournalFailed, VerificationFailed, CleanupFailed, PreparationFailed, SummaryFailed, NextFailed
}

public sealed class RecoveryViewModel : ObservableObject, IDisposable
{
    private static readonly ResourceManager Resources = new("Desktop.Messages", typeof(RecoveryViewModel).Assembly);
    internal static string Text(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, Resources.GetString("Recovery" + key)!, args);

    private readonly ISummaryGenerator? replacement;
    private MemoryConversation? session;
    private CancellationTokenSource? pending;
    private bool disposed;
    private IReadOnlyList<ConversationEntry> originals = [];
    private ConversationSummary? previous;
    internal ConversationStore? Store => session?.Store;
    internal Task? AttemptStarted { get; private set; }
    internal DemoState State { get; private set; }
    public string Status => Text(State.ToString());
    public string Details { get; private set; } = "";
    public string Announcement => Details.Length == 0 ? Status : Text("Announcement", Status, Details);
    public string Title => Text("Title");
    public string Notice => Text("Notice");
    public string PrepareLabel => Text("Prepare");
    public string TimeoutLabel => Text("Timeout");
    public string EmptyLabel => Text("TryEmpty");
    public string TruncateLabel => Text("Truncate");
    public string CancelLabel => Text("Cancel");
    public string NextLabel => Text("Continue");
    public AsyncRelayCommand PrepareCommand { get; }
    public AsyncRelayCommand TimeoutCommand { get; }
    public AsyncRelayCommand EmptyCommand { get; }
    public AsyncRelayCommand TruncateCommand { get; }
    public RelayCommand CancelCommand { get; }
    public AsyncRelayCommand NextCommand { get; }

    private bool Idle => !disposed && pending is null;
    private bool CanContinue => Idle && State is DemoState.Empty or DemoState.Truncated or DemoState.TimedOut or DemoState.Cancelled;

    public RecoveryViewModel() : this(null) { }

    internal RecoveryViewModel(ISummaryGenerator? replacement)
    {
        this.replacement = replacement;
        PrepareCommand = new AsyncRelayCommand(PrepareAsync, () => Idle);
        TimeoutCommand = Attempt(SummaryStatus.TimedOut);
        EmptyCommand = Attempt(SummaryStatus.Empty);
        TruncateCommand = Attempt(SummaryStatus.Truncated);
        CancelCommand = new RelayCommand(Cancel, () => !disposed && State == DemoState.Running);
        NextCommand = new AsyncRelayCommand(NextAsync, () => CanContinue);
    }

    private AsyncRelayCommand Attempt(SummaryStatus scenario) =>
        new(() => AttemptAsync(scenario), () => Idle && (State == DemoState.Ready || CanContinue));

    private void Show(DemoState state, string details)
    {
        State = state;
        Details = details;
        OnPropertyChanged(nameof(Details));
        PrepareCommand.NotifyCanExecuteChanged();
        TimeoutCommand.NotifyCanExecuteChanged();
        EmptyCommand.NotifyCanExecuteChanged();
        TruncateCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(Announcement));
    }

    private async Task PrepareAsync()
    {
        if (!Idle) return;
        await RunAsync(DemoState.Preparing, async token =>
        {
            session?.Dispose();
            session = null;
            var memory = new MemoryConversation();
            session = memory;
            for (int i = 1; i <= 80; i++)
            {
                token.ThrowIfCancellationRequested();
                memory.Store.Append(ConversationEntryKind.User, i == 41 ? Text("Constraint") : Text("Message", i));
            }
            memory.Store.Append(ConversationEntryKind.Pin, Text("Pin"));
            memory.Store.Append(ConversationEntryKind.ToolResult, Text("Marker"));
            originals = memory.Store.Entries();
            var seed = new ConversationRecovery(memory, new Script(SummaryStatus.Updated), TimeSpan.FromSeconds(10));
            SummaryOutcome outcome;
            try { outcome = await seed.SummarizeAsync(token); }
            finally { await FinishCleanupAsync(seed); }
            if (outcome.Status != SummaryStatus.Updated || outcome.Summary is null)
                throw new InvalidOperationException();
            previous = outcome.Summary;
            return DemoState.Ready;
        });
    }

    private Task AttemptAsync(SummaryStatus scenario)
    {
        if (!Idle || !(State == DemoState.Ready || CanContinue)) return Task.CompletedTask;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        AttemptStarted = started.Task;
        return RunAsync(DemoState.Running, async token =>
        {
            var service = new ConversationRecovery(session!, new Script(scenario, started, replacement), TimeSpan.FromSeconds(5));
            try
            {
                var result = await service.SummarizeAsync(token);
                return result.Status switch
                {
                    SummaryStatus.Empty => DemoState.Empty,
                    SummaryStatus.TimedOut => DemoState.TimedOut,
                    SummaryStatus.Truncated => DemoState.Truncated,
                    _ => throw new InvalidOperationException()
                };
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return DemoState.Cancelled;
            }
            finally
            {
                started.TrySetCanceled();
                await FinishCleanupAsync(service);
            }
        });
    }

    private static async Task FinishCleanupAsync(ConversationRecovery service)
    {
        try { await service.WhenIdleAsync(); }
        catch (Exception error) { throw new CleanupException(error); }
    }

    private Task NextAsync()
    {
        if (!CanContinue) return Task.CompletedTask;
        return RunAsync(DemoState.Reading, token =>
        {
            token.ThrowIfCancellationRequested();
            Store!.Append(ConversationEntryKind.User, Text("Turn"));
            return Task.FromResult(DemoState.Next);
        });
    }

    private async Task RunAsync(DemoState progress, Func<CancellationToken, Task<DemoState>> operation)
    {
        using var source = new CancellationTokenSource();
        pending = source;
        Show(progress, "");
        DemoState result;
        string details;
        try
        {
            (result, details) = await Task.Run(async () =>
            {
                var state = await operation(source.Token);
                return (state, Inspect(state == DemoState.Next));
            });
        }
        catch (Exception error)
        {
            // Only a localized category crosses the UI boundary, never exception or journal text.
            result = error switch
            {
                CleanupException => DemoState.CleanupFailed,
                SqliteException or ObjectDisposedException => DemoState.JournalFailed,
                EvidenceMismatchException => DemoState.VerificationFailed,
                _ when progress == DemoState.Preparing => DemoState.PreparationFailed,
                _ when progress == DemoState.Reading => DemoState.NextFailed,
                _ => DemoState.SummaryFailed
            };
            details = "";
        }
        finally
        {
            pending = null;
            if (disposed) session?.Dispose();
        }
        if (!disposed) Show(result, details);
    }

    // Never report retention from the script alone. Check the journal and next-turn snapshot.
    private string Inspect(bool next)
    {
        var store = Store ?? throw new InvalidOperationException();
        var entries = store.Entries();
        var context = store.NextTurn();
        if (entries.Count != originals.Count + (next ? 1 : 0) ||
            !entries.Take(originals.Count).SequenceEqual(originals) ||
            context.Summary is not { } summary || previous is null ||
            summary.Attempt != previous.Attempt || summary.Text != previous.Text ||
            !summary.Sources.SequenceEqual(previous.Sources) ||
            !summary.Text.Contains(entries[40].Content, StringComparison.Ordinal) ||
            context.Pins.Count != 1 || context.Pins[0] != originals[80] ||
            context.ToolResults.Count != 1 || context.ToolResults[0] != originals[81] ||
            context.UncoveredMessages.Count != (next ? 1 : 0) ||
            (next && context.UncoveredMessages.Single() != entries[^1]))
            throw new EvidenceMismatchException();
        var evidence = Text("Evidence", originals.Count - 2, entries[40].Content, summary.Text,
            context.Pins.Single().Content, context.ToolResults.Single().Content);
        return next ? Text("Context", evidence, context.UncoveredMessages.Single().Content) : evidence;
    }

    private void Cancel()
    {
        if (disposed || State != DemoState.Running) return;
        Show(DemoState.Cancelling, Details);
        pending?.Cancel();
    }

    public void Dispose()
    {
        disposed = true;
        if (pending is null) session?.Dispose();
        else pending.Cancel();
    }

    private sealed class EvidenceMismatchException : Exception { }
    private sealed class CleanupException(Exception cause) : Exception("Summary cleanup failed.", cause) { }

    private sealed class Script(SummaryStatus scenario, TaskCompletionSource? started = null,
        ISummaryGenerator? replacement = null) : ISummaryGenerator
    {
        public async Task<SummaryResponse> GenerateAsync(SummaryRequest request, CancellationToken token)
        {
            if (scenario == SummaryStatus.Updated)
                return new(Text("Summary", request.Messages[40].Content), SummaryCompletion.Complete);
            // Recovery commits the Started record before entering the generator.
            started?.TrySetResult();
            if (replacement is not null) return await replacement.GenerateAsync(request, token);
            await Task.Delay(scenario == SummaryStatus.TimedOut ? Timeout.Infinite : 1800, token);
            return scenario == SummaryStatus.Truncated
                ? new(Text("Fragment"), SummaryCompletion.Truncated)
                : new("", SummaryCompletion.Complete);
        }
    }
}
