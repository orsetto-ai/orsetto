using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Xunit;

namespace Desktop.Tests;

public sealed class DraftTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateDirectory(Path.GetFullPath(Guid.NewGuid().ToString("N")));
    private readonly DirectoryInfo fixture;
    private readonly string storage;
    private readonly string selected;
    private readonly string destination;
    private readonly string decoy;

    public DraftTests()
    {
        storage = Path.Combine(root.FullName, "journal");
        fixture = root.CreateSubdirectory("fixture");
        selected = fixture.CreateSubdirectory("selected").FullName;
        destination = Path.Combine(selected, "weekly-report.md");
        decoy = Path.Combine(fixture.CreateSubdirectory("outside").FullName, "decoy.md");
        File.WriteAllText(decoy, "OUTSIDE-FOLDER DECOY: preserve this file unchanged.");
        File.WriteAllText(Path.Combine(selected, "meeting-one.md"), Fixture.First);
        File.WriteAllText(Path.Combine(selected, "meeting-two.md"), Fixture.Second);
    }

    public void Dispose() => root.Delete(true);

    private DraftViewModel Create(Func<bool, IChatClient> factory) =>
        new(factory, _ => Task.FromResult<string?>(selected), new DraftJournal(storage));

    private Dictionary<string, string> Snapshot() =>
        Directory.GetFiles(fixture.FullName, "*", SearchOption.AllDirectories)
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
        Assert.Equal(DraftState.Pending, model.State);
        Assert.Contains(destination, model.RunDetails);
        Assert.Equal("""
            Decisions
            The team decided to publish the guide on Friday.
            The team decided to postpone the demo until Monday.

            Open questions
            Open question: Who will review the guide?
            Open question: Is a rehearsal needed?
            """.ReplaceLineEndings("\n"), model.Draft);
        var reopened = Create(_ => throw new InvalidOperationException());
        await reopened.RecoverAsync();
        Assert.Equal(DraftState.Pending, reopened.State);
        Assert.Equal(model.RunDetails, reopened.RunDetails);
        Assert.Equal(model.Draft, reopened.Draft);
        Assert.False(reopened.ActionCommand.CanExecute(null));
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
            _ => throw new UnauthorizedAccessException(), new DraftJournal(storage));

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
        Assert.Equal(RunEvent.Stopped, (await new DraftJournal(storage).RecoverAsync(default))!.Last);
        var reopened = Create(_ => throw new InvalidOperationException());
        await reopened.RecoverAsync();
        Assert.Equal(DraftState.Stopped, reopened.State);
        Assert.False(reopened.ActionCommand.CanExecute(null));
        Assert.Empty(model.Draft);
        model.SimulateFailure = true;
        await model.StartAsync();
        Assert.Equal(DraftState.Failed, model.State);
        Assert.Equal(RunEvent.Failed, (await new DraftJournal(storage).RecoverAsync(default))!.Last);
        Assert.Empty(model.Draft);
        Assert.DoesNotContain(selected, model.Status);
        model.SimulateFailure = false;
        await model.StartAsync();
        Assert.Equal(DraftState.Pending, model.State);
        Assert.DoesNotContain("partial", model.Draft);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task StaleRunFailsVisiblyWithoutChangingNewerRun()
    {
        var probe = new BlockingClient();
        var model = Create(_ => probe);
        await model.SelectCommand.ExecuteAsync(null);
        var worker = model.StartAsync();
        await probe.Streaming.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var journal = new DraftJournal(storage);
        var newer = await journal.BeginAsync(destination, default);
        await journal.FinishAsync(newer.Id, RunEvent.Pending, "independent draft", default);
        model.Stop();
        await worker;
        Assert.Equal(DraftState.InvalidTransition, model.State);
        Assert.DoesNotContain(storage, model.Status);
        Assert.Empty(model.Draft);
        var recovered = await journal.RecoverAsync(default);
        Assert.Equal(newer.Id, recovered!.Id);
        Assert.Equal("independent draft", recovered.Draft);
    }

    [Fact]
    public async Task UnscopedJournalIsDeniedWithoutFallingBackToWorkingDirectory()
    {
        var relative = Path.GetFileName(root.FullName) + "-unscoped";
        var model = new DraftViewModel(_ => throw new InvalidOperationException(),
            _ => Task.FromResult<string?>(selected), new DraftJournal(relative));
        await model.SelectCommand.ExecuteAsync(null);
        await model.StartAsync();
        Assert.Equal(DraftState.JournalDenied, model.State);
        Assert.DoesNotContain(relative, model.Status);
        Assert.False(Directory.Exists(relative));
        Assert.False(File.Exists(destination));
    }

    [Fact]
    public async Task UnavailableJournalBlocksGenerationAndDoesNotExposeStoragePath()
    {
        File.WriteAllText(storage, "not a directory");
        var before = Snapshot();
        var model = Create(_ => throw new InvalidOperationException());
        await model.SelectCommand.ExecuteAsync(null);
        await model.StartAsync();
        Assert.Equal(DraftState.JournalFailed, model.State);
        Assert.DoesNotContain(storage, model.Status);
        Assert.Empty(model.Draft);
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
