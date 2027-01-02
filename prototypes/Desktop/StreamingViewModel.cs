using System.Globalization;
using System.Resources;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.AI;

namespace Desktop;

internal enum StreamState
{
    Ready, Starting, Receiving, Stopping, Completed, Empty, Cancelled, TimedOut,
    Unavailable, Busy, Failed
}

public sealed class StreamingViewModel : ObservableObject, IDisposable
{
    private static readonly ResourceManager Resources = new("Desktop.Messages", typeof(StreamingViewModel).Assembly);
    internal static string Text(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, Resources.GetString("Streaming" + key)!, args);

    private readonly StreamingChatClient client;
    private CancellationTokenSource? active;
    private bool disposed;
    private string prompt = Text("Sample");
    private int scenarioIndex;
    private string response = "";

    internal StreamingViewModel(StreamingChatClient client)
    {
        this.client = client;
        SendCommand = new AsyncRelayCommand(SendAsync, CanSend);
        StopCommand = new RelayCommand(Stop, CanStop);
    }

    public AsyncRelayCommand SendCommand { get; }
    public RelayCommand StopCommand { get; }
    public string Title => Text("Title");
    public string Notice => Text("Notice");
    public string PromptLabel => Text("Prompt");
    public string ScenarioLabel => Text("Scenario");
    public string SendLabel => Text("Send");
    public string StopLabel => Text("Stop");
    public string ResponseLabel => Text("Response");
    public string[] Scenarios { get; } = Enum.GetNames<StreamingScenario>().Select(name => Text("Scenario" + name)).ToArray();
    public int ScenarioIndex
    {
        get => scenarioIndex;
        set { if (SetProperty(ref scenarioIndex, value)) SendCommand.NotifyCanExecuteChanged(); }
    }
    public string Prompt
    {
        get => prompt;
        set { if (SetProperty(ref prompt, value)) SendCommand.NotifyCanExecuteChanged(); }
    }
    public string Response
    {
        get => response;
        private set => SetProperty(ref response, value);
    }
    internal StreamState State { get; private set; } = StreamState.Ready;
    internal bool BackendBusy { get; private set; }
    public string Availability { get; private set; } = "";
    public string Status => State switch
    {
        StreamState.Unavailable => Text("Unavailable", ScriptedStreamingBackend.ModelName),
        StreamState.Cancelled or StreamState.TimedOut or StreamState.Failed when Response.Length != 0 =>
            Text(State + "Partial"),
        _ => Text(State.ToString())
    };

    private bool CanSend() => !disposed && active is null && !BackendBusy &&
        !string.IsNullOrWhiteSpace(Prompt) && ScenarioIndex >= 0 && ScenarioIndex < Scenarios.Length &&
        !(State == StreamState.Unavailable && ScenarioIndex == (int)StreamingScenario.Unavailable);
    private bool CanStop() => !disposed && active is { IsCancellationRequested: false } &&
        State is StreamState.Starting or StreamState.Receiving;

    private void Show(StreamState state)
    {
        State = state;
        OnPropertyChanged(nameof(Status));
        StopCommand.NotifyCanExecuteChanged();
        SendCommand.NotifyCanExecuteChanged();
    }

    private void Stop()
    {
        if (!CanStop()) return;
        var source = active!;
        Show(StreamState.Stopping);
        source.Cancel();
    }

    // Commands run on the desktop UI context. Keep continuations there, including
    // cleanup notifications; the client runs the producer off the UI thread.
    private async Task SendAsync()
    {
        if (!CanSend()) return;
        using var source = new CancellationTokenSource();
        active = source;
        var request = new ChatMessage(ChatRole.User, Prompt);
        var options = new ChatOptions
        {
            AdditionalProperties = new() { [ScriptedStreamingBackend.ScenarioKey] = (StreamingScenario)ScenarioIndex }
        };
        Response = "";
        Availability = "";
        OnPropertyChanged(nameof(Availability));
        Show(StreamState.Starting);
        StreamState result;
        try
        {
            await foreach (var update in client.GetStreamingResponseAsync([request], options, source.Token))
            {
                if (disposed) return;
                source.Token.ThrowIfCancellationRequested();
                if (update.Contents.Any(content => content is not TextContent))
                    throw new InferenceFailedException();
                if (string.IsNullOrEmpty(update.Text)) continue;
                Response += update.Text;
                if (State == StreamState.Starting) Show(StreamState.Receiving);
            }
            result = Response.Length == 0 ? StreamState.Empty : StreamState.Completed;
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { result = StreamState.Cancelled; }
        catch (TimeoutException) { result = StreamState.TimedOut; }
        catch (InferenceBusyException) { result = StreamState.Busy; }
        catch (ModelUnavailableException error) when (error.ModelName == ScriptedStreamingBackend.ModelName)
        {
            result = StreamState.Unavailable;
        }
        catch (Exception) { result = StreamState.Failed; }
        finally { active = null; }

        if (disposed) return;
        var idle = client.WhenIdleAsync();
        BackendBusy = !idle.IsCompleted;
        Show(result);
        _ = ObserveCleanupAsync(idle, result);
    }

    private async Task ObserveCleanupAsync(Task idle, StreamState terminal)
    {
        if (BackendBusy)
        {
            Availability = Text("Cleaning");
            OnPropertyChanged(nameof(Availability));
        }
        // The captured task identifies this producer, even if it finished before
        // we sampled it. TakeFailure is a separate, client-wide one-shot flag.
        string? notice = null;
        try { await idle; }
        catch (InferenceFailedException)
        {
            if (terminal != StreamState.Failed)
                notice = Text("LateFailure");
            // This window owns the client. Acknowledge the same sanitized failure
            // before allowing the next turn, not as a second terminal result.
            client.TakeFailure();
        }
        catch (ModelUnavailableException error)
        {
            if (terminal is not (StreamState.Unavailable or StreamState.Failed))
                notice = error.ModelName == ScriptedStreamingBackend.ModelName
                    ? Text("LateUnavailable", ScriptedStreamingBackend.ModelName)
                    : Text("LateUnavailableUnknown");
        }
        catch (Exception)
        {
            if (disposed) return;
            BackendBusy = true;
            Availability = Text("CleanupFailed");
            OnPropertyChanged(nameof(Availability));
            SendCommand.NotifyCanExecuteChanged();
            return;
        }
        if (disposed || (!BackendBusy && notice is null)) return;
        BackendBusy = false;
        Availability = notice ?? Text("Available");
        OnPropertyChanged(nameof(Availability));
        SendCommand.NotifyCanExecuteChanged();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        active?.Cancel();
        client.Dispose();
    }
}
