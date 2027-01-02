using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Orsetto.Desktop.Hosting;

namespace Orsetto.Desktop;

public partial class App : Avalonia.Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var viewModel = new MainWindowViewModel(DesktopHostLifetime.CreateDefault());
            desktop.MainWindow = new MainWindow { DataContext = viewModel };
            desktop.ShutdownRequested += (_, args) =>
            {
                if (!viewModel.CanClose)
                {
                    args.Cancel = true;
                    viewModel.QuitCommand.Execute(null);
                }
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
