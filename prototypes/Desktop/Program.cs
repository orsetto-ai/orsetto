using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Themes.Fluent;

namespace Desktop;

public sealed class App : Application
{
    private static string? reportScenarioDirectory;

    [STAThread]
    public static void Main(string[] args)
    {
        if (HasReportScenarioOption(args))
        {
            if (!TryReportScenarioDirectory(args, out var directory))
            {
                Console.Error.WriteLine("The report scenario requires an existing absolute journal directory.");
                Environment.ExitCode = 2;
                return;
            }
            reportScenarioDirectory = directory;
        }
        AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }

    internal static bool HasReportScenarioOption(string[] args) =>
        args.Any(arg => arg.StartsWith("--report-scenario", StringComparison.OrdinalIgnoreCase));

    private static string DefaultJournalDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify), "Orsetto-Draft-Prototype");

    internal static bool TryReportScenarioDirectory(string[] args, out string directory)
    {
        directory = "";
        if (args is not ["--report-scenario", var path] || string.IsNullOrWhiteSpace(path))
            return false;
        try
        {
            if (!Path.IsPathFullyQualified(path)) return false;
            var fullPath = Path.GetFullPath(path);
            var defaultPath = Path.GetFullPath(DefaultJournalDirectory);
            if (string.Equals(Path.TrimEndingDirectorySeparator(fullPath),
                Path.TrimEndingDirectorySeparator(defaultPath),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                return false;
            if (!Directory.Exists(fullPath) ||
                File.GetAttributes(fullPath).HasFlag(FileAttributes.ReparsePoint))
                return false;
            directory = fullPath;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException
            or NotSupportedException)
        {
            return false;
        }
    }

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
            }, new DraftJournal(reportScenarioDirectory ?? DefaultJournalDirectory));
            window.DataContext = model;
            desktop.MainWindow = window;
            window.Closed += (_, _) => model.Dispose();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
