using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Xunit;

namespace Desktop.Tests;

public sealed class DraftTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    private readonly string selected;
    private readonly string destination;
    private readonly string decoy;

    public DraftTests()
    {
        selected = root.CreateSubdirectory("selected").FullName;
        destination = Path.Combine(selected, "weekly-report.md");
        decoy = Path.Combine(root.CreateSubdirectory("outside").FullName, "decoy.md");
        File.WriteAllText(decoy, "OUTSIDE-FOLDER DECOY: preserve this file unchanged.");
        File.WriteAllText(Path.Combine(selected, "meeting-one.md"), Fixture.First);
        File.WriteAllText(Path.Combine(selected, "meeting-two.md"), Fixture.Second);
    }

    public void Dispose() => root.Delete(true);

    private DraftViewModel Create(Func<bool, IChatClient> factory) =>
        new(factory, _ => Task.FromResult<string?>(selected));

    private Dictionary<string, string> Snapshot() =>
        Directory.GetFiles(root.FullName, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.ReadAllText);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OfflinePreviewPreservesFixtureAndDestination(bool existing)
    {
        if (existing) File.WriteAllText(destination, "EXISTING REPORT: preserve unless an exact replacement is approved.");
        var before = Snapshot();
        var model = Create(fail => new FixtureClient(fail));
        Assert.False(model.ActionCommand.CanExecute(null));
        await model.SelectCommand.ExecuteAsync(null);
        Assert.Equal(DraftState.Ready, model.State);
        await model.StartAsync();
        Assert.Equal(DraftState.Complete, model.State);
        Assert.Equal("""
            Decisions
            The team decided to publish the guide on Friday.
            The team decided to postpone the demo until Monday.

            Open questions
            Open question: Who will review the guide?
            Open question: Is a rehearsal needed?
            """.ReplaceLineEndings("\n"), model.Draft);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task InvalidNotesNeverReachClient()
    {
        File.Copy(decoy, Path.Combine(selected, "meeting-two.md"), true);
        var model = Create(_ => throw new InvalidOperationException());
        await model.SelectCommand.ExecuteAsync(null);
        Assert.Equal(DraftState.Invalid, model.State);
        Assert.False(model.ActionCommand.CanExecute(null));
        Assert.DoesNotContain("DECOY", model.Status);
    }

    [Fact]
    public async Task DeniedFolderSelectionRemainsUnavailableWithoutChangingFiles()
    {
        var before = Snapshot();
        var model = new DraftViewModel(_ => throw new InvalidOperationException(),
            _ => throw new UnauthorizedAccessException());

        await model.SelectCommand.ExecuteAsync(null);

        Assert.Equal(DraftState.Invalid, model.State);
        Assert.False(model.ActionCommand.CanExecute(null));
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task StopDiscardsPartialStreamAndAllowsFreshRunAfterFailure()
    {
        var before = Snapshot();
        var probe = new BlockingClient();
        int calls = 0;
        var model = Create(fail => Interlocked.Increment(ref calls) == 1 ? probe : new FixtureClient(fail));
        await model.SelectCommand.ExecuteAsync(null);
        var run = model.ActionCommand.ExecuteAsync(null);
        await probe.Streaming.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(DraftState.Waiting, model.State);
        Assert.False(model.SelectCommand.CanExecute(null));
        Assert.True(model.ActionCommand.CanExecute(null));
        await model.StartAsync();
        Assert.Equal(1, calls);
        await model.ActionCommand.ExecuteAsync(null);
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(probe.Disposed);
        Assert.Equal(DraftState.Stopped, model.State);
        Assert.Empty(model.Draft);
        model.SimulateFailure = true;
        await model.StartAsync();
        Assert.Equal(DraftState.Failed, model.State);
        Assert.Empty(model.Draft);
        Assert.DoesNotContain(selected, model.Status);
        model.SimulateFailure = false;
        await model.StartAsync();
        Assert.Equal(DraftState.Complete, model.State);
        Assert.DoesNotContain("partial", model.Draft);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public void PrototypeDoesNotReferenceNetworkAssemblies()
    {
        Assert.DoesNotContain(typeof(App).Assembly.GetReferencedAssemblies(),
            assembly => assembly.Name?.StartsWith("System.Net", StringComparison.Ordinal) == true);
    }

    private sealed class BlockingClient : IChatClient
    {
        public TaskCompletionSource Streaming { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource neverCompletes = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Disposed { get; private set; }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, "partial");
            Streaming.SetResult();
            await neverCompletes.Task.WaitAsync(cancellationToken);
        }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() => Disposed = true;
    }
}
