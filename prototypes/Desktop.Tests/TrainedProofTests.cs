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
