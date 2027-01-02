namespace Orsetto.Desktop.Hosting;

/// <summary>Registered singleton work that must cancel and persist before host disposal.</summary>
/// <remarks>
/// Callbacks may run after partial startup. Forwarded DI registrations can dispose an instance
/// more than once, so its disposal must be idempotent. A checkpoint never implies approval.
/// </remarks>
internal interface IRecoverableWork
{
    Task CancelWorkAsync(CancellationToken cancellationToken);
    Task<bool> SaveRecoveryPointAsync(CancellationToken cancellationToken);
}
