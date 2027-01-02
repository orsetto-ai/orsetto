using Avalonia.Controls;
using Avalonia.Input;

namespace Desktop;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || DataContext is not DraftViewModel model) return;
            var cancel = model.CancelAcknowledgmentCommand.CanExecute(null)
                ? model.CancelAcknowledgmentCommand : model.CancelExistingReportCommand;
            if (!cancel.CanExecute(null)) return;
            e.Handled = true;
            cancel.Execute(null);
        };
        Opened += async (_, _) =>
        {
            if (DataContext is not DraftViewModel model) return;
            model.PropertyChanged += (_, change) =>
            {
                if (IsVisible && change.PropertyName == nameof(model.Status) && (DraftViewModel.IsReadError(model.State) || model.State is DraftState.Pending
                    or DraftState.PreparingExisting or DraftState.ReviewingExisting or DraftState.AcceptingExisting
                    or DraftState.Interrupted or DraftState.JournalDenied or DraftState.JournalFailed
                    or DraftState.InvalidTransition or DraftState.Declined or DraftState.SimulationEnded
                    or DraftState.ReviewWrite or DraftState.Verified or DraftState.Acknowledging or DraftState.ClosedUnresolved))
                    StatusText.Focus();
            };
            await model.RecoverAsync();
            if (!IsVisible) return;
            if (model.State == DraftState.Empty) Picker.Focus();
            else StatusText.Focus();
        };
        Picker.Click += async (_, _) =>
        {
            if (DataContext is DraftViewModel model)
            {
                await model.SelectCommand.ExecuteAsync(null);
                if (IsVisible && !DraftViewModel.IsReadError(model.State)) Picker.Focus();
            }
        };
    }
}
