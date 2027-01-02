using System;
using System.ComponentModel;
using System.Globalization;
using System.Resources;
using System.Windows.Input;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Orsetto.Desktop.Hosting;

namespace Orsetto.Desktop;

public sealed class MainWindowViewModel : INotifyPropertyChanged
{
    private static readonly ResourceManager Messages = new(
        "Orsetto.Desktop.Resources.Preview", typeof(MainWindowViewModel).Assembly);

    private readonly DesktopHostLifetime host;
    private readonly AsyncRelayCommand quit;
    private readonly RelayCommand closeAnyway;
    private DesktopHostState state = DesktopHostState.Created;
    private bool startRequested;
    private bool stopRequested;
    private bool unconfirmedCloseAccepted;

    internal MainWindowViewModel(DesktopHostLifetime host)
    {
        this.host = host;
        quit = new AsyncRelayCommand(QuitAsync, CanQuit);
        closeAnyway = new RelayCommand(AcceptUnconfirmedClose, CanAcceptUnconfirmedClose);
        host.StateChanged += OnHostStateChanged;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? CloseRequested;

    public string WindowTitle { get; } = Message(nameof(WindowTitle));
    public string Heading { get; } = Message(nameof(Heading));
    public string LocalCapabilities { get; } = Message(nameof(LocalCapabilities));
    public string CloudFallback { get; } = Message(nameof(CloudFallback));
    public string Quit { get; } = Message(nameof(Quit));
    public string CloseAnyway { get; } = Message(nameof(CloseAnyway));
    public ICommand QuitCommand => quit;
    public ICommand CloseAnywayCommand => closeAnyway;
    public bool ShutdownFailed => state == DesktopHostState.ShutdownFailed;
    public bool CanClose => state == DesktopHostState.Stopped || unconfirmedCloseAccepted;
    public bool FocusStatus => state is DesktopHostState.StartupFailed
        or DesktopHostState.Stopping or DesktopHostState.ShutdownFailed;
    public string Status => Message(state switch
    {
        DesktopHostState.Created or DesktopHostState.Starting => "Starting",
        DesktopHostState.Running => "Running",
        DesktopHostState.Stopping => "Stopping",
        DesktopHostState.Stopped => "Stopped",
        DesktopHostState.StartupFailed when host.Failure == DesktopHostFailure.StartupTimedOut => "StartupTimedOut",
        DesktopHostState.StartupFailed => "StartupFailed",
        DesktopHostState.ShutdownFailed when host.Failure == DesktopHostFailure.ServiceFaulted => "ServiceFaulted",
        _ => "ShutdownFailed"
    });

    public async Task StartAsync()
    {
        if (startRequested || stopRequested)
            return;

        startRequested = true;
        try
        {
            await host.StartAsync();
        }
        catch (DesktopHostException)
        {
            // Quit owns the outcome when it interrupts startup.
            if (!stopRequested && state != DesktopHostState.ShutdownFailed)
                SetState(host.State == DesktopHostState.ShutdownFailed
                    ? DesktopHostState.ShutdownFailed : DesktopHostState.StartupFailed);
            return;
        }

        RefreshState();
    }

    private void OnHostStateChanged(object? sender, EventArgs args) =>
        Dispatcher.UIThread.Post(RefreshState);

    private void RefreshState()
    {
        // Read the latest state on the UI thread. A notification alone cannot confirm cleanup.
        if (stopRequested || state == DesktopHostState.ShutdownFailed)
            return;

        var current = host.State;
        if (state == DesktopHostState.StartupFailed && current != DesktopHostState.ShutdownFailed)
            return;

        SetState(current == DesktopHostState.Stopped ? DesktopHostState.StartupFailed : current);
    }

    private bool CanQuit() => !stopRequested &&
        state is DesktopHostState.Created or DesktopHostState.Starting
            or DesktopHostState.Running or DesktopHostState.StartupFailed;

    private async Task QuitAsync()
    {
        // Native close requests can invoke Execute directly, even when the button is disabled.
        if (!CanQuit())
            return;

        stopRequested = true;
        SetState(DesktopHostState.Stopping);
        bool stopped;
        try
        {
            await host.StopAsync();
            stopped = host.State == DesktopHostState.Stopped;
        }
        catch (DesktopHostException)
        {
            stopped = false;
        }

        SetState(stopped ? DesktopHostState.Stopped : DesktopHostState.ShutdownFailed);
        if (stopped)
            CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private bool CanAcceptUnconfirmedClose() => ShutdownFailed && !unconfirmedCloseAccepted;

    private void AcceptUnconfirmedClose()
    {
        if (!CanAcceptUnconfirmedClose())
            return;

        unconfirmedCloseAccepted = true;
        closeAnyway.NotifyCanExecuteChanged();
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void SetState(DesktopHostState next)
    {
        if (state == next)
            return;

        state = next;
        if (next is DesktopHostState.Stopped or DesktopHostState.ShutdownFailed)
            host.StateChanged -= OnHostStateChanged;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShutdownFailed)));
        quit.NotifyCanExecuteChanged();
        closeAnyway.NotifyCanExecuteChanged();
    }

    private static string Message(string key) =>
        Messages.GetString(key, CultureInfo.CurrentUICulture)
        ?? throw new InvalidOperationException($"Missing preview resource: {key}");
}
