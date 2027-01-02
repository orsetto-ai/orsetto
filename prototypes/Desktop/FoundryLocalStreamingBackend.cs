using Microsoft.AI.Foundry.Local;
using Microsoft.Extensions.AI;

namespace Desktop;

internal readonly record struct FoundryMessageInput(MessageRole Role, string Text);

// The SDK boundary is replaceable in tests without constructing native handles.
// RunAsync must not return or throw until its producer and response cleanup stop.
internal interface IFoundryStreamingSession : IDisposable
{
    ulong TurnCount { get; }
    void SetStreaming();
    void UndoTurns(ulong count);
    Task<FinishReason> RunAsync(IReadOnlyList<FoundryMessageInput> messages, RequestOptions? requestOptions,
        Func<ChatResponseUpdate, ValueTask> publish, CancellationToken cancellationToken);
}

internal sealed class FoundryLocalStreamingBackend : IStreamingBackend
{
    private readonly object gate = new();
    private readonly IFoundryStreamingSession session;
    private readonly Func<RequestOptions?>? requestOptions;
    private bool running;
    private bool disposed;

    // An empty session transfers to this adapter for exclusive use and disposal.
    // The caller must not retain access after transfer; populated sessions stay caller-owned.
    internal FoundryLocalStreamingBackend(ChatSession session, Action<FinishReason>? observeFinal = null,
        Action<bool, ulong>? observeCancellation = null, Func<RequestOptions?>? requestOptions = null)
        : this(new NativeSession(session, observeFinal, observeCancellation), requestOptions) { }

    internal FoundryLocalStreamingBackend(IFoundryStreamingSession session,
        Func<RequestOptions?>? requestOptions = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.TurnCount != 0)
            throw new ArgumentException("The adapter requires an empty, exclusively owned session.", nameof(session));

        this.session = session;
        this.requestOptions = requestOptions;
        try
        {
            session.SetStreaming();
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    internal static FoundryMessageInput MapMessage(ChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var role = message.Role == ChatRole.System ? MessageRole.System :
            message.Role == ChatRole.User ? MessageRole.User :
            message.Role == ChatRole.Assistant ? MessageRole.Assistant :
            throw new NotSupportedException("Foundry Local accepts only system, user, and assistant messages.");

        if (message.Contents.Any(content => content is not TextContent))
            throw new NotSupportedException("Foundry Local text inference does not accept non-text input.");

        var text = string.Concat(message.Contents.Cast<TextContent>().Select(content => content.Text));
        if (string.IsNullOrWhiteSpace(text))
            throw new NotSupportedException("Foundry Local requires non-empty text messages.");

        return new FoundryMessageInput(role, text);
    }

    internal static void ValidateOptions(ChatOptions? options)
    {
        if (options is not null)
            throw new NotSupportedException("The selected Foundry Local session does not support these chat options.");
    }

    internal static void ValidateFinishReason(FinishReason reason)
    {
        if (reason != FinishReason.Stop)
            throw new InferenceFailedException();
    }

    internal static async Task ObserveCancellationAsync<T>(Task<T> terminal, Func<ulong> turnCount,
        Action<bool, ulong> observe) where T : IDisposable
    {
        bool canceled;
        try
        {
            using T result = await terminal.ConfigureAwait(false);
            canceled = false;
        }
        catch (OperationCanceledException) when (terminal.IsCanceled)
        {
            canceled = true;
        }
        observe(canceled, turnCount());
    }

    public async Task RunAsync(IEnumerable<ChatMessage> messages, ChatOptions? options,
        Func<ChatResponseUpdate, ValueTask> publish, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(publish);
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (running) throw new InferenceBusyException();
            running = true;
        }
        try
        {
            ValidateOptions(options);
            List<FoundryMessageInput> inputs = [];
            foreach (var message in messages)
            {
                cancellationToken.ThrowIfCancellationRequested();
                inputs.Add(MapMessage(message));
            }
            if (inputs.Count == 0)
                throw new NotSupportedException("Foundry Local requires at least one message.");
            cancellationToken.ThrowIfCancellationRequested();

            // IChatClient's entire request is authoritative. Only our private native
            // transcript is discarded, after the preceding response has fully cleaned up.
            ulong completedTurns = session.TurnCount;
            if (completedTurns != 0)
            {
                session.UndoTurns(completedTurns);
                if (session.TurnCount != 0) throw new InferenceFailedException();
            }
            cancellationToken.ThrowIfCancellationRequested();
            RequestOptions? perRequestOptions = requestOptions?.Invoke();
            ValidateFinishReason(await session.RunAsync(
                inputs, perRequestOptions, publish, cancellationToken).ConfigureAwait(false));
        }
        finally
        {
            lock (gate) running = false;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            if (running) throw new InferenceBusyException();
            disposed = true;
            session.Dispose();
        }
    }

    private sealed class NativeSession : IFoundryStreamingSession
    {
        private readonly ChatSession session;
        private readonly Action<FinishReason>? observeFinal;
        private readonly Action<bool, ulong>? observeCancellation;

        internal NativeSession(ChatSession session, Action<FinishReason>? observeFinal,
            Action<bool, ulong>? observeCancellation)
        {
            ArgumentNullException.ThrowIfNull(session);
            this.session = session;
            this.observeFinal = observeFinal;
            this.observeCancellation = observeCancellation;
        }

        public ulong TurnCount => session.TurnCount;
        public void SetStreaming() => session.SetStreaming(true);
        public void UndoTurns(ulong count) => session.UndoTurns(count);

        public async Task<FinishReason> RunAsync(IReadOnlyList<FoundryMessageInput> messages,
            RequestOptions? requestOptions, Func<ChatResponseUpdate, ValueTask> publish,
            CancellationToken cancellationToken)
        {
            using var request = new Request();
            foreach (var message in messages)
            {
                cancellationToken.ThrowIfCancellationRequested();
                request.AddItem(new MessageItem(message.Role, message.Text));
            }
            if (requestOptions is not null)
                request.SetOptions(requestOptions);

            await using var response = session.ProcessStreamingRequestAsync(request, cancellationToken);
            try
            {
                await foreach (var item in response.WithCancellation(cancellationToken).ConfigureAwait(false))
                {
                    using (item)
                    {
                        if (item is not TextItem text)
                            throw new NotSupportedException("Foundry Local returned an unsupported response item.");
                        if (text.Text.Length != 0)
                            await publish(new ChatResponseUpdate(ChatRole.Assistant, text.Text)).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (observeCancellation is not null)
            {
                await ObserveCancellationAsync(response.FinalResponse, () => session.TurnCount,
                    observeCancellation).ConfigureAwait(false);
                throw;
            }

            using var finalResponse = await response.FinalResponse.ConfigureAwait(false);
            observeFinal?.Invoke(finalResponse.FinishReason);
            return finalResponse.FinishReason;
        }

        public void Dispose() => session.Dispose();
    }
}
