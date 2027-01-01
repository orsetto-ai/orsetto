using Avalonia.Controls;

namespace Desktop;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Opened += (_, _) => Picker.Focus();
        Picker.Click += async (_, _) =>
        {
            if (DataContext is DraftViewModel model)
            {
                await model.SelectCommand.ExecuteAsync(null);
                if (IsVisible) Picker.Focus();
            }
        };
    }
}
