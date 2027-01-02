using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using Desktop;
using Microsoft.AI.Foundry.Local;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

internal static class TrainedProof
{
    internal const string ModelId = "orsetto-qwen25-05b-instruct-generic-cpu:1";
    internal static readonly TimeSpan TurnLimit = TimeSpan.FromSeconds(180);
    private static readonly (string Name, long Size, string Digest)[] Assets =
    [
        ("model.onnx", 191725, "4bab94c84fbdd6f3ef6351505aa3cad6d8011e99c5886b2e3def4ddd99f74cd3"),
        ("model.onnx.data", 320970752, "049349730cf56adaf79e2444c11eddc76ac4b114b2953c3959274952a17d5b6c"),
        ("tokenizer.json", 11421892, "3fd169731d2cbde95e10bf356d66d5997fd885dd8dbb6fb4684da3f23b2585d8"),
        ("genai_config.json", 1581, "a023918fb6dfdf680b0267bdb4ead00083a954194d8178d8fb1af7a0d9adbe63"),
        ("tokenizer_config.json", 691, "bd9df05957db8b747d5b6fae78d8a00cc1f1bebe46f7bf3d159c17e0aaf9a5b2"),
        ("chat_template.jinja", 2507, "cd8e9439f0570856fd70470bf8889ebd8b5d1107207f67a5efb46e342330527f"),
        ("LICENSE", 11343, "832dd9e00a68dd83b3c3fb9f5588dad7dcf337a0db50f7d9483f310cd292e92e")
    ];

    internal static void ValidateAssets(string directory,
        IReadOnlyList<(string Name, long Size, string Digest)>? assets = null)
    {
        assets ??= Assets;
        Require(Directory.GetFileSystemEntries(directory).Length == assets.Count);
        foreach (var (name, size, digest) in assets)
        {
            string path = Path.Combine(directory, name);
            FileInfo file = new(path);
            Require(file.Exists && file.LinkTarget is null && file.Length == size);
            using FileStream stream = File.OpenRead(path);
            Require(stream.Length == size && Convert.ToHexStringLower(SHA256.HashData(stream)) == digest);
        }
    }

    internal static async Task RunAsync(Dictionary<string, double> result)
    {
        result["stage"] = 5;
        Require(!FoundryLocalManager.IsInitialized);
        await InitializationDiagnostics.CreateAsync(
            () => FoundryLocalManager.CreateAsync(CreateConfiguration(), NullLogger.Instance), result);
        FoundryLocalManager manager = FoundryLocalManager.Instance;
        await CompleteWithCleanupAsync(RegisterAndRunAsync(manager, result), () =>
        {
            manager.Dispose();
            return Task.CompletedTask;
        });

        result["stage"] = 15;
        Require(!FoundryLocalManager.IsInitialized);
        await FoundryLocalManager.CreateAsync(CreateConfiguration(), NullLogger.Instance);
        FoundryLocalManager restarted = FoundryLocalManager.Instance;
        await CompleteWithCleanupAsync(RunRestartAsync(restarted, manager, result), () =>
        {
            restarted.Dispose();
            return Task.CompletedTask;
        });
        Require(!FoundryLocalManager.IsInitialized);
    }

    internal static Configuration CreateConfiguration() => new()
    {
        AppName = "orsetto-offline-proof",
        AppDataDir = "/state/app",
        ModelCacheDir = "/state/models",
        LogsDir = "/state/logs",
        DisableNonessentialTelemetry = true,
        UseSharedHost = false,
        Web = null
    };

    private static async Task RegisterAndRunAsync(FoundryLocalManager manager, Dictionary<string, double> result)
    {
        Require(manager.Urls is null);
        result["stage"] = 6;
        ICatalog catalog = await manager.GetCatalogAsync(CatalogType.Local);
        ModelInfoBuilder metadata = new ModelInfoBuilder()
            .SetStringProperty(ModelInfoPropertyKeys.Task, "chat-completion")
            .SetStringProperty(ModelInfoPropertyKeys.DeviceType, "CPU")
            .SetStringProperty(ModelInfoPropertyKeys.ExecutionProvider, "CPUExecutionProvider");
        await catalog.RegisterModelAsync("/model", ModelId, metadata);
        Task turns = RunTurns(catalog, result);
        await CompleteWithCleanupAsync(turns, () =>
        {
            // Preserve SDK-created registration only after successful cleanup,
            // so the fresh manager must resolve it without another registration.
            if (turns.IsCompletedSuccessfully) return Task.CompletedTask;
            return catalog.UnregisterModelAsync(ModelId);
        });
        Require(manager.Urls is null);
    }

    private static async Task RunRestartAsync(FoundryLocalManager manager, FoundryLocalManager previous,
        Dictionary<string, double> result)
    {
        Require(!ReferenceEquals(manager, previous));
        Require(manager.Urls is null);
        ICatalog catalog = await manager.GetCatalogAsync(CatalogType.Local);
        await CompleteWithCleanupAsync(RunRestartTurnAsync(catalog, result),
            () => catalog.UnregisterModelAsync(ModelId));
        Require(manager.Urls is null);
    }

    private static async Task RunRestartTurnAsync(ICatalog catalog, Dictionary<string, double> result)
    {
        IModel? loaded = null;
        TurnEvidence evidence = new();
        RecordingBackend? backend = null;

        async Task<StreamingChatClient> CreateClient(IModel model)
        {
            Require(string.Equals(model.Id, ModelId, StringComparison.Ordinal));
            result["cached_restart_resolved"] = 1;
            loaded = model;
            await model.LoadAsync();
            RecordingBackend candidate = new(CreateInference(model, () => evidence), () => evidence);
            try
            {
                StreamingChatClient client = new(candidate, TurnLimit);
                backend = candidate;
                return client;
            }
            catch
            {
                candidate.Dispose();
                throw;
            }
        }

        async Task RunClientAsync()
        {
            await using StreamingChatClient client = await CreateCachedNamedClientAsync(
                ModelId, name => catalog.GetModelVariantAsync(name),
                model => model.IsCachedAsync(), model => model.GetPathAsync(), "/model", CreateClient);
            await CompleteTurn(client, evidence,
                [new ChatMessage(ChatRole.User, "Say hello again.")], Stopwatch.StartNew());
            Require(backend is not null && backend.Active == 0 && backend.MaximumActive == 1
                && client.TakeFailure() is null);
        }

        await CompleteWithCleanupAsync(RunClientAsync(), async () =>
        {
            if (loaded is not null) await loaded.UnloadAsync();
        });
        result["cached_restart_turn"] = 1;
    }

    internal static async Task CompleteWithCleanupAsync(Task operation, Func<Task> cleanup)
    {
        await Task.WhenAny(operation);
        Task completion = Task.WhenAll(operation, InvokeCleanupAsync());
        try { await completion; }
        catch when (completion.IsFaulted)
        {
            AggregateException errors = completion.Exception
                ?? throw new InvalidOperationException("Cleanup failure was unavailable.");
            if (errors.InnerExceptions.Count == 1) ExceptionDispatchInfo.Capture(errors.InnerExceptions[0]).Throw();
            throw errors;
        }

        async Task InvokeCleanupAsync() => await cleanup();
    }

    // This is a proof-only boundary, not a desktop model factory. Resolution
    // failure must not invoke the callback that loads the model and creates a client.
    internal static async Task<TClient> CreateNamedClientAsync<TModel, TClient>(
        string name, Func<string, Task<TModel?>> resolve, Func<TModel, Task<TClient>> create)
        where TModel : class
    {
        TModel? model = await resolve(name);
        if (model is null) throw new ModelUnavailableException(name);
        return await create(model);
    }

    internal static async Task VerifyCachedPathAsync(
        Func<Task<bool>> isCached, Func<Task<string>> getPath, string expectedPath)
    {
        Require(await isCached());
        Require(string.Equals(Path.GetFullPath(await getPath()), Path.GetFullPath(expectedPath), StringComparison.Ordinal));
    }

    internal static Task<TClient> CreateCachedNamedClientAsync<TModel, TClient>(
        string name, Func<string, Task<TModel?>> resolve, Func<TModel, Task<bool>> isCached,
        Func<TModel, Task<string>> getPath, string expectedPath, Func<TModel, Task<TClient>> create)
        where TModel : class =>
        CreateNamedClientAsync(name, resolve, async model =>
        {
            await VerifyCachedPathAsync(() => isCached(model), () => getPath(model), expectedPath);
            return await create(model);
        });

    private static FoundryLocalStreamingBackend CreateInference(IModel model, Func<TurnEvidence?> getEvidence)
    {
        ChatSession session = new(model);
        try
        {
            session.SetOptions(new RequestOptions
            {
                Search = new SearchOptions { MaxOutputTokens = 256, DoSample = false }
            });
            return new FoundryLocalStreamingBackend(session, reason => getEvidence()?.ObserveFinal(reason),
                (canceled, turns) => getEvidence()?.ObserveCancellation(canceled, turns));
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    private static async Task RunTurns(ICatalog catalog, Dictionary<string, double> result)
    {
        IModel? loaded = null;
        TurnEvidence? evidence = null;
        RecordingBackend? backend = null;
        int creationAttempts = 0;
        using CancellationTokenSource deadline = new();
        using CancellationTokenSource nativeDeadline = new();
        bool useDeadline = false;
        bool useNativeDeadline = false;

        async Task<StreamingChatClient> CreateClient(IModel model)
        {
            creationAttempts++;
            Require(string.Equals(model.Id, ModelId, StringComparison.Ordinal));
            loaded = model;
            await model.LoadAsync();
            RecordingBackend candidate = new(CreateInference(model, () => evidence), () => evidence);
            try
            {
                StreamingChatClient client = new(candidate, TurnLimit, () =>
                {
                    if (useNativeDeadline)
                    {
                        useNativeDeadline = false;
                        return nativeDeadline;
                    }
                    if (useDeadline)
                    {
                        useDeadline = false;
                        return deadline;
                    }
                    return new CancellationTokenSource(TurnLimit);
                });
                backend = candidate;
                return client;
            }
            catch
            {
                candidate.Dispose();
                throw;
            }
        }

        async Task RunClientAsync()
        {
            result["stage"] = 11;
            const string missingName = "orsetto-missing:1";
            try
            {
                await using StreamingChatClient unexpected = await CreateCachedNamedClientAsync(
                    missingName, name => catalog.GetModelVariantAsync(name),
                    model => model.IsCachedAsync(), model => model.GetPathAsync(), "/model", CreateClient);
                throw new InvalidOperationException("Unavailable model was accepted.");
            }
            catch (ModelUnavailableException failure) when (failure.ModelName == missingName)
            {
                Require(creationAttempts == 0 && loaded is null && backend is null);
            }
            result["unavailable_model"] = 1;
            result["stage"] = 6;
            await using StreamingChatClient client = await CreateCachedNamedClientAsync(
                ModelId, name => catalog.GetModelVariantAsync(name),
                model => model.IsCachedAsync(), model => model.GetPathAsync(), "/model", CreateClient);
            await ExerciseClient(client, backend ?? throw new InvalidOperationException("Client creation failed."),
                deadline, nativeDeadline, result,
                value => evidence = value, () => useDeadline = true, () => useNativeDeadline = true);
        }
        await CompleteWithCleanupAsync(RunClientAsync(), async () =>
        {
            if (loaded is not null) await loaded.UnloadAsync();
        });
    }

    private static async Task ExerciseClient(StreamingChatClient client, RecordingBackend backend,
        CancellationTokenSource deadline, CancellationTokenSource nativeDeadline, Dictionary<string, double> result,
        Action<TurnEvidence> setEvidence, Action enableDeadline, Action enableNativeDeadline)
    {
        TurnEvidence evidence;

        result["stage"] = 7;
        evidence = new TurnEvidence();
        setEvidence(evidence);
        Stopwatch clock = Stopwatch.StartNew();
        string first = await CompleteTurn(client, evidence, [new ChatMessage(ChatRole.User, "Say hello.")], clock);
        result["first_token_ms"] = evidence.FirstTokenMilliseconds;
        result["completion_ms"] = clock.Elapsed.TotalMilliseconds;
        result["updates"] = evidence.Updates;
        result["terminal_results"] = evidence.Terminals;
        result["peak_working_set_bytes"] = Process.GetCurrentProcess().PeakWorkingSet64;

        result["stage"] = 8;
        evidence = new TurnEvidence();
        setEvidence(evidence);
        await CompleteTurn(client, evidence,
        [
            new ChatMessage(ChatRole.User, "Say hello."),
            new ChatMessage(ChatRole.Assistant, first),
            new ChatMessage(ChatRole.User, "Say goodbye.")
        ], Stopwatch.StartNew());
        Require(backend.MaximumActive == 1);
        result["second_turn"] = 1;

        result["stage"] = 9;
        evidence = new TurnEvidence();
        setEvidence(evidence);
        await StopTurn(client, backend, false, deadline, result);
        result["stage"] = 10;
        evidence = new TurnEvidence();
        setEvidence(evidence);
        enableDeadline();
        await StopTurn(client, backend, true, deadline, result);

        result["stage"] = 13;
        evidence = new TurnEvidence();
        setEvidence(evidence);
        using CancellationTokenSource caller = new();
        Stopwatch cancellation = Stopwatch.StartNew();
        try
        {
            await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(
                [new ChatMessage(ChatRole.User, "List fifty fictional planets, one per line.")],
                cancellationToken: caller.Token))
            {
                evidence.ObserveUpdate(update, cancellation.Elapsed.TotalMilliseconds);
                if (!caller.IsCancellationRequested)
                {
                    cancellation.Restart();
                    caller.Cancel();
                }
            }
            throw new InvalidOperationException("Cancellation did not win.");
        }
        catch (OperationCanceledException) when (caller.IsCancellationRequested)
        {
            await client.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        evidence.ValidateCanceled();
        Require(backend.Active == 0 && backend.MaximumActive == 1 && client.TakeFailure() is null);
        result["native_cancel_cleanup_ms"] = cancellation.Elapsed.TotalMilliseconds;
        result["native_cancel_won"] = 1;
        evidence = new TurnEvidence();
        setEvidence(evidence);
        await CompleteTurn(client, evidence, [new ChatMessage(ChatRole.User, "Say hello.")], Stopwatch.StartNew());
        Require(backend.MaximumActive == 1);
        result["native_cancel_recovery"] = 1;

        result["stage"] = 14;
        evidence = new TurnEvidence();
        setEvidence(evidence);
        enableNativeDeadline();
        result["native_timeout_cleanup_ms"] = await ExecuteDeadlineTurnAsync(client, backend, evidence, nativeDeadline);
        result["native_timeout_won"] = 1;
        evidence = new TurnEvidence();
        setEvidence(evidence);
        await CompleteTurn(client, evidence, [new ChatMessage(ChatRole.User, "Say hello.")], Stopwatch.StartNew());
        Require(backend.Active == 0 && backend.MaximumActive == 1 && client.TakeFailure() is null);
        result["native_timeout_recovery"] = 1;
    }

    internal static async Task<double> ExecuteDeadlineTurnAsync(StreamingChatClient client, RecordingBackend backend,
        TurnEvidence evidence, CancellationTokenSource deadline, TimeSpan? cleanupLimit = null)
    {
        Require(!backend.Hold && backend.Active == 0 && client.TakeFailure() is null);
        TimeSpan limit = cleanupLimit ?? TimeSpan.FromSeconds(10);
        bool armed = false;
        Stopwatch clock = Stopwatch.StartNew();
        Task turn = ReadAsync();
        try
        {
            await turn.WaitAsync(TurnLimit);
            throw new InvalidOperationException("Deadline did not win.");
        }
        catch (TimeoutException) when (deadline.IsCancellationRequested && turn.IsFaulted)
        {
            Require(turn.Exception?.InnerException is TimeoutException);
            await client.WhenIdleAsync().WaitAsync(limit);
        }
        Require(armed && clock.Elapsed < limit);
        evidence.ValidateCanceled();
        Require(backend.Active == 0 && backend.MaximumActive == 1 && client.TakeFailure() is null);
        return clock.Elapsed.TotalMilliseconds;

        async Task ReadAsync()
        {
            await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(
                [new ChatMessage(ChatRole.User, "List fifty fictional planets, one per line.")]))
            {
                evidence.ObserveUpdate(update, clock.Elapsed.TotalMilliseconds);
                if (!armed)
                {
                    armed = true;
                    clock.Restart();
                    deadline.CancelAfter(TimeSpan.FromMilliseconds(50));
                }
            }
        }
    }

    internal static async Task<string> CompleteTurn(StreamingChatClient client, TurnEvidence evidence,
        ChatMessage[] messages, Stopwatch clock, CancellationToken cancellationToken = default)
    {
        StringBuilder text = new();
        await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(messages, cancellationToken: cancellationToken))
        {
            evidence.ObserveUpdate(update, clock.Elapsed.TotalMilliseconds);
            text.Append(update.Text);
            Require(text.Length <= 65536);
        }
        await client.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));
        evidence.ValidateCompleted();
        return text.ToString();
    }

    private static async Task StopTurn(StreamingChatClient client, RecordingBackend backend,
        bool timeout, CancellationTokenSource deadline, Dictionary<string, double> result)
    {
        backend.Hold = true;
        backend.Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenSource caller = new();
        Task turn = Drain(client, caller.Token);
        await backend.Entered.Task.WaitAsync(TurnLimit);
        try
        {
            await foreach (var _ in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "Overlap.")]))
                throw new InvalidOperationException("Overlap accepted.");
            throw new InvalidOperationException("Busy state missing.");
        }
        catch (InferenceBusyException)
        {
            result["busy_rejected"] = 1;
        }
        Stopwatch clock = Stopwatch.StartNew();
        if (timeout) deadline.CancelAfter(TimeSpan.FromMilliseconds(50)); else caller.Cancel();
        try
        {
            await turn.WaitAsync(TimeSpan.FromSeconds(10));
            throw new InvalidOperationException("Stop not observed.");
        }
        catch (TimeoutException) when (timeout && turn.IsFaulted)
        {
            Require(turn.Exception?.InnerException is TimeoutException);
        }
        catch (OperationCanceledException) when (!timeout && caller.IsCancellationRequested)
        {
            Require(caller.IsCancellationRequested);
        }
        await client.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Require(backend.Active == 0 && backend.MaximumActive == 1 && client.TakeFailure() is null);
        result[timeout ? "timeout_cleanup_ms" : "cancel_cleanup_ms"] = clock.Elapsed.TotalMilliseconds;
        backend.Hold = false;
    }

    private static async Task Drain(StreamingChatClient client, CancellationToken cancellationToken)
    {
        await foreach (var _ in client.GetStreamingResponseAsync(
            [new ChatMessage(ChatRole.User, "Say hello.")], cancellationToken: cancellationToken)) { }
    }

    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Proof condition failed.");
    }

    internal sealed class TurnEvidence
    {
        private readonly Queue<ChatResponseUpdate> published = new();
        private readonly object gate = new();
        private FinishReason finalReason;
        private int cancellationObservations;
        private bool terminalCanceled;
        private ulong committedTurns;
        internal int Terminals { get; private set; }
        internal int Updates { get; private set; }
        internal double FirstTokenMilliseconds { get; private set; }

        internal void ObservePublication(ChatResponseUpdate update)
        {
            lock (gate) published.Enqueue(update);
        }

        internal void ObserveUpdate(ChatResponseUpdate update, double elapsed)
        {
            lock (gate)
            {
                Require(published.Count > 0 && ReferenceEquals(published.Dequeue(), update));
                Require(!string.IsNullOrEmpty(update.Text));
                if (Updates++ == 0) FirstTokenMilliseconds = elapsed;
            }
        }

        internal void ObserveFinal(FinishReason reason)
        {
            lock (gate)
            {
                Terminals++;
                finalReason = reason;
            }
        }

        internal void ObserveCancellation(bool canceled, ulong turns)
        {
            lock (gate)
            {
                cancellationObservations++;
                terminalCanceled = canceled;
                committedTurns = turns;
            }
        }

        internal void ValidateCompleted()
        {
            lock (gate) Require(Updates > 0 && published.Count == 0 && Terminals == 1 && finalReason == FinishReason.Stop);
        }

        internal void ValidateCanceled()
        {
            lock (gate) Require(Updates > 0 && Terminals == 0 && cancellationObservations == 1
                && terminalCanceled && committedTurns == 0);
        }
    }

    internal sealed class RecordingBackend(IStreamingBackend inner, Func<TurnEvidence?> getEvidence) : IStreamingBackend
    {
        internal TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Hold;
        internal int Active;
        internal int MaximumActive;

        public async Task RunAsync(IEnumerable<ChatMessage> messages, ChatOptions? options,
            Func<ChatResponseUpdate, ValueTask> publish, CancellationToken cancellationToken)
        {
            int active = Interlocked.Increment(ref Active);
            int previous = Volatile.Read(ref MaximumActive);
            while (active > previous)
            {
                int observed = Interlocked.CompareExchange(ref MaximumActive, active, previous);
                if (observed == previous) break;
                previous = observed;
            }
            try
            {
                await inner.RunAsync(messages, options, async update =>
                {
                    if (Hold)
                    {
                        Entered.TrySetResult();
                        await Task.Delay(Timeout.Infinite, cancellationToken);
                    }
                    getEvidence()?.ObservePublication(update);
                    await publish(update);
                }, cancellationToken);
            }
            finally
            {
                Interlocked.Decrement(ref Active);
            }
        }

        public void Dispose() => inner.Dispose();
    }
}
