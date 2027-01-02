using Microsoft.Extensions.AI;
using Xunit;

namespace Desktop.Tests;

public sealed class StreamingViewModelTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task SendPreservesOrderedTextAndRejectsReentry()
    {
        var backend = new GatedBackend();
        using var model = new StreamingViewModel(new StreamingChatClient(backend, TimeSpan.FromMinutes(1)));
        model.Prompt = " ";
        Assert.False(model.SendCommand.CanExecute(null));
        model.Prompt = "sample";
        Assert.True(model.SendCommand.CanExecute(null));
        var partial = WaitForPartial(model);
        var run = model.SendCommand.ExecuteAsync(null);
        try
        {
            await partial.WaitAsync(Limit);
            Assert.Equal("one ", model.Response);
            Assert.False(model.SendCommand.CanExecute(null));
            Assert.True(model.StopCommand.CanExecute(null));
            await model.SendCommand.ExecuteAsync(null).WaitAsync(Limit);
            Assert.False(model.SendCommand.CanExecute(null));
            Assert.Equal(1, backend.Calls);
        }
        finally { backend.Release.TrySetResult(); }
        await run.WaitAsync(Limit);
        Assert.Equal("one \n二", model.Response);
        Assert.Equal(StreamState.Completed, model.State);
        Assert.False(model.StopCommand.CanExecute(null));
        Assert.True(model.SendCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(true, true, null, "LateFailure")]
    [InlineData(false, true, null, "LateFailure")]
    [InlineData(true, false, ScriptedStreamingBackend.ModelName, "LateUnavailable")]
    [InlineData(false, false, "synthetic diagnostic", "LateUnavailableUnknown")]
    [InlineData(true, false, null, "Available")]
    public async Task InterruptionFinishesBeforeCleanupAndLateFailureCannotReplaceIt(
        bool timeout, bool fail, string? missingModel, string expectedNotice)
    {
        var backend = new GatedBackend { Fail = fail, MissingModel = missingModel };
        var deadline = new CancellationTokenSource();
        using var client = new StreamingChatClient(backend, TimeSpan.FromMinutes(1), () => deadline);
        using var model = new StreamingViewModel(client);
        var statuses = new List<string>();
        var available = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(model.Status)) statuses.Add(model.Status);
            if (change.PropertyName == nameof(model.Availability) && !model.BackendBusy &&
                model.Availability.Length != 0) available.TrySetResult();
        };
        var partial = WaitForPartial(model);
        var run = model.SendCommand.ExecuteAsync(null);
        try
        {
            await partial.WaitAsync(Limit);
            if (timeout) deadline.Cancel();
            else
            {
                model.StopCommand.Execute(null);
                Assert.False(model.StopCommand.CanExecute(null));
                model.StopCommand.Execute(null);
            }
            await run.WaitAsync(Limit);
            Assert.Equal(timeout ? StreamState.TimedOut : StreamState.Cancelled, model.State);
            Assert.Equal("one ", model.Response);
            Assert.True(model.BackendBusy);
            Assert.Equal(StreamingViewModel.Text("Cleaning"), model.Availability);
            Assert.False(model.StopCommand.CanExecute(null));
            Assert.False(model.SendCommand.CanExecute(null));
            await model.SendCommand.ExecuteAsync(null).WaitAsync(Limit);
            Assert.Equal(1, backend.Calls);
        }
        finally { backend.Release.TrySetResult(); }

        await available.Task.WaitAsync(Limit);
        Assert.Equal(StreamingViewModel.Text(expectedNotice, ScriptedStreamingBackend.ModelName), model.Availability);
        Assert.DoesNotContain("synthetic diagnostic", model.Availability);
        Assert.Null(client.TakeFailure());
        Assert.False(model.BackendBusy);
        Assert.True(model.SendCommand.CanExecute(null));
        Assert.Equal("one ", model.Response);
        var terminal = StreamingViewModel.Text(timeout ? "TimedOutPartial" : "CancelledPartial");
        Assert.Equal(terminal, model.Status);
        string[] keys = timeout ? ["Starting", "Receiving", "TimedOutPartial"]
            : ["Starting", "Receiving", "Stopping", "CancelledPartial"];
        Assert.Equal(keys.Select(key => StreamingViewModel.Text(key)), statuses);
    }

    [Fact]
    public async Task CloseDoesNotWaitForProducerOrPublishAnotherStatus()
    {
        var backend = new GatedBackend();
        using var client = new StreamingChatClient(backend, TimeSpan.FromMinutes(1));
        using var model = new StreamingViewModel(client);
        var partial = WaitForPartial(model);
        var run = model.SendCommand.ExecuteAsync(null);
        try
        {
            await partial.WaitAsync(Limit);
            model.Dispose();
            await run.WaitAsync(Limit);
            Assert.False(model.StopCommand.CanExecute(null));
            Assert.False(model.SendCommand.CanExecute(null));
            Assert.False(client.WhenIdleAsync().IsCompleted);
        }
        finally { backend.Release.TrySetResult(); }
        await client.WhenIdleAsync().WaitAsync(Limit);
        Assert.Equal("one ", model.Response);
        Assert.Equal(StreamState.Receiving, model.State);
    }

    [Fact]
    public async Task UnavailableScenarioNamesOnlyTheSyntheticModel()
    {
        using var model = new StreamingViewModel(
            new StreamingChatClient(new ScriptedStreamingBackend(), TimeSpan.FromMinutes(1)))
        {
            ScenarioIndex = (int)StreamingScenario.Unavailable,
            Prompt = "sample not for status"
        };
        await model.SendCommand.ExecuteAsync(null).WaitAsync(Limit);
        Assert.Equal(StreamState.Unavailable, model.State);
        Assert.Empty(model.Availability);
        Assert.Contains(ScriptedStreamingBackend.ModelName, model.Status);
        Assert.DoesNotContain(model.Prompt, model.Status);
        Assert.False(model.SendCommand.CanExecute(null));
        model.ScenarioIndex = (int)StreamingScenario.Complete;
        Assert.True(model.SendCommand.CanExecute(null));
    }

    [Fact]
    public async Task FailurePreservesPartialWithoutPublishingDiagnostics()
    {
        var backend = new GatedBackend { Fail = true };
        backend.Release.SetResult();
        using var model = new StreamingViewModel(new StreamingChatClient(backend, TimeSpan.FromMinutes(1)));
        await model.SendCommand.ExecuteAsync(null).WaitAsync(Limit);
        Assert.Equal(StreamState.Failed, model.State);
        Assert.Empty(model.Availability);
        Assert.Equal("one ", model.Response);
        Assert.Equal(StreamingViewModel.Text("FailedPartial"), model.Status);
        Assert.DoesNotContain("synthetic diagnostic", model.Status);
        Assert.True(model.SendCommand.CanExecute(null));
    }

    private static Task WaitForPartial(StreamingViewModel model)
    {
        var partial = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        model.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(model.Status) && model.State == StreamState.Receiving)
                partial.TrySetResult();
        };
        return partial.Task;
    }

    private sealed class GatedBackend : IStreamingBackend
    {
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Calls { get; private set; }
        internal bool Fail { get; init; }
        internal string? MissingModel { get; init; }

        public async Task RunAsync(IEnumerable<ChatMessage> messages, ChatOptions? options,
            Func<ChatResponseUpdate, ValueTask> publish, CancellationToken cancellationToken)
        {
            Calls++;
            await publish(new ChatResponseUpdate(ChatRole.Assistant, "one "));
            await Release.Task; // Intentionally ignores cancellation until the test releases cleanup.
            if (Fail) throw new InvalidOperationException("synthetic diagnostic");
            if (MissingModel is not null) throw new ModelUnavailableException(MissingModel);
            if (cancellationToken.IsCancellationRequested) return;
            await publish(new ChatResponseUpdate(ChatRole.Assistant, "\n二"));
        }

        public void Dispose() { }
    }
}
