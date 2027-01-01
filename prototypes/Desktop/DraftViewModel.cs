using System.Resources;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.AI;

namespace Desktop;

public enum DraftState
{
    Empty, Checking, Invalid, Ready, Waiting, Stopped, Failed, Pending, Interrupted,
    JournalDenied, JournalFailed, InvalidTransition, Recovering
}

public sealed class DraftViewModel : ObservableObject
{
    private static readonly ResourceManager Resources = new("Desktop.Messages", typeof(DraftViewModel).Assembly);
    private readonly Func<bool, IChatClient> createClient;
    private readonly DraftJournal journal;
    private string? destination;
    private DraftRun? run;
    private CancellationTokenSource? pending;
    private DraftState state;
    private bool simulateFailure;
    private string draft = "";

    internal DraftViewModel(Func<bool, IChatClient> createClient, Func<string, Task<string?>> pickFolder,
        DraftJournal journal)
    {
        this.journal = journal;
        this.createClient = createClient;
        SelectCommand = new AsyncRelayCommand(() => SelectAsync(pickFolder), () => CanConfigure);
        ActionCommand = new AsyncRelayCommand(ToggleAsync, () => destination is not null &&
            State is DraftState.Ready or DraftState.Waiting or DraftState.Stopped or DraftState.Failed,
            AsyncRelayCommandOptions.AllowConcurrentExecutions);
    }

    public AsyncRelayCommand ActionCommand { get; }
    public AsyncRelayCommand SelectCommand { get; }
    private string this[string key] => Resources.GetString(key) ?? throw new MissingManifestResourceException(key);
    public string Title => this["Title"];
    public string Instructions => this["Instructions"];
    public string SelectLabel => this["Select"];
    public string SimulateLabel => this["Simulate"];
    public string PreviewLabel => this["Preview"];
    public string Status => this[State switch
    {
        DraftState.Stopped when destination is null => "RecoveredStopped",
        DraftState.Failed when destination is null => "RecoveredFailed",
        _ => State.ToString()
    }];
    public string RunDetails => run is null ? "" : string.Format(this["RunDetails"], run.Id, run.Destination);
    public bool CanConfigure => State is not (DraftState.Waiting or DraftState.Checking or DraftState.Recovering);
    public string ActionLabel => this[State switch
    {
        DraftState.Waiting => "Stop",
        DraftState.Stopped or DraftState.Failed => "Restart",
        _ => "Start"
    }];

    public DraftState State
    {
        get => state;
        private set
        {
            if (!SetProperty(ref state, value)) return;
            OnPropertyChanged(nameof(Status));
            OnPropertyChanged(nameof(RunDetails));
            OnPropertyChanged(nameof(CanConfigure));
            OnPropertyChanged(nameof(ActionLabel));
            ActionCommand.NotifyCanExecuteChanged();
            SelectCommand.NotifyCanExecuteChanged();
        }
    }

    internal async Task RecoverAsync()
    {
        if (State != DraftState.Empty || pending is not null) return;
        using var source = new CancellationTokenSource();
        pending = source;
        State = DraftState.Recovering;
        try
        {
            run = await journal.RecoverAsync(source.Token);
            Draft = run?.Draft ?? "";
            State = run?.Last switch
            {
                null => DraftState.Empty,
                RunEvent.Pending => DraftState.Pending,
                RunEvent.Stopped => DraftState.Stopped,
                RunEvent.Failed => DraftState.Failed,
                _ => DraftState.Interrupted
            };
        }
        catch (OperationCanceledException)
        {
            State = DraftState.Empty;
        }
        catch (Exception ex) when (ex is JournalException or InvalidTransitionException or UnauthorizedAccessException)
        {
            State = JournalError(ex);
        }
        finally
        {
            pending = null;
        }
    }

    private static DraftState JournalError(Exception ex) => ex switch
    {
        UnauthorizedAccessException => DraftState.JournalDenied,
        InvalidTransitionException => DraftState.InvalidTransition,
        _ => DraftState.JournalFailed
    };

    private async Task SelectAsync(Func<string, Task<string?>> pickFolder)
    {
        if (!CanConfigure) return;
        var previous = State;
        using var source = new CancellationTokenSource();
        pending = source;
        State = DraftState.Checking;
        DraftState result;
        try
        {
            var folder = await pickFolder(SelectLabel);
            source.Token.ThrowIfCancellationRequested();
            result = previous;
            if (folder is not null)
            {
                var matches = await Task.Run(() => Fixture.MatchesAsync(folder, source.Token), source.Token);
                source.Token.ThrowIfCancellationRequested();
                destination = matches ? Path.GetFullPath(Path.Combine(folder, "weekly-report.md")) : null;
                result = matches ? DraftState.Ready : DraftState.Invalid;
            }
        }
        catch (OperationCanceledException)
        {
            result = previous;
        }
        catch (IOException)
        {
            result = DraftState.Invalid;
        }
        catch (UnauthorizedAccessException)
        {
            result = DraftState.Invalid;
        }
        catch (NotSupportedException)
        {
            result = DraftState.Invalid;
        }
        finally
        {
            pending = null;
        }
        if (result == DraftState.Invalid) destination = null;
        if (result is DraftState.Invalid or DraftState.Ready)
        {
            run = null;
            Draft = "";
        }
        State = result;
    }

    public bool SimulateFailure
    {
        get => simulateFailure;
        set
        {
            if (CanConfigure) SetProperty(ref simulateFailure, value);
        }
    }

    public string Draft
    {
        get => draft;
        private set => SetProperty(ref draft, value);
    }

    // The same focused button remains available to cancel while awaiting the worker.
    private Task ToggleAsync()
    {
        if (pending is null) return StartAsync();
        Stop();
        return Task.CompletedTask;
    }

    public void Stop() => pending?.Cancel();

    public async Task StartAsync()
    {
        if (!ActionCommand.CanExecute(null) || pending is not null || destination is null) return;
        using var source = new CancellationTokenSource();
        pending = source;
        var fail = SimulateFailure;
        run = null;
        Draft = "";
        State = DraftState.Waiting;
        DraftState result;
        try
        {
            run = await journal.BeginAsync(destination, source.Token);
            try
            {
                var text = await Task.Run(() => GenerateAsync(fail, source.Token), source.Token);
                run = await journal.FinishAsync(run.Id, RunEvent.Pending, text, source.Token);
                Draft = text;
                result = DraftState.Pending;
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested)
            {
                // Cancellation stops generation, not the short transaction recording that it stopped.
                run = await journal.FinishAsync(run.Id, RunEvent.Stopped, null, CancellationToken.None);
                result = DraftState.Stopped;
            }
            catch (Exception ex) when (ex is DraftUnavailableException or OperationCanceledException)
            {
                run = await journal.FinishAsync(run.Id, RunEvent.Failed, null, CancellationToken.None);
                result = DraftState.Failed;
            }
        }
        catch (OperationCanceledException)
        {
            result = source.IsCancellationRequested ? DraftState.Stopped : DraftState.Failed;
        }
        catch (Exception ex) when (ex is JournalException or InvalidTransitionException or UnauthorizedAccessException)
        {
            result = JournalError(ex);
        }
        finally
        {
            pending = null;
        }
        State = result;
    }

    private async Task<string> GenerateAsync(bool fail, CancellationToken token)
    {
        try
        {
            using var client = createClient(fail);
            var text = new StringBuilder();
            await foreach (var update in client.GetStreamingResponseAsync(Fixture.Request(), cancellationToken: token))
            {
                token.ThrowIfCancellationRequested();
                text.Append(update.Text);
            }
            var draftText = text.ToString();
            return string.IsNullOrWhiteSpace(draftText) ? throw new DraftUnavailableException() : draftText;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or NotSupportedException)
        {
            throw new DraftUnavailableException();
        }
    }
}
