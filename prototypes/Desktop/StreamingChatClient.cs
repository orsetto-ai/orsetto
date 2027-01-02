using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.AI;

namespace Desktop;

// RunAsync must serialize publications and return only after its producer and all
// per-request resources have stopped, including when cancellation is ignored.
// The client owns the backend and disposes it only after that contract is met.
internal interface IStreamingBackend : IDisposable
{
    Task RunAsync(IEnumerable<ChatMessage> messages, ChatOptions? options,
        Func<ChatResponseUpdate, ValueTask> publish, CancellationToken cancellationToken);
}

internal sealed class ModelUnavailableException(string modelName) : Exception("Local model unavailable.")
{
    internal string ModelName { get; } = modelName;
}

internal sealed class InferenceBusyException() : Exception("Local inference is busy.") { }
internal sealed class InferenceFailedException() : Exception("Local inference failed.") { }

// The opt-in demo uses a synthetic backend; no native implementation is supplied.
internal sealed class StreamingChatClient : IChatClient, IAsyncDisposable
{
    private readonly object gate = new();
    private readonly IStreamingBackend backend;
    private readonly Func<CancellationTokenSource> createDeadline;
    private readonly TaskCompletionSource<bool> disposal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Operation? active;
    private Task<Exception?> lastCompletion = Task.FromResult<Exception?>(null);
    private bool disposed;
    private bool disposalScheduled;
    private bool pendingFailure;

    internal StreamingChatClient(IStreamingBackend backend, TimeSpan timeout,
        Func<CancellationTokenSource>? createDeadline = null)
    {
        ArgumentNullException.ThrowIfNull(backend);
        if (timeout <= TimeSpan.Zero || timeout.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(nameof(timeout));
        this.backend = backend;
        this.createDeadline = createDeadline ?? (() => new CancellationTokenSource(timeout));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var deadline = createDeadline();
        Operation operation;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (active is not null) throw new InferenceBusyException();
            active = operation = new Operation();
            lastCompletion = operation.Completion.Task;
        }

        CancellationTokenSource? waiting = null;
        CancellationTokenRegistration callerStop = default;
        CancellationTokenRegistration deadlineStop = default;
        try
        {
            waiting = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken, deadline.Token, operation.Token);
            // The iterator can be suspended at a yield while the backend is still live.
            // Stop it independently of the consumer's next MoveNextAsync/DisposeAsync.
            callerStop = cancellationToken.Register(static state => ((Operation)state!).Stop(), operation);
            deadlineStop = deadline.Token.Register(static state => ((Operation)state!).Stop(), operation);
            _ = Task.Run(() => ProduceAsync(operation, messages, options));
        }
        catch
        {
            deadlineStop.Dispose();
            callerStop.Dispose();
            waiting?.Dispose();
            operation.Stop();
            await CompleteAsync(operation, new InferenceFailedException());
            throw;
        }
        using var ownedWaiting = waiting!;
        using var ownedCallerStop = callerStop;
        using var ownedDeadlineStop = deadlineStop;
        try
        {
            while (true)
            {
                bool available;
                try
                {
                    available = await operation.Updates.Reader.WaitToReadAsync(ownedWaiting.Token);
                }
                catch (OperationCanceledException)
                {
                    ThrowStopped(cancellationToken, deadline.Token);
                    throw;
                }

                ThrowStopped(cancellationToken, deadline.Token);
                if (!available)
                {
                    if (operation.Failure is not null) throw operation.Failure;
                    yield break;
                }
                while (operation.Updates.Reader.TryRead(out var update))
                {
                    ThrowStopped(cancellationToken, deadline.Token);
                    ownedWaiting.Token.ThrowIfCancellationRequested();
                    yield return update;
                }
            }
        }
        finally
        {
            operation.Stop();
        }
    }

    private static void ThrowStopped(CancellationToken cancellation, CancellationToken deadline)
    {
        cancellation.ThrowIfCancellationRequested();
        if (deadline.IsCancellationRequested) throw new TimeoutException("Local inference timed out.");
    }

    private async Task ProduceAsync(Operation operation, IEnumerable<ChatMessage> messages, ChatOptions? options)
    {
        Exception? failure = null;
        try
        {
            operation.Token.ThrowIfCancellationRequested();
            await backend.RunAsync(messages, options,
                update => operation.Updates.Writer.WriteAsync(update, operation.Token), operation.Token);
        }
        catch (Exception error)
        {
            // Do not retain provider exceptions: their messages may include request data.
            failure = error switch
            {
                ModelUnavailableException missing => new ModelUnavailableException(missing.ModelName),
                OperationCanceledException when operation.Token.IsCancellationRequested => null,
                _ => new InferenceFailedException()
            };
        }
        finally
        {
            await CompleteAsync(operation, failure);
        }
    }

    private async Task CompleteAsync(Operation operation, Exception? failure)
    {
        try { await operation.FinishCancellationAsync(); }
        catch (InferenceFailedException error) { failure = error; }
        bool scheduleDisposal;
        lock (gate)
        {
            operation.Failure = failure;
            active = null;
            if (failure is InferenceFailedException) pendingFailure = true;
            operation.Updates.Writer.TryComplete();
            operation.Completion.TrySetResult(failure);
            scheduleDisposal = ClaimDisposal();
        }
        if (scheduleDisposal) ScheduleBackendDisposal();
    }

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var text = new StringBuilder();
        await foreach (var update in GetStreamingResponseAsync(messages, options, cancellationToken))
        {
            // Do not silently discard tool calls or other non-text content.
            if (update.Contents.Any(content => content is not TextContent))
                throw new NotSupportedException("Non-text responses require the streaming API.");
            text.Append(update.Text);
        }
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, text.ToString()));
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    // The latest producer outcome remains available after the consumer has stopped.
    // Capture this task before a later turn if that turn's particular outcome is needed.
    internal Task WhenIdleAsync()
    {
        lock (gate) return ObserveCompletionAsync(lastCompletion);
    }

    private static async Task ObserveCompletionAsync(Task<Exception?> completion)
    {
        var failure = await completion;
        if (failure is not null) throw failure;
    }

    // Retain a safe category even if another turn starts before a late fault is observed.
    internal InferenceFailedException? TakeFailure()
    {
        lock (gate)
        {
            if (!pendingFailure) return null;
            pendingFailure = false;
            return new InferenceFailedException();
        }
    }

    public void Dispose()
    {
        Operation? operation;
        bool scheduleDisposal;
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            operation = active;
            scheduleDisposal = ClaimDisposal();
        }
        operation?.Stop();
        if (scheduleDisposal) ScheduleBackendDisposal();
    }

    public async ValueTask DisposeAsync()
    {
        Dispose();
        if (!await disposal.Task) throw new InferenceFailedException();
    }

    // Called only under gate, together with the active/disposed transition.
    private bool ClaimDisposal()
    {
        if (!disposed || active is not null || disposalScheduled) return false;
        disposalScheduled = true;
        return true;
    }

    private void ScheduleBackendDisposal()
    {
        _ = Task.Run(() =>
        {
            try
            {
                backend.Dispose();
                disposal.TrySetResult(true);
            }
            catch (Exception)
            {
                disposal.TrySetResult(false);
            }
        });
    }

    private sealed class Operation
    {
        private readonly object gate = new();
        private readonly CancellationTokenSource source = new();
        private Task? cancellation;
        private bool finishing;

        internal CancellationToken Token => source.Token;
        internal Channel<ChatResponseUpdate> Updates { get; } = Channel.CreateBounded<ChatResponseUpdate>(16);
        internal TaskCompletionSource<Exception?> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Exception? Failure { get; set; }

        internal void Stop()
        {
            lock (gate)
            {
                if (!finishing && cancellation is null) cancellation = source.CancelAsync();
            }
        }

        internal async Task FinishCancellationAsync()
        {
            Task? pending;
            lock (gate)
            {
                finishing = true;
                pending = cancellation;
            }
            try
            {
                if (pending is not null) await pending;
            }
            catch (Exception)
            {
                throw new InferenceFailedException();
            }
            finally
            {
                source.Dispose();
            }
        }
    }
}
