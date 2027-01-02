using System.Threading.Channels;
using Microsoft.AI.Foundry.Local;
using Microsoft.Extensions.AI;
using Xunit;

namespace Desktop.Tests;

public sealed class StreamingChatClientTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);
    private static readonly ChatMessage[] Request = [new(ChatRole.User, "synthetic prompt")];

    [Fact]
    public async Task OrderedChunksEndOnceAndNextTurnCanComplete()
    {
        var backend = new ControlledBackend();
        using var client = new StreamingChatClient(backend, TimeSpan.FromMinutes(1));
        await using var stream = client.GetStreamingResponseAsync(Request).GetAsyncEnumerator();
        var first = stream.MoveNextAsync().AsTask();
        var call = await backend.NextAsync();
        call.Produce.SetResult();
        Assert.True(await first.WaitAsync(Limit));
        Assert.Equal("first", stream.Current.Text);
        Assert.True(await stream.MoveNextAsync().AsTask().WaitAsync(Limit));
        Assert.Equal("second", stream.Current.Text);
        await call.Cleaning.Task.WaitAsync(Limit);
        var end = stream.MoveNextAsync().AsTask();
        Assert.False(end.IsCompleted);
        call.Cleanup.SetResult();
        Assert.False(await end.WaitAsync(Limit));
        Assert.False(await stream.MoveNextAsync().AsTask().WaitAsync(Limit));

        var response = client.GetResponseAsync(Request);
        var second = await backend.NextAsync();
        second.Produce.SetResult();
        await second.Cleaning.Task.WaitAsync(Limit);
        second.Cleanup.SetResult();
        Assert.Equal("firstsecond", (await response.WaitAsync(Limit)).Messages.Single().Text);
    }

    [Fact]
    public async Task CancelRejectsOverlapUntilIgnoredCancellationAndCleanupFinish()
    {
        var backend = new ControlledBackend();
        using var client = new StreamingChatClient(backend, TimeSpan.FromMinutes(1));
        using var cancel = new CancellationTokenSource();
        var first = CollectAsync(client, cancel.Token);
        var call = await backend.NextAsync();
        call.Emit = false;
        call.Fault = true;
        var idle = client.WhenIdleAsync();

        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(Limit));
        await call.Cancelled.Task.WaitAsync(Limit);
        await Assert.ThrowsAsync<InferenceBusyException>(() => CollectAsync(client).WaitAsync(Limit));
        call.Produce.SetResult();
        await call.Cleaning.Task.WaitAsync(Limit);
        await Assert.ThrowsAsync<InferenceBusyException>(() => CollectAsync(client).WaitAsync(Limit));
        Assert.False(idle.IsCompleted);

        call.Cleanup.SetResult();
        var late = await Assert.ThrowsAsync<InferenceFailedException>(() => idle.WaitAsync(Limit));
        Assert.Equal("Local inference failed.", late.Message);
        Assert.Null(late.InnerException);
        var next = CollectAsync(client);
        var nextCall = await backend.NextAsync();
        nextCall.Produce.SetResult();
        await nextCall.Cleaning.Task.WaitAsync(Limit);
        nextCall.Cleanup.SetResult();
        Assert.Equal(new[] { "first", "second" }, await next.WaitAsync(Limit));
        Assert.NotNull(client.TakeFailure());
        Assert.Null(client.TakeFailure());
    }

    [Fact]
    public async Task CallbackFaultIsObservableAfterCancellationAndAfterAnotherTurn()
    {
        var backend = new ControlledBackend();
        using var client = new StreamingChatClient(backend, TimeSpan.FromMinutes(1));
        using var cancel = new CancellationTokenSource();
        var first = CollectAsync(client, cancel.Token);
        var call = await backend.NextAsync();
        call.Emit = false;
        call.CallbackFault = true;
        var completion = client.WhenIdleAsync();

        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(Limit));
        await call.Cancelled.Task.WaitAsync(Limit);
        call.Produce.SetResult();
        await call.Cleaning.Task.WaitAsync(Limit);
        await Assert.ThrowsAsync<InferenceBusyException>(() => CollectAsync(client).WaitAsync(Limit));
        call.Cleanup.SetResult();
        var error = await Assert.ThrowsAsync<InferenceFailedException>(() => completion.WaitAsync(Limit));
        Assert.Equal("Local inference failed.", error.Message);
        Assert.Null(error.InnerException);
        Assert.DoesNotContain("synthetic prompt", error.ToString());
        await Assert.ThrowsAsync<InferenceFailedException>(() => client.WhenIdleAsync().WaitAsync(Limit));

        var next = CollectAsync(client);
        var nextCall = await backend.NextAsync();
        nextCall.Produce.SetResult();
        await nextCall.Cleaning.Task.WaitAsync(Limit);
        nextCall.Cleanup.SetResult();
        Assert.Equal(new[] { "first", "second" }, await next.WaitAsync(Limit));
        Assert.NotNull(client.TakeFailure());
        Assert.Null(client.TakeFailure());
    }

    [Fact]
    public async Task DeadlineIsTerminalButDoesNotReleaseBusyBackend()
    {
        var backend = new ControlledBackend();
        var deadline = new CancellationTokenSource();
        var deadlines = new Queue<CancellationTokenSource>([deadline, new CancellationTokenSource()]);
        using var client = new StreamingChatClient(backend, TimeSpan.FromMinutes(1), () => deadlines.Dequeue());
        var first = CollectAsync(client);
        var call = await backend.NextAsync();
        call.Emit = false;
        var idle = client.WhenIdleAsync();
        deadline.Cancel();
        var error = await Assert.ThrowsAsync<TimeoutException>(() => first.WaitAsync(Limit));
        Assert.Equal("Local inference timed out.", error.Message);
        await call.Cancelled.Task.WaitAsync(Limit);
        await Assert.ThrowsAsync<InferenceBusyException>(() => CollectAsync(client).WaitAsync(Limit));
        call.Produce.SetResult();
        await call.Cleaning.Task.WaitAsync(Limit);
        call.Cleanup.SetResult();
        await idle.WaitAsync(Limit);
    }

    [Fact]
    public async Task CancellationWinsWhenBothSignalsArriveBetweenChunks()
    {
        var backend = new ControlledBackend();
        var deadline = new CancellationTokenSource();
        using var client = new StreamingChatClient(backend, TimeSpan.FromMinutes(1), () => deadline);
        using var cancel = new CancellationTokenSource();
        await using var stream = client.GetStreamingResponseAsync(Request, cancellationToken: cancel.Token)
            .GetAsyncEnumerator();
        var first = stream.MoveNextAsync().AsTask();
        var call = await backend.NextAsync();
        call.Produce.SetResult();
        Assert.True(await first.WaitAsync(Limit));
        await call.Cleaning.Task.WaitAsync(Limit);
        var idle = client.WhenIdleAsync();

        deadline.Cancel();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stream.MoveNextAsync().AsTask().WaitAsync(Limit));
        call.Cleanup.SetResult();
        await idle.WaitAsync(Limit);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PausedConsumerStillStopsProducerOnCallerCancellationOrDeadline(bool callerCancellation)
    {
        var backend = new ControlledBackend();
        using var caller = new CancellationTokenSource();
        using var deadline = new CancellationTokenSource();
        int deadlineCount = 0;
        using var client = new StreamingChatClient(backend, TimeSpan.FromMinutes(1), () =>
            Interlocked.Increment(ref deadlineCount) == 1 ? deadline : new CancellationTokenSource());
        await using var stream = client.GetStreamingResponseAsync(Request, cancellationToken: caller.Token)
            .GetAsyncEnumerator();
        var first = stream.MoveNextAsync().AsTask();
        var call = await backend.NextAsync();
        call.Produce.SetResult();
        Assert.True(await first.WaitAsync(Limit));
        Assert.Equal("first", stream.Current.Text);
        await call.Cleaning.Task.WaitAsync(Limit);
        var idle = client.WhenIdleAsync();

        if (callerCancellation) caller.Cancel();
        else deadline.Cancel();
        // Do not advance or dispose the iterator before checking the backend.
        await call.Cancelled.Task.WaitAsync(Limit);
        Assert.False(idle.IsCompleted);
        await Assert.ThrowsAsync<InferenceBusyException>(() => CollectAsync(client).WaitAsync(Limit));

        call.Cleanup.SetResult();
        await idle.WaitAsync(Limit);
        var next = CollectAsync(client);
        var nextCall = await backend.NextAsync();
        nextCall.Produce.SetResult();
        await nextCall.Cleaning.Task.WaitAsync(Limit);
        nextCall.Cleanup.SetResult();
        Assert.Equal(new[] { "first", "second" }, await next.WaitAsync(Limit));

        if (callerCancellation)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stream.MoveNextAsync().AsTask().WaitAsync(Limit));
        else
            await Assert.ThrowsAsync<TimeoutException>(() => stream.MoveNextAsync().AsTask().WaitAsync(Limit));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SignalAfterProducerCleanupIsSafeWhileConsumerIsPaused(bool callerCancellation)
    {
        var backend = new ControlledBackend();
        using var caller = new CancellationTokenSource();
        using var deadline = new CancellationTokenSource();
        using var client = new StreamingChatClient(backend, TimeSpan.FromMinutes(1), () => deadline);
        await using var stream = client.GetStreamingResponseAsync(Request, cancellationToken: caller.Token)
            .GetAsyncEnumerator();
        var first = stream.MoveNextAsync().AsTask();
        var call = await backend.NextAsync();
        call.Produce.SetResult();
        Assert.True(await first.WaitAsync(Limit));
        await call.Cleaning.Task.WaitAsync(Limit);
        var idle = client.WhenIdleAsync();
        call.Cleanup.SetResult();
        await idle.WaitAsync(Limit);

        // The operation's cancellation source has already been disposed.
        if (callerCancellation) caller.Cancel();
        else deadline.Cancel();
        if (callerCancellation)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stream.MoveNextAsync().AsTask().WaitAsync(Limit));
        else
            await Assert.ThrowsAsync<TimeoutException>(() => stream.MoveNextAsync().AsTask().WaitAsync(Limit));
        Assert.Null(client.TakeFailure());
    }

    [Fact]
    public async Task PausedCancellationKeepsBackendBusyUntilCallbacksAlsoFinish()
    {
        var backend = new BlockingCallbackBackend();
        using var caller = new CancellationTokenSource();
        using var client = new StreamingChatClient(backend, TimeSpan.FromMinutes(1));
        await using var stream = client.GetStreamingResponseAsync(Request, cancellationToken: caller.Token)
            .GetAsyncEnumerator();
        try
        {
            Assert.True(await stream.MoveNextAsync().AsTask().WaitAsync(Limit));
            var producer = await backend.Running.Task.WaitAsync(Limit);
            var idle = client.WhenIdleAsync();
            caller.Cancel();
            await backend.CallbackEntered.Task.WaitAsync(Limit);
            backend.FinishProducer.SetResult();
            await producer.WaitAsync(Limit);

            Assert.False(idle.IsCompleted);
            await Assert.ThrowsAsync<InferenceBusyException>(() => CollectAsync(client).WaitAsync(Limit));
            backend.ReleaseCallback.SetResult();
            await idle.WaitAsync(Limit);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stream.MoveNextAsync().AsTask().WaitAsync(Limit));
        }
        finally
        {
            backend.FinishProducer.TrySetResult();
            backend.ReleaseCallback.TrySetResult();
        }
    }

    [Fact]
    public async Task ConcurrentCancellationAndDisposalDoNotDisposeLiveBackend()
    {
        var backend = new ControlledBackend();
        using var caller = new CancellationTokenSource();
        var client = new StreamingChatClient(backend, TimeSpan.FromMinutes(1));
        var stream = client.GetStreamingResponseAsync(Request, cancellationToken: caller.Token).GetAsyncEnumerator();
        var first = stream.MoveNextAsync().AsTask();
        var call = await backend.NextAsync();
        call.Produce.SetResult();
        Assert.True(await first.WaitAsync(Limit));
        await call.Cleaning.Task.WaitAsync(Limit);

        var start = NewSignal();
        var cancel = Task.Run(async () => { await start.Task; caller.Cancel(); });
        var disposeClient = Task.Run(async () => { await start.Task; client.Dispose(); });
        var disposeStream = Task.Run(async () => { await start.Task; await stream.DisposeAsync(); });
        start.SetResult();
        await Task.WhenAll(cancel, disposeClient, disposeStream).WaitAsync(Limit);
        await call.Cancelled.Task.WaitAsync(Limit);
        var disposal = client.DisposeAsync().AsTask();
        Assert.False(disposal.IsCompleted);
        Assert.False(backend.Disposed);
        call.Cleanup.SetResult();
        await disposal.WaitAsync(Limit);
        Assert.Equal(1, backend.DisposeCount);
        Assert.Null(client.TakeFailure());
    }

    [Fact]
    public async Task AbandoningEnumerationCancelsButDoesNotFreeLiveBackend()
    {
        var backend = new ControlledBackend();
        using var client = new StreamingChatClient(backend, TimeSpan.FromMinutes(1));
        var stream = client.GetStreamingResponseAsync(Request).GetAsyncEnumerator();
        var first = stream.MoveNextAsync().AsTask();
        var call = await backend.NextAsync();
        call.Produce.SetResult();
        Assert.True(await first.WaitAsync(Limit));
        await call.Cleaning.Task.WaitAsync(Limit);
        var idle = client.WhenIdleAsync();

        await stream.DisposeAsync();
        await call.Cancelled.Task.WaitAsync(Limit);
        await Assert.ThrowsAsync<InferenceBusyException>(() => CollectAsync(client).WaitAsync(Limit));
        call.Cleanup.SetResult();
        await idle.WaitAsync(Limit);
    }

    [Fact]
    public async Task BackendErrorsAreSanitizedAndUnavailableModelIsNamed()
    {
        var backend = new ControlledBackend();
        using var client = new StreamingChatClient(backend, TimeSpan.FromMinutes(1));
        var failed = CollectAsync(client);
        var first = await backend.NextAsync();
        first.Emit = false;
        first.Fault = true;
        first.Produce.SetResult();
        await first.Cleaning.Task.WaitAsync(Limit);
        first.Cleanup.SetResult();
        var error = await Assert.ThrowsAsync<InferenceFailedException>(() => failed.WaitAsync(Limit));
        Assert.Equal("Local inference failed.", error.Message);
        Assert.Null(error.InnerException);

        var unavailable = CollectAsync(client);
        var second = await backend.NextAsync();
        second.Emit = false;
        second.Unavailable = true;
        second.Produce.SetResult();
        await second.Cleaning.Task.WaitAsync(Limit);
        second.Cleanup.SetResult();
        var missing = await Assert.ThrowsAsync<ModelUnavailableException>(() => unavailable.WaitAsync(Limit));
        Assert.Equal("synthetic-model", missing.ModelName);
        Assert.Equal("Local model unavailable.", missing.Message);
        Assert.Null(missing.InnerException);
    }

    [Fact]
    public async Task FailureAfterPartialUpdatesHasOneSanitizedTerminal()
    {
        var backend = new ControlledBackend();
        using var client = new StreamingChatClient(backend, TimeSpan.FromMinutes(1));
        await using var stream = client.GetStreamingResponseAsync(Request).GetAsyncEnumerator();
        var first = stream.MoveNextAsync().AsTask();
        var call = await backend.NextAsync();
        call.Fault = true;
        call.Produce.SetResult();
        Assert.True(await first.WaitAsync(Limit));
        Assert.True(await stream.MoveNextAsync().AsTask().WaitAsync(Limit));
        await call.Cleaning.Task.WaitAsync(Limit);
        call.Cleanup.SetResult();
        var error = await Assert.ThrowsAsync<InferenceFailedException>(() => stream.MoveNextAsync().AsTask().WaitAsync(Limit));
        Assert.DoesNotContain("synthetic prompt", error.ToString());
        Assert.False(await stream.MoveNextAsync().AsTask().WaitAsync(Limit));
    }

    [Theory]
    [InlineData(FinishReason.Length)]
    [InlineData(FinishReason.Error)]
    public async Task NonStopFinishAfterPartialUpdatesDoesNotComplete(FinishReason reason)
    {
        var backend = new ControlledBackend();
        using var client = new StreamingChatClient(backend, TimeSpan.FromMinutes(1));
        await using var stream = client.GetStreamingResponseAsync(Request).GetAsyncEnumerator();
        var first = stream.MoveNextAsync().AsTask();
        var call = await backend.NextAsync();
        call.FinishReason = reason;
        call.Produce.SetResult();
        Assert.True(await first.WaitAsync(Limit));
        Assert.True(await stream.MoveNextAsync().AsTask().WaitAsync(Limit));
        await call.Cleaning.Task.WaitAsync(Limit);
        call.Cleanup.SetResult();
        await Assert.ThrowsAsync<InferenceFailedException>(() => stream.MoveNextAsync().AsTask().WaitAsync(Limit));
        Assert.False(await stream.MoveNextAsync().AsTask().WaitAsync(Limit));
    }

    [Fact]
    public async Task DisposeWaitsForProducerAndCleanupBeforeDisposingBackend()
    {
        var backend = new ControlledBackend();
        var client = new StreamingChatClient(backend, TimeSpan.FromMinutes(1));
        var first = CollectAsync(client);
        var call = await backend.NextAsync();
        call.Emit = false;
        client.Dispose();
        var disposal = client.DisposeAsync().AsTask();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(Limit));
        await call.Cancelled.Task.WaitAsync(Limit);
        Assert.False(disposal.IsCompleted);
        Assert.False(backend.Disposed);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => CollectAsync(client).WaitAsync(Limit));
        call.Produce.SetResult();
        await call.Cleaning.Task.WaitAsync(Limit);
        Assert.False(backend.Disposed);
        call.Cleanup.SetResult();
        await disposal.WaitAsync(Limit);
        Assert.True(backend.Disposed);
        await client.DisposeAsync();
        Assert.Equal(1, backend.DisposeCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConcurrentDisposeClaimsBackendOnceOnEitherSideOfCompletion(bool finishFirst)
    {
        var backend = new ControlledBackend();
        var client = new StreamingChatClient(backend, TimeSpan.FromMinutes(1));
        var first = CollectAsync(client);
        var call = await backend.NextAsync();
        call.Emit = false;
        call.Produce.SetResult();
        await call.Cleaning.Task.WaitAsync(Limit);
        var idle = client.WhenIdleAsync();

        if (finishFirst)
        {
            call.Cleanup.SetResult();
            await idle.WaitAsync(Limit);
            Assert.Empty(await first.WaitAsync(Limit));
        }

        var start = NewSignal();
        var disposers = Enumerable.Range(0, 16).Select(_ => Task.Run(async () =>
        {
            await start.Task;
            client.Dispose();
        })).ToArray();
        start.SetResult();
        await Task.WhenAll(disposers).WaitAsync(Limit);

        if (!finishFirst)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(Limit));
            Assert.False(backend.Disposed);
            call.Cleanup.SetResult();
            await idle.WaitAsync(Limit);
        }
        await client.DisposeAsync().AsTask().WaitAsync(Limit);
        Assert.Equal(1, backend.DisposeCount);
    }

    [Fact]
    public async Task CompletionAndConcurrentDisposalClaimTheBackendOnlyOnce()
    {
        for (int iteration = 0; iteration < 12; iteration++)
        {
            var backend = new ControlledBackend();
            var client = new StreamingChatClient(backend, TimeSpan.FromMinutes(1));
            var first = CollectAsync(client);
            var call = await backend.NextAsync();
            call.Emit = false;
            call.Produce.SetResult();
            await call.Cleaning.Task.WaitAsync(Limit);

            var start = NewSignal();
            var contenders = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
            {
                await start.Task;
                client.Dispose();
            })).Append(Task.Run(async () =>
            {
                await start.Task;
                call.Cleanup.SetResult();
            })).ToArray();
            start.SetResult();
            await Task.WhenAll(contenders).WaitAsync(Limit);
            var terminal = await Record.ExceptionAsync(() => first.WaitAsync(Limit));
            if (terminal is not null) Assert.IsAssignableFrom<OperationCanceledException>(terminal);
            else Assert.Empty(await first);
            await client.DisposeAsync().AsTask().WaitAsync(Limit);
            Assert.Equal(1, backend.DisposeCount);
        }
    }

    [Fact]
    public async Task PrecancelledRequestDoesNotStartBackend()
    {
        var backend = new ControlledBackend();
        using var client = new StreamingChatClient(backend, TimeSpan.FromMinutes(1));
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CollectAsync(client, cancel.Token));
        Assert.Equal(0, backend.StartCount);
    }

    [Fact]
    public async Task ExpiredDeadlineBeforeSchedulingDoesNotStartBackend()
    {
        var backend = new ControlledBackend();
        using var deadline = new CancellationTokenSource();
        deadline.Cancel();
        using var client = new StreamingChatClient(backend, TimeSpan.FromMinutes(1), () => deadline);
        await Assert.ThrowsAsync<TimeoutException>(() => CollectAsync(client).WaitAsync(Limit));
        await client.WhenIdleAsync().WaitAsync(Limit);
        Assert.Equal(0, backend.StartCount);
    }

    [Fact]
    public async Task RegistrationSetupFailureReleasesTheSlot()
    {
        var backend = new ControlledBackend();
        var disposedDeadline = new CancellationTokenSource();
        disposedDeadline.Dispose();
        int deadlineCount = 0;
        using var client = new StreamingChatClient(backend, TimeSpan.FromMinutes(1), () =>
            Interlocked.Increment(ref deadlineCount) == 1 ? disposedDeadline : new CancellationTokenSource());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => CollectAsync(client).WaitAsync(Limit));
        await Assert.ThrowsAsync<InferenceFailedException>(() => client.WhenIdleAsync().WaitAsync(Limit));
        Assert.Equal(0, backend.StartCount);

        var next = CollectAsync(client);
        var call = await backend.NextAsync();
        call.Produce.SetResult();
        await call.Cleaning.Task.WaitAsync(Limit);
        call.Cleanup.SetResult();
        Assert.Equal(new[] { "first", "second" }, await next.WaitAsync(Limit));
    }

    [Fact]
    public async Task DisposalFailureIsReportedWithoutProviderDetails()
    {
        var backend = new ControlledBackend { DisposeFault = true };
        var client = new StreamingChatClient(backend, TimeSpan.FromMinutes(1));
        var error = await Assert.ThrowsAsync<InferenceFailedException>(() => client.DisposeAsync().AsTask().WaitAsync(Limit));
        Assert.Equal("Local inference failed.", error.Message);
        Assert.Null(error.InnerException);
        Assert.Equal(1, backend.DisposeCount);
    }

    private static async Task<string[]> CollectAsync(StreamingChatClient client, CancellationToken token = default)
    {
        var updates = new List<string>();
        await foreach (var update in client.GetStreamingResponseAsync(Request, cancellationToken: token))
            updates.Add(update.Text);
        return updates.ToArray();
    }

    private sealed class ControlledBackend : IStreamingBackend
    {
        private readonly Channel<Call> calls = Channel.CreateUnbounded<Call>();
        private int startCount;
        private int disposeCount;
        internal int StartCount => Volatile.Read(ref startCount);
        internal int DisposeCount => Volatile.Read(ref disposeCount);
        internal bool Disposed => DisposeCount != 0;
        internal bool DisposeFault { get; set; }
        internal async Task<Call> NextAsync() => await calls.Reader.ReadAsync().AsTask().WaitAsync(Limit);

        public async Task RunAsync(IEnumerable<ChatMessage> messages, ChatOptions? options,
            Func<ChatResponseUpdate, ValueTask> publish, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref startCount);
            var call = new Call();
            using var registration = cancellationToken.Register(() =>
            {
                call.Cancelled.TrySetResult();
                if (call.CallbackFault) throw new InvalidOperationException("synthetic prompt in callback error");
            });
            calls.Writer.TryWrite(call);
            try
            {
                // Deliberately ignore cancellation until the test releases the backend.
                await call.Produce.Task;
                if (call.Emit)
                {
                    await publish(new ChatResponseUpdate(ChatRole.Assistant, "first"));
                    await publish(new ChatResponseUpdate(ChatRole.Assistant, "second"));
                }
            }
            finally
            {
                call.Cleaning.TrySetResult();
                await call.Cleanup.Task;
            }
            if (call.Unavailable) throw new ModelUnavailableException("synthetic-model");
            if (call.Fault) throw new InvalidOperationException("synthetic prompt in provider error");
            if (call.FinishReason is { } reason) FoundryLocalStreamingBackend.ValidateFinishReason(reason);
        }

        public void Dispose()
        {
            Interlocked.Increment(ref disposeCount);
            if (DisposeFault) throw new InvalidOperationException("synthetic prompt in disposal error");
        }
    }

    private sealed class BlockingCallbackBackend : IStreamingBackend
    {
        internal TaskCompletionSource<Task> Running { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource CallbackEntered { get; } = NewSignal();
        internal TaskCompletionSource ReleaseCallback { get; } = NewSignal();
        internal TaskCompletionSource FinishProducer { get; } = NewSignal();

        public Task RunAsync(IEnumerable<ChatMessage> messages, ChatOptions? options,
            Func<ChatResponseUpdate, ValueTask> publish, CancellationToken cancellationToken)
        {
            var work = RunCoreAsync(publish, cancellationToken);
            Running.TrySetResult(work);
            return work;
        }

        private async Task RunCoreAsync(Func<ChatResponseUpdate, ValueTask> publish, CancellationToken token)
        {
            // A cancellation callback is synchronous; its registration is owned by the token source.
            _ = token.Register(() =>
            {
                CallbackEntered.TrySetResult();
                if (!ReleaseCallback.Task.Wait(Limit)) throw new TimeoutException("Callback test guard expired.");
            });
            await publish(new ChatResponseUpdate(ChatRole.Assistant, "first"));
            await FinishProducer.Task;
        }

        public void Dispose() { }
    }

    private sealed class Call
    {
        internal TaskCompletionSource Produce { get; } = NewSignal();
        internal TaskCompletionSource Cleaning { get; } = NewSignal();
        internal TaskCompletionSource Cleanup { get; } = NewSignal();
        internal TaskCompletionSource Cancelled { get; } = NewSignal();
        internal bool Emit { get; set; } = true;
        internal bool Fault { get; set; }
        internal bool CallbackFault { get; set; }
        internal bool Unavailable { get; set; }
        internal FinishReason? FinishReason { get; set; }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
