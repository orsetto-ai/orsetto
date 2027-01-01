using Avalonia.Controls;

namespace Desktop;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Opened += async (_, _) =>
        {
            if (DataContext is not DraftViewModel model) return;
            model.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName == nameof(model.Status) && (DraftViewModel.IsReadError(model.State) || model.State is DraftState.Pending
                    or DraftState.Interrupted or DraftState.JournalDenied or DraftState.JournalFailed
                    or DraftState.InvalidTransition or DraftState.Declined or DraftState.SimulationEnded
                    or DraftState.ReviewWrite or DraftState.Verified or DraftState.ClosedUnresolved))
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
