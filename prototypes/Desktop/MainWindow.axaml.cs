using System.Resources;
using Avalonia.Controls;
using Avalonia.Input;

namespace Desktop;

public partial class MainWindow : Window
{
    public static string SummaryHeading { get; } =
        new ResourceManager("Desktop.Messages", typeof(MainWindow).Assembly).GetString(nameof(SummaryHeading))
        ?? throw new MissingManifestResourceException(nameof(SummaryHeading));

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
                if (!IsVisible || change.PropertyName != nameof(model.Status)) return;
                // Keep Stop focused during generation. Return to the result, never to an approval.
                if (model.State is not (DraftState.Empty or DraftState.Ready or DraftState.Recovering
                    or DraftState.Checking or DraftState.Waiting or DraftState.Deciding))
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
                if (IsVisible && model.State is DraftState.Empty or DraftState.Ready) Picker.Focus();
            }
        };
    }
}
