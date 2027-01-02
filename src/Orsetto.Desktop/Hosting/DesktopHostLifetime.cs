using System.Data.Common;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Orsetto.Desktop.Hosting;

/// <summary>One host construction, shared operations and bounded waits for service cleanup.</summary>
public sealed class DesktopHostLifetime
{
    private static readonly Lazy<DesktopHostLifetime> Default = new(CreateProcessLifetime);
    private readonly Lock gate = new();
    private readonly CancellationTokenSource startupCancellation = new();
    private readonly Func<IHost> hostFactory;
    private readonly TimeSpan startupTimeout;
    private readonly TimeSpan shutdownTimeout;
    private readonly ILogger logger;
    private readonly IDisposable? ownedLogger;
    private IHost? host;
    private IRecoverableWork[] recoverableWork = [];
    private BackgroundService[] backgroundServices = [];
    private Task? startTask;
    private Task? stopTask;
    private Task? startupCancelTask;
    private Task<CleanupResult>? cleanupTask;
    private volatile bool checkpointConfirmed;
    private DesktopHostFailure serviceFault;
    private volatile DesktopHostState state;
    private volatile DesktopHostFailure failure;

    internal DesktopHostLifetime(Func<IHost> hostFactory, TimeSpan startupTimeout,
        TimeSpan shutdownTimeout, ILogger logger, IDisposable? ownedLogger = null)
    {
        this.hostFactory = hostFactory;
        this.startupTimeout = startupTimeout;
        this.shutdownTimeout = shutdownTimeout;
        this.logger = logger;
        this.ownedLogger = ownedLogger;
    }

    public event EventHandler? StateChanged;
    public DesktopHostState State => state;
    public DesktopHostFailure Failure => failure;
    internal Task? CleanupCompletion => cleanupTask is { } cleanup ? ObserveCleanupAsync(cleanup) : null;
    public static DesktopHostLifetime CreateDefault() => Default.Value;

    private static DesktopHostLifetime CreateProcessLifetime()
    {
        var logging = LoggerFactory.Create(builder => builder.AddDebug());
        return new(DesktopHostComposition.Build, TimeSpan.FromSeconds(30),
            TimeSpan.FromSeconds(10), logging.CreateLogger<DesktopHostLifetime>(), logging);
    }

    public Task StartAsync()
    {
        Task task;
        lock (gate)
        {
            if (startTask is not null) return startTask;
            if (stopTask is not null)
                return Task.FromException(new InvalidOperationException("The desktop host is already stopped."));
            state = DesktopHostState.Starting;
            startTask = task = Task.Run(StartCoreAsync);
        }
        RaiseStateChanged();
        return task;
    }

    public Task StopAsync()
    {
        Task task;
        lock (gate)
        {
            if (stopTask is not null) return stopTask;
            if (startTask is null)
            {
                state = DesktopHostState.Stopped;
                stopTask = task = Task.Run(() => ownedLogger?.Dispose());
            }
            else
            {
                state = DesktopHostState.Stopping;
                stopTask = task = Task.Run(StopCoreAsync);
            }
        }
        RaiseStateChanged();
        return task;
    }

    private static bool IsExpected(Exception error) => error switch
    {
        AggregateException aggregate => aggregate.InnerExceptions.All(IsExpected),
        IOException or UnauthorizedAccessException or TimeoutException or OperationCanceledException
            or InvalidOperationException or DbException or OptionsValidationException => true,
        _ => false
    };

    private static async Task<Exception?> ObserveAsync(Task task)
    {
        await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        return task.IsCompletedSuccessfully ? null
            : task.IsFaulted ? task.Exception : new TaskCanceledException(task);
    }

    private static async Task ObserveCleanupAsync(Task<CleanupResult> task)
    {
        var result = await task.ConfigureAwait(false);
        result.Unexpected?.Throw();
    }

    private Task RequestStartupCancellation()
    {
        lock (gate)
            return startupCancelTask ??= startupCancellation.CancelAsync();
    }

    private async Task StartCoreAsync()
    {
        var launch = Task.Run(LaunchAsync);
        var category = DesktopHostFailure.StartupFailed;
        var running = false;
        try
        {
            await launch.WaitAsync(startupTimeout, startupCancellation.Token).ConfigureAwait(false);
            running = TryEnterRunning();
            if (!running) category = DesktopHostFailure.StartupCanceled;
        }
        catch (OperationCanceledException) when (startupCancellation.IsCancellationRequested)
        {
            category = DesktopHostFailure.StartupCanceled;
        }
        catch (TimeoutException) when (!launch.IsCompleted)
        {
            category = DesktopHostFailure.StartupTimedOut;
        }
        catch (Exception error) when (IsExpected(error))
        {
            category = DesktopHostFailure.StartupFailed;
        }
        finally
        {
            if (!running) await EndFailedStartAsync(launch, category).ConfigureAwait(false);
        }
        if (!running) throw new DesktopHostException(category);
        RaiseStateChanged();
        host!.Services.GetRequiredService<IHostApplicationLifetime>()
            .ApplicationStopping.Register(OnServiceRequestedStop);
    }

    private async Task EndFailedStartAsync(Task launch, DesktopHostFailure category)
    {
        var lateLaunch = launch.IsCompleted ? null : launch;
        _ = RequestStartupCancellation();
        cleanupTask = Task.Run(() => CleanUpAsync(lateLaunch));
        if (category == DesktopHostFailure.StartupCanceled) return;
        logger.LogError("Desktop host startup failed: {Failure}", category);
        await WaitForCleanupAsync(shutdownTimeout).ConfigureAwait(false);
        bool publish;
        lock (gate)
        {
            publish = stopTask is null;
            if (publish)
            {
                failure = category;
                state = DesktopHostState.StartupFailed;
            }
        }
        if (publish) RaiseStateChanged();
    }

    private async Task LaunchAsync()
    {
        var created = hostFactory();
        host = created;
        startupCancellation.Token.ThrowIfCancellationRequested();
        recoverableWork = [.. created.Services.GetServices<IRecoverableWork>()];
        backgroundServices = [.. created.Services.GetServices<IHostedService>().OfType<BackgroundService>()];
        await created.StartAsync(startupCancellation.Token).ConfigureAwait(false);
    }

    private bool TryEnterRunning()
    {
        lock (gate)
        {
            if (stopTask is not null) return false;
            state = DesktopHostState.Running;
            return true;
        }
    }

    private void OnServiceRequestedStop()
    {
        lock (gate)
        {
            if (stopTask is not null) return;
            serviceFault = DesktopHostFailure.ServiceFaulted;
        }
        _ = ObserveAsync(StopAsync());
    }

    private async Task StopCoreAsync()
    {
        var startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        var starting = startTask!;
        if (!starting.IsCompleted) _ = RequestStartupCancellation();
        CleanupResult cleanup;
        try
        {
            await ObserveAsync(starting).WaitAsync(shutdownTimeout).ConfigureAwait(false);
            cleanupTask ??= Task.Run(() => CleanUpAsync(null));
            var remaining = shutdownTimeout - System.Diagnostics.Stopwatch.GetElapsedTime(startedAt);
            cleanup = remaining > TimeSpan.Zero
                ? await WaitForCleanupAsync(remaining).ConfigureAwait(false)
                : TimedOutCleanup();
        }
        catch (TimeoutException)
        {
            cleanup = TimedOutCleanup();
        }
        var result = serviceFault != DesktopHostFailure.None ? serviceFault : cleanup.Failure;
        lock (gate)
        {
            if (result != DesktopHostFailure.None) failure = result;
            state = result == DesktopHostFailure.None ? DesktopHostState.Stopped : DesktopHostState.ShutdownFailed;
        }
        if (result != DesktopHostFailure.None)
            logger.LogError("Desktop host shutdown failed: {Failure}", result);
        RaiseStateChanged();
        cleanup.Unexpected?.Throw();
        if (result != DesktopHostFailure.None) throw new DesktopHostException(result);
    }

    private CleanupResult TimedOutCleanup() => new(
        host is null || checkpointConfirmed ? DesktopHostFailure.ShutdownTimedOut
            : DesktopHostFailure.CheckpointUnconfirmed, null);

    private async Task<CleanupResult> WaitForCleanupAsync(TimeSpan timeout)
    {
        var cleanup = cleanupTask!;
        try
        {
            return await cleanup.WaitAsync(timeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _ = cleanup.ContinueWith(
                completed => logger.LogWarning("Late desktop host cleanup ended: {Failure}", completed.Result.Failure),
                CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
            return TimedOutCleanup();
        }
    }

    private async Task<CleanupResult> CleanUpAsync(Task? lateLaunch)
    {
        var result = DesktopHostFailure.None;
        ExceptionDispatchInfo? unexpected = null;
        if (lateLaunch is not null && await ObserveAsync(lateLaunch).ConfigureAwait(false) is { } lateError
            && !IsExpected(lateError))
            Record(lateError, DesktopHostFailure.StartupFailed);
        if (host is not { } current)
        {
            ownedLogger?.Dispose();
            startupCancellation.Dispose();
            return new(result, unexpected);
        }
        using var deadline = new CancellationTokenSource(shutdownTimeout);
        var cancelTasks = recoverableWork.Select(work => Task.Run(() => work.CancelWorkAsync(deadline.Token))).ToList();
        if (startupCancelTask is { } cancelStartup) cancelTasks.Add(cancelStartup);
        var cancellation = Task.WhenAll(cancelTasks);
        // Leave part of the budget for a recovery checkpoint even if cancellation is stuck.
        Record(await ObserveAsync(cancellation.WaitAsync(shutdownTimeout / 2)).ConfigureAwait(false),
            DesktopHostFailure.CancellationUnconfirmed);
        var saves = Task.WhenAll(recoverableWork.Select(work => Task.Run(() => work.SaveRecoveryPointAsync(deadline.Token))));
        var saveError = await ObserveAsync(saves).ConfigureAwait(false);
        checkpointConfirmed = saveError is null && Array.TrueForAll(await saves.ConfigureAwait(false), saved => saved);
        Record(saveError, DesktopHostFailure.CheckpointUnconfirmed);
        if (!checkpointConfirmed) Fail(DesktopHostFailure.CheckpointUnconfirmed);
        Record(await ObserveAsync(Task.Run(() => current.StopAsync(deadline.Token))).ConfigureAwait(false),
            DesktopHostFailure.ServiceStopFailed);
        Record(await ObserveAsync(cancellation).ConfigureAwait(false), DesktopHostFailure.CancellationUnconfirmed);
        // Generic Host can finish StopAsync without propagating a background fault, or while a
        // noncooperative ExecuteTask is still running. Confirm it ended before disposing resources.
        var execution = Task.WhenAll(backgroundServices.Select(service => service.ExecuteTask).OfType<Task>());
        var executionError = await ObserveAsync(execution).ConfigureAwait(false);
        if (backgroundServices.Any(service => service.ExecuteTask?.IsFaulted == true))
            Record(executionError, DesktopHostFailure.ServiceFaulted);
        var disposal = Task.Run(async () =>
        {
            if (current is IAsyncDisposable disposable) await disposable.DisposeAsync().ConfigureAwait(false);
            else current.Dispose();
            startupCancellation.Dispose();
            ownedLogger?.Dispose();
        });
        Record(await ObserveAsync(disposal).ConfigureAwait(false), DesktopHostFailure.DisposalFailed);
        return new(result, unexpected);

        void Fail(DesktopHostFailure category)
        {
            if (result == DesktopHostFailure.None) result = category;
        }
        void Record(Exception? error, DesktopHostFailure category)
        {
            if (error is null) return;
            Fail(category);
            if (!IsExpected(error)) unexpected ??= ExceptionDispatchInfo.Capture(error);
        }
    }

    private void RaiseStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);
    private readonly record struct CleanupResult(DesktopHostFailure Failure, ExceptionDispatchInfo? Unexpected);
}
