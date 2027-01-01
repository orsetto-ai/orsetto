using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Desktop.Tests;

public sealed class ConversationRecoveryTests : IDisposable
{
    private const string Middle = "Middle constraint: never overwrite.";
    private const string Previous = "Synthetic summary. Middle constraint: never overwrite.";
    private readonly string directory = Path.Combine(Path.GetTempPath(), "orsetto-context-" + Guid.NewGuid().ToString("N"));

    public ConversationRecoveryTests() => Directory.CreateDirectory(directory);

    public void Dispose() => Directory.Delete(directory, recursive: true);

    private ConversationHost Seed()
    {
        var host = new ConversationHost(directory);
        for (int i = 0; i < 80; i++)
            host.Store.Append(ConversationEntryKind.User, i == 40 ? Middle : $"Synthetic message {i}.");
        host.Store.Append(ConversationEntryKind.Pin, "Keep the report local.");
        host.Store.Append(ConversationEntryKind.ToolResult, "A synthetic action completed once.");
        return host;
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("cancel")]
    [InlineData("truncated")]
    public async Task FailurePreservesPriorSummaryAndAllOriginalData(string scenario)
    {
        using var host = Seed();
        using var cancel = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new TaskCompletionSource<SummaryResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var generator = new ScriptedGenerator(
            (_, _) => Task.FromResult(new SummaryResponse(Previous, SummaryCompletion.Complete)),
            (_, _) =>
            {
                started.TrySetResult();
                return scenario == "truncated"
                    ? Task.FromResult(new SummaryResponse("partial", SummaryCompletion.Truncated))
                    : pending.Task;
            },
            (_, _) => Task.FromResult(new SummaryResponse("smaller", SummaryCompletion.Complete)));
        var recovery = new ConversationRecovery(host, generator,
            scenario == "timeout" ? TimeSpan.FromMilliseconds(500) : TimeSpan.FromSeconds(10));
        Assert.Equal(SummaryStatus.Updated, (await recovery.SummarizeAsync(default)).Status);
        var before = host.Store.Entries();
        var operation = recovery.SummarizeAsync(cancel.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            if (scenario == "cancel")
            {
                cancel.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);
            }
            else
            {
                var result = await operation.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(scenario == "timeout" ? SummaryStatus.TimedOut : SummaryStatus.Truncated, result.Status);
            }
            Assert.Equal(before, host.Store.Entries());
            Assert.Contains(generator.Requests[1].Messages, entry => entry.Content == Middle);
            var context = host.Store.NextTurn();
            Assert.Contains(Middle, Assert.IsType<ConversationSummary>(context.Summary).Text);
            Assert.Single(context.Pins);
            Assert.Single(context.ToolResults);
            Assert.Equal(SummaryStatus.Partial, (await recovery.RetryAsync([41], 100, default)).Status);
            Assert.Equal(Previous, host.Store.CurrentSummary()?.Text);
            host.Store.Append(ConversationEntryKind.User, "Next synthetic turn.");
            Assert.Contains(host.Store.NextTurn().UncoveredMessages, e => e.Content == "Next synthetic turn.");
        }
        finally
        {
            pending.TrySetResult(new SummaryResponse("Late", SummaryCompletion.Complete));
            await recovery.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        host.Dispose();
        using var restarted = new ConversationHost(directory);
        Assert.Equal(Previous, restarted.Store.CurrentSummary()?.Text);
        Assert.Contains(restarted.Store.Entries(), entry => entry.Content == Middle);
        Assert.Single(restarted.Store.NextTurn().Pins);
        Assert.Single(restarted.Store.NextTurn().ToolResults);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("unknown")]
    public async Task UnusableOutputPreservesPriorSummaryAndNextTurnContext(string scenario)
    {
        using var host = Seed();
        var generator = new ScriptedGenerator(
            (_, _) => Task.FromResult(new SummaryResponse(Previous, SummaryCompletion.Complete)),
            (_, _) => Task.FromResult(scenario == "empty"
                ? new SummaryResponse(" ", SummaryCompletion.Complete)
                : new SummaryResponse("partial", SummaryCompletion.Unknown)));
        var recovery = new ConversationRecovery(host, generator, TimeSpan.FromSeconds(10));
        Assert.Equal(SummaryStatus.Updated, (await recovery.SummarizeAsync(default)).Status);
        var originals = host.Store.Entries();

        var result = await recovery.SummarizeAsync(default);

        Assert.Equal(scenario == "empty" ? SummaryStatus.Empty : SummaryStatus.Unknown, result.Status);
        Assert.Equal(originals, host.Store.Entries());
        Assert.Equal(Previous, result.Summary?.Text);
        host.Dispose();
        using var restarted = new ConversationHost(directory);
        Assert.Equal(originals, restarted.Store.Entries());
        var context = restarted.Store.NextTurn();
        var summary = Assert.IsType<ConversationSummary>(context.Summary);
        Assert.Equal(Previous, summary.Text);
        Assert.Contains(Middle, summary.Text);
        Assert.Equal(originals.Select(e => e.Sequence), summary.Sources);
        Assert.Empty(context.UncoveredMessages);
        Assert.Single(context.Pins);
        Assert.Single(context.ToolResults);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NextTurnUsesOneSnapshotAcrossConcurrentAppendAndSummaryCommit(bool hasPriorSummary)
    {
        using var host = Seed();
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = host.DatabasePath, Pooling = false
        }.ToString()))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "PRAGMA journal_mode=WAL";
            Assert.Equal("wal", command.ExecuteScalar());
        }
        var originalEntries = host.Store.Entries();
        if (hasPriorSummary)
        {
            long prior = host.Store.Start(1000, retry: false);
            Assert.Equal(SummaryStatus.Updated, host.Store.Finish(prior, SummaryStatus.Updated,
                Previous, originalEntries.Select(entry => entry.Sequence).ToArray()));
        }
        var actionLog = Path.Combine(directory, "synthetic-action.txt");
        File.AppendAllText(actionLog, "one synthetic action\n");
        long newer = host.Store.Start(1000, retry: false);
        var reachedBoundary = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var writerFinished = new ManualResetEventSlim();
        var reading = Task.Run(() => host.Store.NextTurn(() =>
        {
            reachedBoundary.SetResult();
            if (!writerFinished.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
        }));
        await reachedBoundary.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            host.Store.Append(ConversationEntryKind.User, "Concurrent turn.");
            host.Store.Append(ConversationEntryKind.Pin, "Concurrent pin.");
            host.Store.Append(ConversationEntryKind.ToolResult, "Concurrent result.");
            var all = host.Store.Entries();
            Assert.Equal(SummaryStatus.Updated, host.Store.Finish(newer, SummaryStatus.Updated,
                "New summary. Middle constraint: never overwrite.", all.Select(entry => entry.Sequence).ToArray()));
        }
        finally { writerFinished.Set(); }

        var snapshot = await reading.WaitAsync(TimeSpan.FromSeconds(10));
        if (hasPriorSummary)
        {
            var prior = Assert.IsType<ConversationSummary>(snapshot.Summary);
            Assert.Equal(Previous, prior.Text);
            Assert.Equal(originalEntries.Select(entry => entry.Sequence), prior.Sources);
            Assert.Empty(snapshot.UncoveredMessages);
        }
        else
        {
            Assert.Null(snapshot.Summary);
            Assert.Equal(originalEntries.Where(entry => entry.Kind == ConversationEntryKind.User), snapshot.UncoveredMessages);
        }
        Assert.Single(snapshot.Pins);
        Assert.Single(snapshot.ToolResults);
        var latest = host.Store.NextTurn();
        Assert.Equal("New summary. Middle constraint: never overwrite.", latest.Summary?.Text);
        Assert.Equal(host.Store.Entries().Select(entry => entry.Sequence), latest.Summary?.Sources);
        Assert.Empty(latest.UncoveredMessages);
        Assert.Equal(2, latest.Pins.Count);
        Assert.Equal(2, latest.ToolResults.Count);
        Assert.Single(File.ReadAllLines(actionLog));
    }

    [Fact]
    public async Task AbandonedGeneratorRetainsOwnershipAndSurfacesLateFault()
    {
        using var host = Seed();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new TaskCompletionSource<SummaryResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var recovery = new ConversationRecovery(host, new ScriptedGenerator((_, _) =>
        {
            started.SetResult();
            return pending.Task;
        }), TimeSpan.FromMilliseconds(500));
        var work = recovery.SummarizeAsync(default);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(SummaryStatus.TimedOut, (await work).Status);
        host.Dispose();
        try
        {
            Assert.Throws<IOException>(() => new ConversationHost(directory));
            var failure = new InvalidOperationException("Synthetic late failure");
            pending.SetException(failure);
            Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(
                () => recovery.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10))));
            using var restarted = new ConversationHost(directory);
            Assert.Equal(SummaryStatus.TimedOut, restarted.Store.LatestStatus());
        }
        finally { pending.TrySetResult(new SummaryResponse("cleanup", SummaryCompletion.Complete)); }
    }

    [Fact]
    public async Task TimeoutWithoutPriorSummaryKeepsOriginalContext()
    {
        using var host = Seed();
        var pending = new TaskCompletionSource<SummaryResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var recovery = new ConversationRecovery(host, new ScriptedGenerator((_, _) => pending.Task),
            TimeSpan.FromMilliseconds(500));
        try
        {
            Assert.Equal(SummaryStatus.TimedOut, (await recovery.SummarizeAsync(default)).Status);
            var next = host.Store.NextTurn();
            Assert.Null(next.Summary);
            Assert.Contains(next.UncoveredMessages, e => e.Content == Middle);
            Assert.Single(next.Pins);
            Assert.Single(next.ToolResults);
        }
        finally
        {
            pending.TrySetResult(new SummaryResponse("Late", SummaryCompletion.Complete));
            await recovery.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task ExpectedGeneratorCancellationCompletesCleanup()
    {
        using var host = Seed();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new TaskCompletionSource<SummaryResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var recovery = new ConversationRecovery(host, new ScriptedGenerator((_, token) =>
        {
            token.Register(() => pending.TrySetCanceled(token));
            started.SetResult();
            return pending.Task;
        }), TimeSpan.FromMilliseconds(500));
        var operation = recovery.SummarizeAsync(default);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(SummaryStatus.TimedOut, (await operation).Status);
        await recovery.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task CallbackAndLateGeneratorFailuresAreBothObservable()
    {
        using var host = Seed();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new TaskCompletionSource<SummaryResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var recovery = new ConversationRecovery(host, new ScriptedGenerator((_, token) =>
        {
            token.Register(() => throw new ArgumentException("Synthetic callback failure"));
            started.SetResult();
            return pending.Task;
        }), TimeSpan.FromMilliseconds(500));
        var operation = recovery.SummarizeAsync(default);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(SummaryStatus.TimedOut, (await operation).Status);
        pending.SetException(new InvalidOperationException("Synthetic late failure"));
        var error = await Assert.ThrowsAsync<AggregateException>(
            () => recovery.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Contains(error.Flatten().InnerExceptions, e => e is ArgumentException);
        Assert.Contains(error.Flatten().InnerExceptions, e => e is InvalidOperationException);
    }

    [Fact]
    public async Task RecoveryDoesNotRepeatRecordedSyntheticAction()
    {
        using var host = Seed();
        var actionLog = Path.Combine(directory, "synthetic-action.txt");
        File.AppendAllText(actionLog, "one synthetic action\n");
        var pending = new TaskCompletionSource<SummaryResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var recovery = new ConversationRecovery(host, new ScriptedGenerator(
            (_, _) => pending.Task,
            (_, _) => Task.FromResult(new SummaryResponse("retry", SummaryCompletion.Complete))),
            TimeSpan.FromMilliseconds(500));
        try
        {
            Assert.Equal(SummaryStatus.TimedOut, (await recovery.SummarizeAsync(default)).Status);
            Assert.Equal(SummaryStatus.Updated, (await recovery.RetryAsync([41], 100, default)).Status);
            Assert.Single(host.Store.NextTurn().ToolResults);
            Assert.Single(File.ReadAllLines(actionLog));
        }
        finally
        {
            pending.TrySetResult(new SummaryResponse("Late", SummaryCompletion.Complete));
            await recovery.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task IndependentServicesShareCapacityWhileGeneratorsRemainRunning()
    {
        using var host = Seed();
        var one = new TaskCompletionSource<SummaryResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var two = new TaskCompletionSource<SummaryResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new ConversationRecovery(host, new ScriptedGenerator((_, _) => one.Task), TimeSpan.FromMilliseconds(500));
        var second = new ConversationRecovery(host, new ScriptedGenerator((_, _) => two.Task), TimeSpan.FromMilliseconds(500));
        var thirdGenerator = new ScriptedGenerator((_, _) =>
            Task.FromResult(new SummaryResponse("unexpected", SummaryCompletion.Complete)));
        var third = new ConversationRecovery(host, thirdGenerator, TimeSpan.FromSeconds(10));
        try
        {
            Assert.Equal(SummaryStatus.TimedOut, (await first.SummarizeAsync(default)).Status);
            Assert.Equal(SummaryStatus.TimedOut, (await second.SummarizeAsync(default)).Status);
            Assert.Equal(SummaryStatus.Busy, (await third.SummarizeAsync(default)).Status);
            Assert.Empty(thirdGenerator.Requests);
        }
        finally
        {
            one.TrySetResult(new SummaryResponse("Late", SummaryCompletion.Complete));
            two.TrySetResult(new SummaryResponse("Late", SummaryCompletion.Complete));
            await Task.WhenAll(first.WhenIdleAsync(), second.WhenIdleAsync()).WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public void IndependentAndDisposedStoresCannotMutateTheJournal()
    {
        var host = Seed();
        var original = host.Store;
        var independent = new ConversationStore(host);
        Assert.Throws<InvalidOperationException>(() => independent.Append(ConversationEntryKind.User, "bypass"));
        host.Dispose();
        using var reopened = new ConversationHost(directory);
        Assert.Throws<ObjectDisposedException>(() => original.Append(ConversationEntryKind.User, "stale"));
        Assert.DoesNotContain(reopened.Store.Entries(), e => e.Content is "bypass" or "stale");
    }

    [Fact]
    public void ConversationHostIsNotInTheDesktopAssembly()
    {
        var app = typeof(DraftViewModel).Assembly;
        Assert.NotSame(app, typeof(ConversationHost).Assembly);
        Assert.Null(app.GetType("Desktop.ConversationHost"));
        Assert.Null(app.GetType("Desktop.Tests.ConversationHost"));
    }

    [Fact]
    public void HardlinkedDatabaseCanBypassTestFixtureOwnership()
    {
        var original = Path.Combine(directory, "original");
        var alias = Path.Combine(directory, "alias");
        Directory.CreateDirectory(original);
        Directory.CreateDirectory(alias);
        using var first = new ConversationHost(original);
        first.Store.Start(100, retry: false);
        var aliasPath = Path.Combine(alias, "conversation.sqlite");
        bool linked = OperatingSystem.IsWindows()
            ? CreateHardLinkWindows(aliasPath, first.DatabasePath, 0)
            : CreateHardLinkUnix(first.DatabasePath, aliasPath) == 0;
        Assert.True(linked, $"Hard link failed with native error {Marshal.GetLastPInvokeError()}.");

        using var second = new ConversationHost(alias);
        Assert.Equal(SummaryStatus.Interrupted, first.Store.LatestStatus());
    }

    [Fact]
    public async Task CrossProcessOwnerExcludesNormalizedAliasesUntilExit()
    {
        using (var host = Seed()) Assert.Contains(host.Store.Entries(), entry => entry.Content == Middle);
        using var child = Process.Start(new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            ArgumentList = { typeof(PrototypeTestProcess).Assembly.Location, "conversation-owner", directory }
        }) ?? throw new InvalidOperationException("Could not start owner process.");
        try
        {
            Assert.Equal("owned", await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)));
            var alias = Path.Combine(directory, "..", Path.GetFileName(directory), ".");
            Assert.Throws<IOException>(() => new ConversationHost(alias));
        }
        finally
        {
            if (!child.HasExited) child.Kill();
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            await child.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        using var restarted = new ConversationHost(directory);
        Assert.Contains(restarted.Store.Entries(), entry => entry.Content == Middle);
    }

    [Fact]
    public void LinkedDirectoryIsRejectedBeforeOpeningTheJournal()
    {
        var target = Path.Combine(directory, "target");
        var link = Path.Combine(directory, "link");
        Directory.CreateDirectory(target);
        if (OperatingSystem.IsWindowsVersionAtLeast(10)) TestJunction.Create(link, target);
        else Directory.CreateSymbolicLink(link, target);
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => new ConversationHost(link));
            Assert.Empty(Directory.GetFileSystemEntries(target));
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public async Task KillingTheRecoveryServiceDuringGenerationPreservesCommittedState()
    {
        var actionLog = Path.Combine(directory, "synthetic-action.txt");
        File.AppendAllText(actionLog, "one synthetic action\n");
        IReadOnlyList<ConversationEntry> baseline;
        using (var host = Seed())
        {
            var recovery = new ConversationRecovery(host, new ScriptedGenerator(
                (_, _) => Task.FromResult(new SummaryResponse(Previous, SummaryCompletion.Complete))), TimeSpan.FromSeconds(10));
            Assert.Equal(SummaryStatus.Updated, (await recovery.SummarizeAsync(default)).Status);
            baseline = host.Store.Entries();
        }
        using var child = Process.Start(new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            ArgumentList = { typeof(PrototypeTestProcess).Assembly.Location, "conversation", directory }
        }) ?? throw new InvalidOperationException("Could not start checkpoint process.");
        try
        {
            Assert.Equal("generating", await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)));
            Assert.False(child.HasExited);
        }
        finally
        {
            if (!child.HasExited) child.Kill();
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            await child.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        for (int i = 0; i < 2; i++)
        {
            using var reopened = new ConversationHost(directory);
            Assert.Equal(SummaryStatus.Interrupted, reopened.Store.LatestStatus());
            Assert.Equal(baseline, reopened.Store.Entries());
            var next = reopened.Store.NextTurn();
            Assert.Contains(Middle, Assert.IsType<ConversationSummary>(next.Summary).Text);
            Assert.Single(next.Pins);
            Assert.Single(next.ToolResults);
            Assert.Single(File.ReadAllLines(actionLog));
        }
        using var resumed = new ConversationHost(directory);
        var retry = new ConversationRecovery(resumed, new ScriptedGenerator(
            (_, _) => Task.FromResult(new SummaryResponse("smaller", SummaryCompletion.Complete))),
            TimeSpan.FromSeconds(10));
        Assert.Equal(SummaryStatus.Partial, (await retry.RetryAsync([41], 100, default)).Status);
        Assert.Equal(Previous, resumed.Store.CurrentSummary()?.Text);
        Assert.Single(File.ReadAllLines(actionLog));
    }

    private sealed class ScriptedGenerator(params Func<SummaryRequest, CancellationToken, Task<SummaryResponse>>[] scripts)
        : ISummaryGenerator
    {
        private int next;
        internal List<SummaryRequest> Requests { get; } = [];
        public Task<SummaryResponse> GenerateAsync(SummaryRequest request, CancellationToken token)
        {
            lock (Requests)
            {
                Requests.Add(request);
                return scripts[next++](request, token);
            }
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkWindows(string newName, string existingName, nint security);

    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int CreateHardLinkUnix(string existingName, string newName);
}
