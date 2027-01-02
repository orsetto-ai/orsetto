using System;
using Avalonia.Controls;

namespace Orsetto.Desktop;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Opened += OnWindowOpened;
    }

    private void OnWindowOpened(object? sender, EventArgs args) => Preview.Focus();
}
