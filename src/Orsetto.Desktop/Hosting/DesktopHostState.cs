namespace Orsetto.Desktop.Hosting;

public enum DesktopHostState
{
    Created,
    Starting,
    Running,
    Stopping,
    Stopped,
    StartupFailed,
    ShutdownFailed
}
