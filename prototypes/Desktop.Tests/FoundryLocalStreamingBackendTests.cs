using Microsoft.AI.Foundry.Local;
using Microsoft.Extensions.AI;
using Xunit;

namespace Desktop.Tests;

public sealed class FoundryLocalStreamingBackendTests
{
    private static readonly ChatMessage[] First = [new(ChatRole.User, "synthetic first")];
    private static readonly FoundryMessageInput Reply = new(MessageRole.Assistant, "synthetic reply");

    [Fact]
    public async Task FullConversationIsAuthoritativeOnTheSecondRequest()
    {
        var session = new RetainingSession();
        using var backend = new FoundryLocalStreamingBackend(session);
        await backend.RunAsync(First, null, _ => ValueTask.CompletedTask, CancellationToken.None);
        ChatMessage[] conversation = [First[0], new(ChatRole.Assistant, Reply.Text),
            new(ChatRole.User, "synthetic second")];

        await backend.RunAsync(conversation, null, _ => ValueTask.CompletedTask, CancellationToken.None);

        Assert.Equal(conversation.Select(FoundryLocalStreamingBackend.MapMessage), session.Contexts[1]);
        Assert.Equal(1UL, session.TurnCount);
    }

    [Fact]
    public async Task GeneratedStreamingTextIsPublishedVerbatimWithoutSerializingTheTerminalResponse()
    {
        const string generated = """{"type":"tool_call","call_id":"synthetic-call","name":"unoffered_tool","arguments":{"note":7}}""";
        var session = new RetainingSession();
        session.Planned.Enqueue(new SessionCall { GeneratedText = generated });
        using var backend = new FoundryLocalStreamingBackend(session);
        List<ChatResponseUpdate> updates = [];

        await backend.RunAsync(First, null, update =>
        {
            updates.Add(update);
            return ValueTask.CompletedTask;
        }, CancellationToken.None);

        ChatResponseUpdate update = Assert.Single(updates);
        Assert.Equal(ChatRole.Assistant, update.Role);
        Assert.Equal(generated, update.Text);
        Assert.Equal(1UL, session.TurnCount);
    }

    [Fact]
    public void PopulatedSessionIsRejectedWithoutChangingOrDisposingIt()
    {
        var session = new RetainingSession();
        session.History.Add(new(MessageRole.User, "synthetic external history"));
        session.CompletedTurns = 1;

        Assert.Throws<ArgumentException>(() => new FoundryLocalStreamingBackend(session));

        Assert.Equal("synthetic external history", Assert.Single(session.History).Text);
        Assert.Equal(1UL, session.TurnCount);
        Assert.Empty(session.UndoCounts);
        Assert.False(session.StreamingEnabled);
        Assert.False(session.Disposed);
    }

    [Fact]
    public void AcceptedEmptySessionIsDisposedIfEnablingStreamingFails()
    {
        var session = new RetainingSession { StreamingFailure = new InvalidOperationException("synthetic failure") };

        Assert.Throws<InvalidOperationException>(() => new FoundryLocalStreamingBackend(session));

        Assert.True(session.Disposed);
    }

    [Fact]
    public async Task IndependentRequestDoesNotInheritThePreviousConversation()
    {
        var session = new RetainingSession();
        using var backend = new FoundryLocalStreamingBackend(session);
        await backend.RunAsync(First, null, _ => ValueTask.CompletedTask, CancellationToken.None);
        ChatMessage[] independent = [new(ChatRole.System, "synthetic system"), new(ChatRole.User, "synthetic new")];

        await backend.RunAsync(independent, null, _ => ValueTask.CompletedTask, CancellationToken.None);

        Assert.Equal(independent.Select(FoundryLocalStreamingBackend.MapMessage), session.Contexts[1]);
        Assert.Equal(new[] { 1UL }, session.UndoCounts);
    }

    [Fact]
    public async Task RequestOptionsAreAppliedPerCallRatherThanRetainedBySession()
    {
        RequestOptions initial = new()
        {
            AdditionalOptions = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["guidance_data"] = "initial"
            }
        };
        RequestOptions final = new()
        {
            AdditionalOptions = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["guidance_data"] = "final"
            }
        };
        Queue<RequestOptions?> options = new([initial, final]);
        var session = new RetainingSession();
        using var backend = new FoundryLocalStreamingBackend(session, () => options.Dequeue());

        await backend.RunAsync(First, null, _ => ValueTask.CompletedTask, CancellationToken.None);
        await backend.RunAsync(First, null, _ => ValueTask.CompletedTask, CancellationToken.None);

        Assert.Equal(new RequestOptions?[] { initial, final }, session.AppliedRequestOptions);
        Assert.Empty(options);
    }

    public static IEnumerable<object?[]> InvalidRequests()
    {
        yield return [Array.Empty<ChatMessage>(), null];
        yield return [First, new ChatOptions()];
        yield return [new ChatMessage[] { First[0], new(ChatRole.Tool, "synthetic unsupported") }, null];
        yield return [new ChatMessage[] { First[0], new(ChatRole.User, " ") }, null];
        yield return [new ChatMessage[] { First[0], new(ChatRole.User,
            [new DataContent(new byte[] { 1 }, "application/octet-stream")]) }, null];
    }

    [Theory]
    [MemberData(nameof(InvalidRequests))]
    public async Task EntireRequestIsValidatedBeforePrivateHistoryChanges(ChatMessage[] messages, ChatOptions? options)
    {
        var session = new RetainingSession();
        using var backend = new FoundryLocalStreamingBackend(session);
        await backend.RunAsync(First, null, _ => ValueTask.CompletedTask, CancellationToken.None);
        var history = session.History.ToArray();

        await Assert.ThrowsAsync<NotSupportedException>(() =>
            backend.RunAsync(messages, options, _ => ValueTask.CompletedTask, CancellationToken.None));

        Assert.Equal(history, session.History);
        Assert.Empty(session.UndoCounts);
        Assert.Single(session.Contexts);
    }

    [Fact]
    public async Task CancellationDuringEnumerationDoesNotClearPrivateHistory()
    {
        var session = new RetainingSession();
        using var backend = new FoundryLocalStreamingBackend(session);
        await backend.RunAsync(First, null, _ => ValueTask.CompletedTask, CancellationToken.None);
        using var cancellation = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            backend.RunAsync(CancelAfterMessage(cancellation), null, _ => ValueTask.CompletedTask, cancellation.Token));

        Assert.Empty(session.UndoCounts);
        Assert.Equal(1UL, session.TurnCount);
        Assert.Single(session.Contexts);
    }

    private static IEnumerable<ChatMessage> CancelAfterMessage(CancellationTokenSource cancellation)
    {
        yield return First[0];
        cancellation.Cancel();
    }

    [Fact]
    public async Task UndoFailureDoesNotSubmitARequestWithStaleHistory()
    {
        var session = new RetainingSession();
        using var backend = new FoundryLocalStreamingBackend(session);
        await backend.RunAsync(First, null, _ => ValueTask.CompletedTask, CancellationToken.None);
        session.UndoFailure = new InvalidOperationException("synthetic undo failure");
        var history = session.History.ToArray();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            backend.RunAsync(First, null, _ => ValueTask.CompletedTask, CancellationToken.None));

        Assert.Equal(history, session.History);
        Assert.Single(session.Contexts);
        session.UndoFailure = null;
        await backend.RunAsync(First, null, _ => ValueTask.CompletedTask, CancellationToken.None);
        Assert.Equal(First.Select(FoundryLocalStreamingBackend.MapMessage), session.Contexts[1]);
    }

    [Fact]
    public async Task IneffectiveUndoFailsClosed()
    {
        var session = new RetainingSession { IgnoreUndo = true };
        using var backend = new FoundryLocalStreamingBackend(session);
        await backend.RunAsync(First, null, _ => ValueTask.CompletedTask, CancellationToken.None);

        await Assert.ThrowsAsync<InferenceFailedException>(() =>
            backend.RunAsync(First, null, _ => ValueTask.CompletedTask, CancellationToken.None));

        Assert.Single(session.Contexts);
        Assert.Equal(1UL, session.TurnCount);
    }

    [Fact]
    public async Task LengthCommitIsClearedBeforeTheNextAuthoritativeRequest()
    {
        var session = new RetainingSession();
        session.Planned.Enqueue(new SessionCall { Reason = FinishReason.Length });
        using var backend = new FoundryLocalStreamingBackend(session);
        await Assert.ThrowsAsync<InferenceFailedException>(() =>
            backend.RunAsync(First, null, _ => ValueTask.CompletedTask, CancellationToken.None));
        Assert.Equal(1UL, session.TurnCount);

        await backend.RunAsync(First, null, _ => ValueTask.CompletedTask, CancellationToken.None);

        Assert.Equal(First.Select(FoundryLocalStreamingBackend.MapMessage), session.Contexts[1]);
        Assert.Equal(new[] { 1UL }, session.UndoCounts);
    }

    [Fact]
    public async Task PublicationFailureAfterNativeCommitDoesNotLeakIntoNextRequest()
    {
        var session = new RetainingSession();
        session.Planned.Enqueue(new SessionCall { CommitBeforePublish = true });
        using var backend = new FoundryLocalStreamingBackend(session);
        await Assert.ThrowsAsync<InvalidOperationException>(() => backend.RunAsync(First, null,
            _ => throw new InvalidOperationException("synthetic publication failure"), CancellationToken.None));
        Assert.Equal(1UL, session.TurnCount);

        await backend.RunAsync(First, null, _ => ValueTask.CompletedTask, CancellationToken.None);

        Assert.Equal(First.Select(FoundryLocalStreamingBackend.MapMessage), session.Contexts[1]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationKeepsBusyUntilCleanupThenUsesOnlyCallerHistory(bool committed)
    {
        var session = new RetainingSession();
        var call = new SessionCall(holdCleanup: true) { WaitForCancellation = true, CommitBeforePublish = committed };
        await using var client = new StreamingChatClient(new FoundryLocalStreamingBackend(session), TimeSpan.FromMinutes(1));
        await client.GetResponseAsync(First).WaitAsync(Limit);
        session.Planned.Enqueue(call);
        ChatMessage[] interrupted = [First[0], new(ChatRole.Assistant, Reply.Text),
            new(ChatRole.User, "synthetic interrupted")];
        using var cancellation = new CancellationTokenSource();
        var response = client.GetResponseAsync(interrupted, cancellationToken: cancellation.Token);
        await call.Entered.Task.WaitAsync(Limit);
        var idle = client.WhenIdleAsync();

        try
        {
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => response.WaitAsync(Limit));
            await call.Cleaning.Task.WaitAsync(Limit);
            await Assert.ThrowsAsync<InferenceBusyException>(() => client.GetResponseAsync(First));
            Assert.False(idle.IsCompleted);
            Assert.Equal(new[] { 1UL }, session.UndoCounts);
        }
        finally
        {
            call.Cleanup.TrySetResult();
        }
        await idle.WaitAsync(Limit);
        Assert.Equal(committed ? 1UL : 0UL, session.TurnCount);

        ChatMessage[] recovery = [First[0], new(ChatRole.Assistant, Reply.Text),
            new(ChatRole.User, "synthetic recovery")];
        await client.GetResponseAsync(recovery).WaitAsync(Limit);
        Assert.Equal(recovery.Select(FoundryLocalStreamingBackend.MapMessage), session.Contexts[2]);
    }

    [Fact]
    public async Task DeadlineDoesNotReleaseTheSessionBeforeCleanup()
    {
        var session = new RetainingSession();
        var call = new SessionCall(holdCleanup: true) { WaitForCancellation = true, CommitBeforePublish = true };
        session.Planned.Enqueue(call);
        using var deadline = new CancellationTokenSource();
        var deadlines = new Queue<CancellationTokenSource>(
            [deadline, new CancellationTokenSource(), new CancellationTokenSource()]);
        await using var client = new StreamingChatClient(new FoundryLocalStreamingBackend(session),
            TimeSpan.FromMinutes(1), () => deadlines.Dequeue());
        var response = client.GetResponseAsync(First);
        await call.Entered.Task.WaitAsync(Limit);
        var idle = client.WhenIdleAsync();

        try
        {
            deadline.Cancel();
            await Assert.ThrowsAsync<TimeoutException>(() => response.WaitAsync(Limit));
            await call.Cleaning.Task.WaitAsync(Limit);
            await Assert.ThrowsAsync<InferenceBusyException>(() => client.GetResponseAsync(First));
            Assert.Empty(session.UndoCounts);
        }
        finally
        {
            call.Cleanup.TrySetResult();
        }
        await idle.WaitAsync(Limit);

        await client.GetResponseAsync(First).WaitAsync(Limit);
        Assert.Equal(First.Select(FoundryLocalStreamingBackend.MapMessage), session.Contexts[1]);
    }

    [Fact]
    public async Task NativeFailureRetainsBusyThroughCleanupAndPreservesOnlyCommittedHistory()
    {
        var session = new RetainingSession();
        using var backend = new FoundryLocalStreamingBackend(session);
        await backend.RunAsync(First, null, _ => ValueTask.CompletedTask, CancellationToken.None);
        var call = new SessionCall(holdCleanup: true) { Failure = new InvalidOperationException("synthetic native failure") };
        session.Planned.Enqueue(call);
        var failed = backend.RunAsync(First, null, _ => ValueTask.CompletedTask, CancellationToken.None);
        await call.Cleaning.Task.WaitAsync(Limit);

        await Assert.ThrowsAsync<InferenceBusyException>(() =>
            backend.RunAsync(First, null, _ => ValueTask.CompletedTask, CancellationToken.None));
        Assert.Throws<InferenceBusyException>(backend.Dispose);
        Assert.Equal(new[] { 1UL }, session.UndoCounts);
        call.Cleanup.SetResult();
        await Assert.ThrowsAsync<InvalidOperationException>(() => failed.WaitAsync(Limit));
        Assert.Equal(0UL, session.TurnCount);

        await backend.RunAsync(First, null, _ => ValueTask.CompletedTask, CancellationToken.None);
        Assert.Equal(First.Select(FoundryLocalStreamingBackend.MapMessage), session.Contexts[2]);
    }

    [Fact]
    public async Task DisposedBackendRejectsRequestsWithoutTouchingTheSession()
    {
        var session = new RetainingSession();
        var backend = new FoundryLocalStreamingBackend(session);
        backend.Dispose();
        backend.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            backend.RunAsync(First, null, _ => ValueTask.CompletedTask, CancellationToken.None));

        Assert.True(session.Disposed);
        Assert.Empty(session.Contexts);
    }

    [Theory]
    [InlineData("System")]
    [InlineData("User")]
    [InlineData("Assistant")]
    public void MapsTextMessages(string roleName)
    {
        var role = roleName switch
        {
            "System" => ChatRole.System,
            "User" => ChatRole.User,
            _ => ChatRole.Assistant
        };
        var mapped = FoundryLocalStreamingBackend.MapMessage(new ChatMessage(role, "synthetic input"));

        Assert.Equal(roleName, mapped.Role.ToString());
        Assert.Equal("synthetic input", mapped.Text);
    }

    [Fact]
    public void RejectsToolMessagesRatherThanSilentlyDroppingThem()
    {
        var error = Assert.Throws<NotSupportedException>(() =>
            FoundryLocalStreamingBackend.MapMessage(new ChatMessage(ChatRole.Tool, "synthetic tool result")));

        Assert.Equal("Foundry Local accepts only system, user, and assistant messages.", error.Message);
    }

    [Fact]
    public void AcceptsOnlyDefaultChatOptions()
    {
        FoundryLocalStreamingBackend.ValidateOptions(null);
        Assert.Throws<NotSupportedException>(() => FoundryLocalStreamingBackend.ValidateOptions(new ChatOptions()));
    }

    [Fact]
    public void RejectsModelSubstitutionAndToolDefinitions()
    {
        Assert.Throws<NotSupportedException>(() => FoundryLocalStreamingBackend.ValidateOptions(
            new ChatOptions { ModelId = "different-model" }));
        Assert.Throws<NotSupportedException>(() => FoundryLocalStreamingBackend.ValidateOptions(
            new ChatOptions { Tools = [AIFunctionFactory.Create(() => "synthetic")] }));
    }

    [Fact]
    public void RejectsSamplingOptionsRatherThanIgnoringThem()
    {
        Assert.Throws<NotSupportedException>(() => FoundryLocalStreamingBackend.ValidateOptions(
            new ChatOptions { Temperature = 0.2f }));
    }

    [Fact]
    public void NormalStopIsAccepted()
    {
        FoundryLocalStreamingBackend.ValidateFinishReason(FinishReason.Stop);
    }

    [Theory]
    [InlineData(FinishReason.Length)]
    [InlineData(FinishReason.Error)]
    [InlineData(FinishReason.None)]
    [InlineData(FinishReason.ToolCalls)]
    [InlineData((FinishReason)999)]
    public void NonStopFinishReasonsDoNotReportCompletion(FinishReason reason)
    {
        Assert.Throws<InferenceFailedException>(() => FoundryLocalStreamingBackend.ValidateFinishReason(reason));
    }

    private sealed class RetainingSession : IFoundryStreamingSession
    {
        internal List<FoundryMessageInput> History { get; } = [];
        internal List<FoundryMessageInput[]> Contexts { get; } = [];
        internal List<ulong> UndoCounts { get; } = [];
        internal List<RequestOptions?> AppliedRequestOptions { get; } = [];
        internal Queue<SessionCall> Planned { get; } = [];
        internal ulong CompletedTurns { get; set; }
        internal bool StreamingEnabled { get; private set; }
        internal bool Disposed { get; private set; }
        internal bool IgnoreUndo { get; init; }
        internal InvalidOperationException? StreamingFailure { get; init; }
        internal InvalidOperationException? UndoFailure { get; set; }
        private bool running;
        public ulong TurnCount
        {
            get
            {
                Assert.False(running);
                return CompletedTurns;
            }
        }

        public void SetStreaming()
        {
            if (StreamingFailure is not null) throw StreamingFailure;
            StreamingEnabled = true;
        }

        public void UndoTurns(ulong count)
        {
            Assert.False(running);
            Assert.Equal(TurnCount, count);
            UndoCounts.Add(count);
            if (UndoFailure is not null) throw UndoFailure;
            if (IgnoreUndo) return;
            History.Clear();
            CompletedTurns = 0;
        }

        public async Task<FinishReason> RunAsync(IReadOnlyList<FoundryMessageInput> messages,
            RequestOptions? requestOptions, Func<ChatResponseUpdate, ValueTask> publish,
            CancellationToken cancellationToken)
        {
            Assert.False(running);
            running = true;
            AppliedRequestOptions.Add(requestOptions);
            var call = Planned.Count == 0 ? new SessionCall() : Planned.Dequeue();
            Contexts.Add([.. History, .. messages]);
            call.Entered.SetResult();
            try
            {
                if (call.CommitBeforePublish) Commit(messages);
                await publish(new ChatResponseUpdate(ChatRole.Assistant, call.GeneratedText));
                if (call.WaitForCancellation) await call.Never.Task.WaitAsync(cancellationToken);
                if (call.Failure is not null) throw call.Failure;
                if (!call.CommitBeforePublish) Commit(messages);
                return call.Reason;
            }
            finally
            {
                call.Cleaning.SetResult();
                await call.Cleanup.Task;
                running = false;
            }
        }

        private void Commit(IReadOnlyList<FoundryMessageInput> messages)
        {
            History.AddRange(messages);
            History.Add(Reply);
            CompletedTurns++;
        }

        public void Dispose()
        {
            Assert.False(running);
            Disposed = true;
        }
    }

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    private sealed class SessionCall
    {
        internal SessionCall(bool holdCleanup = false)
        {
            if (!holdCleanup) Cleanup.SetResult();
        }

        internal bool CommitBeforePublish { get; init; }
        internal bool WaitForCancellation { get; init; }
        internal InvalidOperationException? Failure { get; init; }
        internal FinishReason Reason { get; init; } = FinishReason.Stop;
        internal string GeneratedText { get; init; } = Reply.Text;
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Cleaning { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Cleanup { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Never { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
