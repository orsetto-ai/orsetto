namespace Orsetto.Desktop.Hosting;

public enum DesktopHostFailure
{
    None,
    StartupFailed,
    StartupTimedOut,
    StartupCanceled,
    ServiceFaulted,
    CancellationUnconfirmed,
    CheckpointUnconfirmed,
    ServiceStopFailed,
    DisposalFailed,
    ShutdownTimedOut
}
