using Avalonia.Controls;
using Avalonia.Threading;

namespace Desktop;

public partial class RecoveryWindow : Window
{
    public RecoveryWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            if (DataContext is not RecoveryViewModel model) return;
            Prepare.Focus();
            model.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName != nameof(model.Announcement)) return;
                var state = model.State;
                Dispatcher.UIThread.Post(() =>
                {
                    // Let the single live region speak the result; focusing it would read it twice.
                    if (!IsVisible || state != model.State) return;
                    if (model.CancelCommand.CanExecute(null)) CancelAttempt.Focus();
                    else if (model.State == DemoState.Ready) TimeoutAttempt.Focus();
                    else if (model.NextCommand.CanExecute(null)) NextTurn.Focus();
                    else if (model.PrepareCommand.CanExecute(null)) Prepare.Focus();
                });
            };
        };
    }
}
