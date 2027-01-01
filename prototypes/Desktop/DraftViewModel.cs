using System.Resources;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.AI;

namespace Desktop;

public enum DraftState { Empty, Checking, Invalid, Ready, Waiting, Stopped, Failed, Complete }

public sealed class DraftViewModel : ObservableObject
{
    private static readonly ResourceManager Resources = new("Desktop.Messages", typeof(DraftViewModel).Assembly);
    private readonly Func<bool, IChatClient> createClient;
    private CancellationTokenSource? pending;
    private DraftState state;
    private bool simulateFailure;
    private string draft = "";

    public DraftViewModel(Func<bool, IChatClient> createClient, Func<string, Task<string?>> pickFolder)
    {
        this.createClient = createClient;
        SelectCommand = new AsyncRelayCommand(() => SelectAsync(pickFolder), () => CanConfigure);
        ActionCommand = new AsyncRelayCommand(ToggleAsync, () => State is DraftState.Ready or DraftState.Waiting
            or DraftState.Stopped or DraftState.Failed or DraftState.Complete,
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
    public string Status => this[State.ToString()];
    public bool CanConfigure => State is not (DraftState.Waiting or DraftState.Checking);
    public string ActionLabel => this[State switch
    {
        DraftState.Waiting => "Stop",
        DraftState.Stopped or DraftState.Failed or DraftState.Complete => "Restart",
        _ => "Start"
    }];

    public DraftState State
    {
        get => state;
        private set
        {
            if (!SetProperty(ref state, value)) return;
            OnPropertyChanged(nameof(Status));
            OnPropertyChanged(nameof(CanConfigure));
            OnPropertyChanged(nameof(ActionLabel));
            ActionCommand.NotifyCanExecuteChanged();
            SelectCommand.NotifyCanExecuteChanged();
        }
    }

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
        if (result is DraftState.Invalid or DraftState.Ready) Draft = "";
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
        if (!ActionCommand.CanExecute(null) || pending is not null) return;
        using var source = new CancellationTokenSource();
        pending = source;
        var fail = SimulateFailure;
        Draft = "";
        State = DraftState.Waiting;
        DraftState result;
        try
        {
            // Capture the desktop context here, not inside the provider or stream.
            var text = await Task.Run(() => GenerateAsync(fail, source.Token), source.Token);
            source.Token.ThrowIfCancellationRequested();
            Draft = text;
            result = DraftState.Complete;
        }
        catch (OperationCanceledException)
        {
            result = source.IsCancellationRequested ? DraftState.Stopped : DraftState.Failed;
        }
        catch (DraftUnavailableException)
        {
            result = DraftState.Failed;
        }
        catch (IOException)
        {
            result = DraftState.Failed;
        }
        catch (UnauthorizedAccessException)
        {
            result = DraftState.Failed;
        }
        catch (NotSupportedException)
        {
            result = DraftState.Failed;
        }
        finally
        {
            pending = null;
        }
        State = result;
    }

    private async Task<string> GenerateAsync(bool fail, CancellationToken token)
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
}
