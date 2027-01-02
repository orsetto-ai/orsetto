using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Themes.Fluent;

namespace Desktop;

public sealed class App : Application
{
    [STAThread]
    public static void Main(string[] args) =>
        AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);

    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { Args: ["--streaming-demo"] } streaming)
        {
            var client = new StreamingChatClient(new ScriptedStreamingBackend(), TimeSpan.FromSeconds(6));
            var model = new StreamingViewModel(client);
            streaming.MainWindow = new StreamingWindow { DataContext = model };
            streaming.MainWindow.Closed += (_, _) => model.Dispose();
        }
        else if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { Args: ["--conversation-recovery"] } demo)
        {
            var model = new RecoveryViewModel();
            demo.MainWindow = new RecoveryWindow { DataContext = model };
            demo.MainWindow.Closed += (_, _) => model.Dispose();
        }
        else if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            var model = new DraftViewModel(fail => new FixtureClient(fail), async title =>
            {
                var folders = await window.StorageProvider.OpenFolderPickerAsync(
                    new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
                using var folder = folders.FirstOrDefault();
                return folder is null ? null : folder.TryGetLocalPath() ?? throw new NotSupportedException();
            }, new DraftJournal(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                    Environment.SpecialFolderOption.DoNotVerify), "Orsetto-Draft-Prototype")));
            window.DataContext = model;
            desktop.MainWindow = window;
            window.Closed += (_, _) => model.Dispose();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
