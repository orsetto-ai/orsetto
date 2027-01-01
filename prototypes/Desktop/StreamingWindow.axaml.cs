using Avalonia.Controls;
using Avalonia.Threading;

namespace Desktop;

public partial class StreamingWindow : Window
{
    public StreamingWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            PromptBox.Focus();
            if (DataContext is not StreamingViewModel model) return;
            model.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName != nameof(model.Status)) return;
                // Only replace focus lost to a disabled action. Never move a reader
                // out of the response or focus the live region a second time.
                if (!SendButton.IsFocused && !StopButton.IsFocused) return;
                Dispatcher.UIThread.Post(() =>
                {
                    if (!IsActive || !IsVisible) return;
                    var focused = FocusManager?.GetFocusedElement();
                    if (focused != null && focused != SendButton && focused != StopButton) return;
                    if (StopButton.IsEnabled) StopButton.Focus();
                    else PromptBox.Focus();
                });
            };
        };
    }
}
