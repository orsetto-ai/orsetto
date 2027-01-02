using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Orsetto.Desktop.Hosting;
using Xunit;

namespace Orsetto.Desktop.Tests;

public sealed class DesktopHostLifetimeTests : IDisposable
{
    private const string Payload = @"provider payload C:\private\invented.txt";
    private static readonly TimeSpan Generous = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(500);
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("orsetto-host-");
    private readonly RecordingLogger logger = new();
    private int hostsBuilt;

    public void Dispose() => directory.Delete(recursive: true);

    [Fact]
    public async Task DuplicateStartsAndQuits_ShareOperationsAndOneService()
    {
        var gate = Signal();
        var service = new FakeService { OnStart = _ => gate.Task };
        var lifetime = Create(service);
        var first = lifetime.StartAsync();
        var second = lifetime.StartAsync();
        Assert.Equal(DesktopHostState.Starting, lifetime.State);
        gate.SetResult();
        await first;
        Assert.Same(first, second);
        Assert.Same(first, lifetime.StartAsync());
        Assert.Equal((1, 1), (hostsBuilt, service.Starts));
        var stop = lifetime.StopAsync();
        Assert.Same(stop, lifetime.StopAsync());
        await stop;
        Assert.Equal(DesktopHostState.Stopped, lifetime.State);
        Assert.True(service.IsDisposed);
    }

    [Fact]
    public async Task QuitActiveJob_ReopensInterruptedSqliteCheckpoint()
    {
        var database = Path.Combine(directory.FullName, "checkpoint.db");
        SyntheticJobService? job = null;
        var lifetime = Create(services =>
        {
            services.AddSingleton(_ => job = new SyntheticJobService(database));
            services.AddHostedService(provider => provider.GetRequiredService<SyntheticJobService>());
            services.AddSingleton<IRecoverableWork>(provider => provider.GetRequiredService<SyntheticJobService>());
        });
        await lifetime.StartAsync();
        await job!.JobStarted.Task.WaitAsync(Generous);
        var first = lifetime.StopAsync();
        Assert.Same(first, lifetime.StopAsync());
        await first;
        Assert.True(job.JobCanceled);
        Assert.True(job.IsDisposed);
        Assert.Equal(1, job.Saves);
        Assert.Equal("interrupted", SyntheticJobService.ReadCheckpoint(database));
    }

    [Fact]
    public async Task DelayedStartupFailure_IsSafeAndCanCloseWithoutRebuilding()
    {
        var entered = Signal();
        var release = Signal();
        var service = new FakeService { OnStart = _ => { entered.SetResult(); return release.Task; } };
        var lifetime = Create(service);
        var first = lifetime.StartAsync();
        await entered.Task.WaitAsync(Generous);
        release.SetException(new IOException(Payload));
        var error = await Assert.ThrowsAsync<DesktopHostException>(() => first);
        Assert.Equal(DesktopHostState.StartupFailed, lifetime.State);
        Assert.Equal(DesktopHostFailure.StartupFailed, error.Failure);
        Assert.Null(error.InnerException);
        Assert.DoesNotContain("private", error.ToString());
        Assert.DoesNotContain(logger.Messages, message => message.Contains("private"));
        Assert.True(service.IsDisposed);
        Assert.Same(first, lifetime.StartAsync());
        await lifetime.StopAsync();
        Assert.Equal(DesktopHostState.Stopped, lifetime.State);
        Assert.Equal(1, hostsBuilt);
    }

    [Fact]
    public async Task UnexpectedStartupException_PropagatesAfterCleanup()
    {
        var service = new FakeService { OnStart = _ => throw new UnknownDefectException() };
        var lifetime = Create(service);
        await Assert.ThrowsAsync<UnknownDefectException>(lifetime.StartAsync);
        Assert.Equal(DesktopHostState.StartupFailed, lifetime.State);
        Assert.True(service.IsDisposed);
    }

    [Fact]
    public async Task UnexpectedCheckpointException_PropagatesAndFailsShutdown()
    {
        var service = new FakeService { OnSave = _ => throw new UnknownDefectException() };
        var lifetime = Create(service);
        await lifetime.StartAsync();
        await Assert.ThrowsAsync<AggregateException>(lifetime.StopAsync);
        Assert.Equal(DesktopHostState.ShutdownFailed, lifetime.State);
        Assert.Equal(DesktopHostFailure.CheckpointUnconfirmed, lifetime.Failure);
        Assert.True(service.IsDisposed);
    }

    [Fact]
    public async Task ServiceConstructionFailure_CanStillClose()
    {
        var lifetime = Create(services =>
            services.AddSingleton<IRecoverableWork>(_ => throw new IOException(Payload)));
        await Assert.ThrowsAsync<DesktopHostException>(lifetime.StartAsync);
        await lifetime.StopAsync();
        Assert.Equal(DesktopHostState.Stopped, lifetime.State);
    }

    [Fact]
    public async Task NoncooperativeStartup_TimesOutAndRetainsLateCleanup()
    {
        var release = Signal();
        var service = new FakeService { OnStart = _ => release.Task };
        var lifetime = Create(service, startupTimeout: Short, shutdownTimeout: Short);
        var error = await Assert.ThrowsAsync<DesktopHostException>(lifetime.StartAsync);
        Assert.Equal(DesktopHostFailure.StartupTimedOut, error.Failure);
        var stopError = await Assert.ThrowsAsync<DesktopHostException>(lifetime.StopAsync);
        Assert.Equal(DesktopHostFailure.CheckpointUnconfirmed, stopError.Failure);
        Assert.False(service.IsDisposed);
        release.SetResult();
        await lifetime.CleanupCompletion!.WaitAsync(Generous);
        Assert.True(service.IsDisposed);
        Assert.Equal(1, hostsBuilt);
        Assert.Equal(DesktopHostState.ShutdownFailed, lifetime.State);
    }

    [Fact]
    public async Task QuitDuringStartup_CancelsAndCleansUp()
    {
        var entered = Signal();
        var service = new FakeService
        {
            OnStart = token => { entered.SetResult(); return Signal().Task.WaitAsync(token); }
        };
        var lifetime = Create(service);
        var start = lifetime.StartAsync();
        await entered.Task.WaitAsync(Generous);
        await lifetime.StopAsync();
        var error = await Assert.ThrowsAsync<DesktopHostException>(() => start);
        Assert.Equal(DesktopHostFailure.StartupCanceled, error.Failure);
        Assert.Equal(DesktopHostState.Stopped, lifetime.State);
        Assert.True(service.IsDisposed);
    }

    [Fact]
    public async Task QuitDuringFailedStartup_UsesOneTotalShutdownBudget()
    {
        var saving = Signal();
        var release = Signal();
        var service = new FakeService
        {
            OnStart = _ => throw new IOException(Payload),
            OnSave = async _ => { saving.SetResult(); await release.Task; return true; }
        };
        var budget = TimeSpan.FromSeconds(2);
        var lifetime = Create(service, shutdownTimeout: budget);
        var starting = lifetime.StartAsync();
        await saving.Task.WaitAsync(Generous);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAsync<DesktopHostException>(lifetime.StopAsync);
        var elapsed = clock.Elapsed;
        var reportedFailure = lifetime.Failure;
        release.SetResult();
        await Assert.ThrowsAsync<DesktopHostException>(() => starting);
        await lifetime.CleanupCompletion!.WaitAsync(Generous);
        // Allow scheduler jitter, but reject two successive full-budget waits.
        Assert.True(elapsed < budget + TimeSpan.FromMilliseconds(500), $"Quit waited {elapsed}.");
        Assert.Equal(DesktopHostState.ShutdownFailed, lifetime.State);
        Assert.Equal(reportedFailure, lifetime.Failure);
    }

    [Fact]
    public async Task QuitBeforeStartup_ConstructsNoHost()
    {
        var lifetime = Create(new FakeService());
        await lifetime.StopAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(lifetime.StartAsync);
        Assert.Equal(0, hostsBuilt);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnconfirmedCheckpoint_FailsWithoutRetry(bool throws)
    {
        var service = new FakeService
        {
            OnSave = _ => throws ? throw new IOException(Payload) : Task.FromResult(false)
        };
        var lifetime = Create(service);
        await lifetime.StartAsync();
        var first = lifetime.StopAsync();
        var error = await Assert.ThrowsAsync<DesktopHostException>(() => first);
        Assert.Equal(DesktopHostFailure.CheckpointUnconfirmed, error.Failure);
        Assert.Equal(DesktopHostState.ShutdownFailed, lifetime.State);
        Assert.Same(first, lifetime.StopAsync());
        Assert.Equal(1, service.Saves);
        Assert.True(service.IsDisposed);
    }

    [Fact]
    public async Task BlockingCheckpoint_HasBoundedWaitAndIsNotDisposedUnderneath()
    {
        using var release = new ManualResetEventSlim();
        var service = new FakeService
        {
            OnSave = _ => { release.Wait(Generous); return Task.FromResult(true); }
        };
        var lifetime = Create(service, shutdownTimeout: Short);
        await lifetime.StartAsync();
        var stop = lifetime.StopAsync();
        Assert.False(stop.IsCompleted);
        var error = await Assert.ThrowsAsync<DesktopHostException>(() => stop.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(DesktopHostFailure.CheckpointUnconfirmed, error.Failure);
        Assert.False(service.IsDisposed);
        release.Set();
        await lifetime.CleanupCompletion!.WaitAsync(Generous);
        Assert.True(service.IsDisposed);
        Assert.Equal(DesktopHostState.ShutdownFailed, lifetime.State);
    }

    [Fact]
    public async Task StuckCancellation_RequestsCheckpointAndReportsFailure()
    {
        var cancellation = Signal();
        var service = new FakeService { OnCancel = _ => cancellation.Task };
        var lifetime = Create(service, shutdownTimeout: TimeSpan.FromSeconds(2));
        await lifetime.StartAsync();
        var error = await Assert.ThrowsAsync<DesktopHostException>(lifetime.StopAsync);
        Assert.Equal(1, service.Saves);
        Assert.Equal(DesktopHostFailure.ShutdownTimedOut, error.Failure);
        Assert.False(service.IsDisposed);
        cancellation.SetResult();
        await lifetime.CleanupCompletion!.WaitAsync(Generous);
        Assert.True(service.IsDisposed);
    }

    [Fact]
    public async Task LateUnexpectedStartupFault_RemainsObservable()
    {
        var entered = Signal();
        var release = Signal();
        var service = new FakeService { OnStart = _ => { entered.SetResult(); return release.Task; } };
        var lifetime = Create(service, startupTimeout: TimeSpan.FromSeconds(2), shutdownTimeout: Short);
        var starting = lifetime.StartAsync();
        await entered.Task.WaitAsync(Generous);
        await Assert.ThrowsAsync<DesktopHostException>(() => starting);
        Assert.Equal(1, service.Starts);
        release.SetException(new UnknownDefectException());
        await Assert.ThrowsAsync<AggregateException>(() => lifetime.CleanupCompletion!.WaitAsync(Generous));
        Assert.True(service.IsDisposed);
    }

    [Fact]
    public async Task BackgroundFault_PublishesFailureWithoutSensitiveLogging()
    {
        var fault = Signal();
        var failed = Signal();
        var lifetime = Create(services => services.AddHostedService(_ => new FaultingService(fault.Task)));
        lifetime.StateChanged += (_, _) =>
        {
            if (lifetime.State == DesktopHostState.ShutdownFailed) failed.TrySetResult();
        };
        await lifetime.StartAsync();
        fault.SetException(new IOException(Payload));
        await failed.Task.WaitAsync(Generous);
        Assert.Equal(DesktopHostFailure.ServiceFaulted, lifetime.Failure);
        await Assert.ThrowsAsync<DesktopHostException>(lifetime.StopAsync);
        Assert.DoesNotContain(logger.Messages, message => message.Contains("private"));
    }

    [Fact]
    public async Task BackgroundFaultRacingQuit_DoesNotBecomeSuccessfulStop()
    {
        var fault = Signal();
        var background = new FaultingService(fault.Task);
        var saving = Signal();
        var release = Signal();
        var service = new FakeService
        {
            OnSave = async _ => { saving.SetResult(); await release.Task; return true; }
        };
        var lifetime = Create(services =>
        {
            services.AddHostedService(_ => background);
            services.AddSingleton<IRecoverableWork>(service);
        });
        await lifetime.StartAsync();
        var stop = lifetime.StopAsync();
        await saving.Task.WaitAsync(Generous);
        fault.SetException(new IOException(Payload));
        await Assert.ThrowsAsync<IOException>(() => background.ExecuteTask!.WaitAsync(Generous));
        release.SetResult();
        var error = await Assert.ThrowsAsync<DesktopHostException>(() => stop);
        Assert.Equal(DesktopHostFailure.ServiceFaulted, error.Failure);
        Assert.Equal(DesktopHostState.ShutdownFailed, lifetime.State);
    }

    [Fact]
    public async Task BlockingDisposal_ReportsTimeoutWithoutClaimingCompletion()
    {
        using var release = new ManualResetEventSlim();
        var service = new FakeService { OnDispose = () => release.Wait(Generous) };
        var lifetime = Create(service, shutdownTimeout: Short);
        await lifetime.StartAsync();
        var error = await Assert.ThrowsAsync<DesktopHostException>(() =>
            lifetime.StopAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(DesktopHostFailure.ShutdownTimedOut, error.Failure);
        Assert.False(service.IsDisposed);
        release.Set();
        await lifetime.CleanupCompletion!.WaitAsync(Generous);
        Assert.True(service.IsDisposed);
        Assert.Equal(DesktopHostState.ShutdownFailed, lifetime.State);
    }

    [Fact]
    public async Task NoncooperativeBackgroundWork_IsNotDisposedWhileStillRunning()
    {
        var release = Signal();
        var service = new UncooperativeService(release.Task);
        var lifetime = Create(services => services.AddHostedService(_ => service), shutdownTimeout: Short);
        await lifetime.StartAsync();
        await Assert.ThrowsAsync<DesktopHostException>(lifetime.StopAsync);
        release.SetResult();
        await lifetime.CleanupCompletion!.WaitAsync(Generous);
        Assert.True(service.IsDisposed);
        Assert.False(service.DisposedWhileRunning);
        Assert.Equal(DesktopHostState.ShutdownFailed, lifetime.State);
    }

    [Fact]
    public async Task DisposalFailure_IsExplicitAndNeverRetried()
    {
        var service = new FakeService { OnDispose = () => throw new IOException(Payload) };
        var lifetime = Create(service);
        await lifetime.StartAsync();
        var stop = lifetime.StopAsync();
        var error = await Assert.ThrowsAsync<DesktopHostException>(() => stop);
        Assert.Equal(DesktopHostFailure.DisposalFailed, error.Failure);
        Assert.Same(stop, lifetime.StopAsync());
        Assert.False(service.IsDisposed);
        Assert.DoesNotContain(logger.Messages, message => message.Contains("private"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ViewModelRepeatedQuit_ClosesOnlyAfterConfirmedStop(bool checkpointFails)
    {
        var service = new FakeService { OnSave = _ => Task.FromResult(!checkpointFails) };
        var lifetime = Create(service);
        var model = new MainWindowViewModel(lifetime);
        var closes = 0;
        model.CloseRequested += (_, _) => closes++;
        await model.StartAsync();
        var quit = Assert.IsAssignableFrom<IAsyncRelayCommand>(model.QuitCommand);
        await quit.ExecuteAsync(null);
        await quit.ExecuteAsync(null);
        Assert.Equal(1, service.Saves);
        Assert.Equal(!checkpointFails, model.CanClose);
        Assert.Equal(checkpointFails ? 0 : 1, closes);
        if (checkpointFails)
        {
            Assert.True(model.ShutdownFailed);
            Assert.True(model.CloseAnywayCommand.CanExecute(null));
            model.CloseAnywayCommand.Execute(null);
            model.CloseAnywayCommand.Execute(null);
            Assert.True(model.CanClose);
            Assert.Equal(1, closes);
            Assert.Equal(DesktopHostState.ShutdownFailed, lifetime.State);
            Assert.Equal(1, service.Saves);
        }
    }

    [Fact]
    public async Task ViewModelStartupFailure_OffersSafeQuitAndNoRetry()
    {
        var service = new FakeService { OnStart = _ => throw new IOException(Payload) };
        var lifetime = Create(service);
        var model = new MainWindowViewModel(lifetime);
        var closes = 0;
        model.CloseRequested += (_, _) => closes++;
        await model.StartAsync();
        Assert.False(model.CanClose);
        Assert.DoesNotContain("private", model.Status);
        Assert.True(model.QuitCommand.CanExecute(null));
        await model.StartAsync();
        await Assert.IsAssignableFrom<IAsyncRelayCommand>(model.QuitCommand).ExecuteAsync(null);
        Assert.True(model.CanClose);
        Assert.Equal(1, closes);
        Assert.Equal(1, hostsBuilt);
    }

    [Fact]
    public async Task DefaultComposition_IsSingletonAndHasNoJobOrWebServices()
    {
        Assert.Same(DesktopHostLifetime.CreateDefault(), DesktopHostLifetime.CreateDefault());
        using (var host = DesktopHostComposition.Build())
        {
            Assert.Empty(host.Services.GetServices<IHostedService>());
            Assert.Empty(host.Services.GetServices<IRecoverableWork>());
        }
        var lifetime = new DesktopHostLifetime(DesktopHostComposition.Build, Generous, Generous, logger);
        await lifetime.StartAsync();
        await lifetime.StopAsync();
        Assert.Equal(DesktopHostState.Stopped, lifetime.State);
        Assert.DoesNotContain(AppDomain.CurrentDomain.GetAssemblies(),
            assembly => assembly.GetName().Name!.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal));
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private DesktopHostLifetime Create(FakeService service, TimeSpan? startupTimeout = null,
        TimeSpan? shutdownTimeout = null) => Create(services =>
        {
            services.AddSingleton(_ => service);
            services.AddHostedService(provider => provider.GetRequiredService<FakeService>());
            services.AddSingleton<IRecoverableWork>(provider => provider.GetRequiredService<FakeService>());
        }, startupTimeout, shutdownTimeout);

    private DesktopHostLifetime Create(Action<IServiceCollection> register, TimeSpan? startupTimeout = null,
        TimeSpan? shutdownTimeout = null) => new(() =>
        {
            Interlocked.Increment(ref hostsBuilt);
            var builder = Host.CreateEmptyApplicationBuilder(null);
            register(builder.Services);
            return builder.Build();
        }, startupTimeout ?? Generous, shutdownTimeout ?? Generous, logger);

    private sealed class UnknownDefectException : Exception;
    private sealed class FakeService : IHostedService, IRecoverableWork, IDisposable
    {
        public Func<CancellationToken, Task> OnStart { get; init; } = _ => Task.CompletedTask;
        public Func<CancellationToken, Task> OnCancel { get; init; } = _ => Task.CompletedTask;
        public Func<CancellationToken, Task<bool>> OnSave { get; init; } = _ => Task.FromResult(true);
        public Action? OnDispose { get; init; }
        public int Starts { get; private set; }
        public int Saves { get; private set; }
        public bool IsDisposed { get; private set; }
        public Task StartAsync(CancellationToken cancellationToken) { Starts++; return OnStart(cancellationToken); }
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task CancelWorkAsync(CancellationToken cancellationToken) => OnCancel(cancellationToken);
        public Task<bool> SaveRecoveryPointAsync(CancellationToken cancellationToken)
        {
            Saves++;
            return OnSave(cancellationToken);
        }
        public void Dispose()
        {
            if (IsDisposed) return;
            OnDispose?.Invoke();
            IsDisposed = true;
        }
    }
    private sealed class FaultingService(Task fault) : BackgroundService
    {
        protected override Task ExecuteAsync(CancellationToken stoppingToken) => fault.WaitAsync(stoppingToken);
    }
    private sealed class UncooperativeService(Task execution) : BackgroundService
    {
        public bool IsDisposed { get; private set; }
        public bool DisposedWhileRunning { get; private set; }
        protected override Task ExecuteAsync(CancellationToken stoppingToken) => execution;
        public override void Dispose()
        {
            if (IsDisposed) return;
            DisposedWhileRunning = !execution.IsCompleted;
            base.Dispose();
            IsDisposed = true;
        }
    }
    private sealed class RecordingLogger : ILogger
    {
        private readonly List<string> messages = [];
        public IReadOnlyList<string> Messages { get { lock (messages) return [.. messages]; } }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (messages) messages.Add(formatter(state, exception) + exception);
        }
    }
}
