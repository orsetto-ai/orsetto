using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Desktop;
using Microsoft.AI.Foundry.Local;
using Microsoft.Extensions.AI;
using Xunit;

namespace Desktop.Tests;

public sealed class TrainedProofTests
{
    [Fact]
    public async Task CachedPathRejectsUncachedModelsBeforeRequestingPath()
    {
        int paths = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TrainedProof.VerifyCachedPathAsync(() => Task.FromResult(false), () =>
            {
                paths++;
                return Task.FromResult("synthetic");
            }, "synthetic"));
        Assert.Equal(0, paths);
    }

    [Fact]
    public async Task CachedPathRequiresTheExpectedDirectory()
    {
        string expected = Path.Combine(Path.GetTempPath(), "synthetic-model");
        string other = Path.Combine(Path.GetTempPath(), "other-model");
        await TrainedProof.VerifyCachedPathAsync(
            () => Task.FromResult(true), () => Task.FromResult(expected), expected);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TrainedProof.VerifyCachedPathAsync(
                () => Task.FromResult(true), () => Task.FromResult(other), expected));
    }

    [Fact]
    public async Task CleanupRunsAfterFailureAndPreservesBothErrors()
    {
        InvalidOperationException operationFailure = new("synthetic operation");
        IOException cleanupFailure = new("synthetic cleanup");
        int cleanups = 0;
        AggregateException failure = await Assert.ThrowsAsync<AggregateException>(() =>
            TrainedProof.CompleteWithCleanupAsync(Task.FromException(operationFailure), () =>
            {
                cleanups++;
                return Task.FromException(cleanupFailure);
            }));

        Assert.Equal(1, cleanups);
        Assert.Contains(operationFailure, failure.InnerExceptions);
        Assert.Contains(cleanupFailure, failure.InnerExceptions);
    }

    [Fact]
    public async Task CleanupPreservesSingleFailureAndCancellation()
    {
        InvalidOperationException operationFailure = new("synthetic");
        Exception failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TrainedProof.CompleteWithCleanupAsync(Task.FromException(operationFailure), () => Task.CompletedTask));
        Assert.Same(operationFailure, failure);
        using CancellationTokenSource canceled = new();
        canceled.Cancel();
        int cleanups = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            TrainedProof.CompleteWithCleanupAsync(Task.FromCanceled(canceled.Token), () =>
            {
                cleanups++;
                return Task.CompletedTask;
            }));
        Assert.Equal(1, cleanups);
    }

    [Fact]
    public async Task NamedClientRejectsMissingBeforeCreationOrDispatch()
    {
        List<string> lookups = [];
        int creations = 0;
        CountingBackend backend = new();
        const string missing = "synthetic-missing";

        ModelUnavailableException failure = await Assert.ThrowsAsync<ModelUnavailableException>(() =>
            TrainedProof.CreateNamedClientAsync<object, StreamingChatClient>(
                missing, name =>
                {
                    lookups.Add(name);
                    return Task.FromResult<object?>(null);
                }, model =>
                {
                    creations++;
                    return Task.FromResult(new StreamingChatClient(backend, TimeSpan.FromSeconds(5)));
                }));

        Assert.Equal([missing], lookups);
        Assert.Equal(missing, failure.ModelName);
        Assert.DoesNotContain(missing, failure.Message);
        Assert.Equal(0, creations);
        Assert.Equal(0, backend.Calls);
        Assert.False(backend.Disposed);
    }

    [Fact]
    public async Task NamedClientUsesResolvedModelAndOwnsItsBackend()
    {
        object selected = new();
        CountingBackend backend = new();
        List<string> lookups = [];
        int creations = 0;

        await using (StreamingChatClient client = await TrainedProof.CreateNamedClientAsync(
            "synthetic-selected", name =>
            {
                lookups.Add(name);
                return Task.FromResult<object?>(selected);
            }, model =>
            {
                Assert.Same(selected, model);
                creations++;
                return Task.FromResult(new StreamingChatClient(backend, TimeSpan.FromSeconds(5)));
            }))
        {
            await foreach (ChatResponseUpdate _ in client.GetStreamingResponseAsync(
                [new ChatMessage(ChatRole.User, "synthetic")])) { }
            await client.WhenIdleAsync();
        }

        Assert.Equal(["synthetic-selected"], lookups);
        Assert.Equal(1, creations);
        Assert.Equal(1, backend.Calls);
        Assert.True(backend.Disposed);
    }

    [Fact]
    public async Task NamedClientDoesNotSubstituteOnResolutionOrCreationFailure()
    {
        int creations = 0;
        int lookups = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TrainedProof.CreateNamedClientAsync<object, StreamingChatClient>(
                "synthetic", _ =>
                {
                    lookups++;
                    return Task.FromException<object?>(new InvalidOperationException());
                }, _ =>
                {
                    creations++;
                    throw new InvalidOperationException();
                }));
        Assert.Equal(1, lookups);
        Assert.Equal(0, creations);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TrainedProof.CreateNamedClientAsync<object, StreamingChatClient>(
                "synthetic", _ =>
                {
                    lookups++;
                    return Task.FromResult<object?>(new object());
                }, _ =>
                {
                    creations++;
                    throw new InvalidOperationException();
                }));
        Assert.Equal(2, lookups);
        Assert.Equal(1, creations);
    }

    [Fact]
    public void SyntheticAssetsMustMatchSizeDigestAndExactFileSet()
    {
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            byte[] data = Encoding.UTF8.GetBytes("synthetic");
            string path = Path.Combine(directory, "fixture");
            File.WriteAllBytes(path, data);
            (string, long, string)[] manifest = [("fixture", data.Length, Convert.ToHexStringLower(SHA256.HashData(data)))];
            TrainedProof.ValidateAssets(directory, manifest);
            File.WriteAllText(path, "different");
            Assert.Throws<InvalidOperationException>(() => TrainedProof.ValidateAssets(directory, manifest));
            File.WriteAllBytes(path, data);
            File.WriteAllText(Path.Combine(directory, "extra"), "synthetic");
            Assert.Throws<InvalidOperationException>(() => TrainedProof.ValidateAssets(directory, manifest));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void OrderedNonemptyUpdatesAndOneStopAreAccepted()
    {
        TrainedProof.TurnEvidence evidence = new();
        ChatResponseUpdate first = new(ChatRole.Assistant, "a");
        ChatResponseUpdate second = new(ChatRole.Assistant, "b");
        evidence.ObservePublication(first);
        evidence.ObservePublication(second);
        evidence.ObserveUpdate(first, 1);
        evidence.ObserveUpdate(second, 2);
        evidence.ObserveFinal(FinishReason.Stop);

        evidence.ValidateCompleted();

        Assert.Equal(2, evidence.Updates);
        Assert.Equal(1, evidence.Terminals);
    }

    [Theory]
    [InlineData(0, FinishReason.Stop)]
    [InlineData(2, FinishReason.Stop)]
    [InlineData(1, FinishReason.Length)]
    [InlineData(1, FinishReason.Error)]
    public void MissingDuplicateOrNonStopTerminalCannotSucceed(int terminals, FinishReason reason)
    {
        TrainedProof.TurnEvidence evidence = new();
        ChatResponseUpdate update = new(ChatRole.Assistant, "synthetic");
        evidence.ObservePublication(update);
        evidence.ObserveUpdate(update, 1);
        for (int index = 0; index < terminals; index++) evidence.ObserveFinal(reason);

        Assert.Throws<InvalidOperationException>(evidence.ValidateCompleted);
    }

    [Fact]
    public void TerminalWithoutTextCannotSucceed()
    {
        TrainedProof.TurnEvidence evidence = new();
        evidence.ObserveFinal(FinishReason.Stop);

        Assert.Throws<InvalidOperationException>(evidence.ValidateCompleted);
    }

    [Fact]
    public void OutOfOrderUpdatesCannotSucceed()
    {
        TrainedProof.TurnEvidence evidence = new();
        ChatResponseUpdate first = new(ChatRole.Assistant, "a");
        ChatResponseUpdate second = new(ChatRole.Assistant, "b");
        evidence.ObservePublication(first);
        evidence.ObservePublication(second);

        Assert.Throws<InvalidOperationException>(() => evidence.ObserveUpdate(second, 1));
    }

    [Fact]
    public void UndeliveredPublicationCannotSucceed()
    {
        TrainedProof.TurnEvidence evidence = new();
        ChatResponseUpdate first = new(ChatRole.Assistant, "a");
        ChatResponseUpdate second = new(ChatRole.Assistant, "b");
        evidence.ObservePublication(first);
        evidence.ObservePublication(second);
        evidence.ObserveUpdate(first, 1);
        evidence.ObserveFinal(FinishReason.Stop);

        Assert.Throws<InvalidOperationException>(evidence.ValidateCompleted);
    }

    [Fact]
    public async Task ExceptionAfterObservedStopCannotSucceed()
    {
        TrainedProof.TurnEvidence evidence = new();
        await using StreamingChatClient client = new(new FailingBackend(evidence), TimeSpan.FromSeconds(5));

        await Assert.ThrowsAsync<InferenceFailedException>(() => TrainedProof.CompleteTurn(
            client, evidence, [new ChatMessage(ChatRole.User, "synthetic")], Stopwatch.StartNew()));
    }

    [Fact]
    public async Task CancellationAfterObservedStopCannotSucceed()
    {
        using CancellationTokenSource caller = new();
        TrainedProof.TurnEvidence evidence = new();
        await using StreamingChatClient client = new(new FailingBackend(evidence, caller.Cancel), TimeSpan.FromSeconds(5));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TrainedProof.CompleteTurn(
            client, evidence, [new ChatMessage(ChatRole.User, "synthetic")], Stopwatch.StartNew(), caller.Token));
    }

    [Fact]
    public async Task TimeoutAfterObservedStopCannotSucceed()
    {
        CancellationTokenSource deadline = new();
        TrainedProof.TurnEvidence evidence = new();
        await using StreamingChatClient client = new(
            new FailingBackend(evidence, deadline.Cancel), TimeSpan.FromSeconds(5), () => deadline);

        await Assert.ThrowsAsync<TimeoutException>(() => TrainedProof.CompleteTurn(
            client, evidence, [new ChatMessage(ChatRole.User, "synthetic")], Stopwatch.StartNew()));
    }

    [Theory]
    [InlineData(true, 0, true)]
    [InlineData(false, 0, false)]
    [InlineData(true, 1, false)]
    public void CancellationEvidenceRequiresCanceledTerminalAndNoCommittedTurn(
        bool canceled, ulong turns, bool accepted)
    {
        TrainedProof.TurnEvidence evidence = new();
        ChatResponseUpdate update = new(ChatRole.Assistant, "synthetic");
        evidence.ObservePublication(update);
        evidence.ObserveUpdate(update, 1);
        evidence.ObserveCancellation(canceled, turns);
        if (accepted)
            evidence.ValidateCanceled();
        else
            Assert.Throws<InvalidOperationException>(evidence.ValidateCanceled);
    }

    [Fact]
    public void MissingOrDuplicateCancellationObservationCannotSucceed()
    {
        TrainedProof.TurnEvidence evidence = new();
        ChatResponseUpdate update = new(ChatRole.Assistant, "synthetic");
        evidence.ObservePublication(update);
        evidence.ObserveUpdate(update, 1);
        Assert.Throws<InvalidOperationException>(evidence.ValidateCanceled);
        evidence.ObserveCancellation(true, 0);
        evidence.ObserveCancellation(true, 0);
        Assert.Throws<InvalidOperationException>(evidence.ValidateCanceled);
    }

    [Fact]
    public async Task TerminalObservationDistinguishesCancellationCompletionAndFailure()
    {
        List<(bool Canceled, ulong Turns)> observed = [];
        void Record(bool canceled, ulong turns) => observed.Add((canceled, turns));
        using CancellationTokenSource canceled = new();
        canceled.Cancel();
        await FoundryLocalStreamingBackend.ObserveCancellationAsync(
            Task.FromCanceled<CancellationTokenSource>(canceled.Token), () => 0, Record);
        DisposableEvidence completed = new();
        await FoundryLocalStreamingBackend.ObserveCancellationAsync(Task.FromResult(completed), () => 1, Record);
        Assert.True(completed.Disposed);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FoundryLocalStreamingBackend.ObserveCancellationAsync(
                Task.FromException<CancellationTokenSource>(new InvalidOperationException("synthetic")), () => 0, Record));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            FoundryLocalStreamingBackend.ObserveCancellationAsync(
                Task.FromException<CancellationTokenSource>(new OperationCanceledException("synthetic")), () => 0, Record));
        Assert.Equal([(true, 0UL), (false, 1UL)], observed);
    }

    private sealed class DisposableEvidence : IDisposable
    {
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    private sealed class CountingBackend : IStreamingBackend
    {
        public int Calls { get; private set; }
        public bool Disposed { get; private set; }

        public async Task RunAsync(IEnumerable<ChatMessage> messages, ChatOptions? options,
            Func<ChatResponseUpdate, ValueTask> publish, CancellationToken cancellationToken)
        {
            Calls++;
            await publish(new ChatResponseUpdate(ChatRole.Assistant, "synthetic"));
        }

        public void Dispose() => Disposed = true;
    }

    private sealed class FailingBackend(TrainedProof.TurnEvidence evidence, Action? stop = null) : IStreamingBackend
    {
        public async Task RunAsync(IEnumerable<ChatMessage> messages, ChatOptions? options,
            Func<ChatResponseUpdate, ValueTask> publish, CancellationToken cancellationToken)
        {
            ChatResponseUpdate update = new(ChatRole.Assistant, "synthetic");
            evidence.ObservePublication(update);
            await publish(update);
            evidence.ObserveFinal(FinishReason.Stop);
            stop?.Invoke();
            throw new InvalidOperationException("synthetic");
        }

        public void Dispose() { }
    }
}
