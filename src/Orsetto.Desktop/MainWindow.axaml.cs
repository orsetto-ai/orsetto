using System;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Orsetto.Desktop;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Opened += OnWindowOpened;
        Closing += OnWindowClosing;
        Closed += OnWindowClosed;
    }

    private MainWindowViewModel ViewModel => (MainWindowViewModel)DataContext!;

    private async void OnWindowOpened(object? sender, EventArgs args)
    {
        ViewModel.PropertyChanged += OnStatusChanged;
        ViewModel.CloseRequested += OnCloseRequested;
        HostStatus.Focus();
        await ViewModel.StartAsync();
    }

    private void OnStatusChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ViewModel.Status) && ViewModel.FocusStatus)
        {
            Preview.Offset = default;
            HostStatus.Focus();
        }
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs args)
    {
        if (!ViewModel.CanClose)
        {
            args.Cancel = true;
            ViewModel.QuitCommand.Execute(null);
        }
    }

    private void OnCloseRequested(object? sender, EventArgs args)
    {
        // Let a native Closing callback unwind even when StopAsync completed synchronously.
        Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible)
                Close();
        });
    }

    private void OnWindowClosed(object? sender, EventArgs args)
    {
        ViewModel.PropertyChanged -= OnStatusChanged;
        ViewModel.CloseRequested -= OnCloseRequested;
    }
}
