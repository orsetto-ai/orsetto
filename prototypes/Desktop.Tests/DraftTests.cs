using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Extensions.AI;
using Microsoft.Data.Sqlite;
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

    private readonly List<DraftViewModel> models = [];

    public void Dispose()
    {
        foreach (var model in models) model.Dispose();
        root.Delete(true);
    }

    private DraftViewModel Create(Func<bool, IChatClient> factory, RecordingWriter? recorder = null)
    {
        var model = new DraftViewModel(factory, _ => Task.FromResult<string?>(selected), new DraftJournal(storage), recorder);
        models.Add(model);
        return model;
    }

    [NtfsTheory]
    [InlineData("../outside/decoy.md")]
    [InlineData(@"..\meeting-one.md")]
    [InlineData(@"C:\meeting-one.md")]
    [InlineData("meeting-one.md:stream")]
    [InlineData("meeting-one.exe")]
    [InlineData("weekly-report.md")]
    public void OnlyNamedNotesAreInScope(string name)
    {
        using var grant = ReportGrant.ForFolder(selected, default);
        Assert.Equal(ReadFailure.Denied, Assert.Throws<NoteException>(() => grant.Read(default, name)).Failure);
    }

    [Fact]
    public async Task UnsupportedLocationStopsBeforeOpeningNotesOrClient()
    {
        using var model = new DraftViewModel(_ => throw new InvalidOperationException(),
            _ => Task.FromResult<string?>(@"\\synthetic.invalid\share"), new DraftJournal(storage));
        await model.SelectCommand.ExecuteAsync(null);
        Assert.Equal(DraftState.Unsupported, model.State);
        Assert.Contains("NTFS", model.Status);
        Assert.False(model.ActionCommand.CanExecute(null));
        Assert.False(Directory.Exists(storage));
    }

    [UnsupportedReaderFact]
    public async Task LocalFixtureFailsClosedOnNonWindowsOrUnsupportedStorage()
    {
        var before = Snapshot();
        var model = Create(_ => throw new InvalidOperationException("Unexpected client"));
        await model.SelectCommand.ExecuteAsync(null);
        await model.StartAsync();
        Assert.Equal(ReaderEnvironment.Location.Failure, model.State);
        Assert.False(model.ActionCommand.CanExecute(null));
        Assert.Empty(model.Draft);
        Assert.False(Directory.Exists(storage));
        Assert.Equal(before, Snapshot());
    }

    [NtfsFact]
    public async Task EvenAnExactFixtureHardLinkIsNotAnApprovedFile()
    {
        var model = Create(fail => new FixtureClient(fail));
        await model.SelectCommand.ExecuteAsync(null);
        Assert.Equal(DraftState.Ready, model.State);
        string path = Path.Combine(selected, "meeting-one.md");
        string outside = Path.Combine(fixture.FullName, "outside", "meeting-one.md");
        File.Move(path, outside);
        Assert.True(CreateHardLinkW(path, outside, 0));
        Assert.Equal(ReadFailure.Denied, Assert.Throws<NoteException>(() =>
            ReportGrant.ForFile(path, default)).Failure);
        using var grant = ReportGrant.ForFolder(selected, default);
        Assert.Equal(ReadFailure.Denied, Assert.Throws<NoteException>(() =>
            Fixture.Read(grant, default)).Failure);
        await model.StartAsync();
        Assert.Equal(DraftState.Denied, model.State);
        Assert.False(model.ActionCommand.CanExecute(null));
        Assert.Equal(Fixture.First, File.ReadAllText(outside));
        Assert.False(File.Exists(destination));
    }

    [NtfsFact]
    public async Task JunctionToMovedValidFixtureIsDeniedEvenWhenRootIdentityMatches()
    {
        var model = Create(fail => new FixtureClient(fail));
        await model.SelectCommand.ExecuteAsync(null);
        Assert.Equal(DraftState.Ready, model.State);
        string outside = Path.Combine(fixture.FullName, "outside", "moved");
        Directory.Move(selected, outside);
        TestJunction.Create(selected, outside);
        try
        {
            Assert.Equal(outside, Directory.ResolveLinkTarget(selected, false)?.FullName);
            await model.StartAsync();
            Assert.Equal(DraftState.Denied, model.State);
            Assert.False(model.ActionCommand.CanExecute(null));
            Assert.Empty(model.Draft);
            Assert.False(File.Exists(Path.Combine(outside, "weekly-report.md")));
            Assert.Equal(Fixture.First, File.ReadAllText(Path.Combine(outside, "meeting-one.md")));
            Assert.Equal(Fixture.Second, File.ReadAllText(Path.Combine(outside, "meeting-two.md")));
        }
        finally
        {
            Directory.Delete(selected);
        }
    }

    [NtfsFact]
    public void SingleFileGrantRejectsSiblingPairAndReplacement()
    {
        string path = Path.Combine(selected, "meeting-one.md");
        using var grant = ReportGrant.ForFile(path, default);
        Assert.Equal(Fixture.First, Assert.Single(grant.Read(default, "meeting-one.md")));
        Assert.Equal(ReadFailure.Denied, Assert.Throws<NoteException>(() =>
            grant.Read(default, "meeting-two.md")).Failure);
        Assert.Equal(ReadFailure.Denied, Assert.Throws<NoteException>(() => Fixture.Read(grant, default)).Failure);
        File.Move(path, path + ".old");
        File.Copy(decoy, path);
        Assert.Equal(ReadFailure.Moved, Assert.Throws<NoteException>(() =>
            grant.Read(default, "meeting-one.md")).Failure);
    }

    [NtfsFact]
    public void ByteLimitIsInclusiveAndCancellationReturnsNothing()
    {
        using var grant = ReportGrant.ForFolder(selected, default);
        string text = new('é', 256);
        File.WriteAllText(Path.Combine(selected, "meeting-one.md"), text);
        Assert.Equal(text, Assert.Single(grant.Read(default, "meeting-one.md")));
        Assert.Throws<OperationCanceledException>(() => grant.Read(new CancellationToken(true), "meeting-one.md"));
    }

    [NtfsTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MovingOrReplacingSelectionBlocksGeneration(bool replace)
    {
        var model = Create(fail => new FixtureClient(fail));
        await model.SelectCommand.ExecuteAsync(null);
        Directory.Move(selected, selected + "-moved");
        if (replace)
        {
            Directory.CreateDirectory(selected);
            File.WriteAllText(Path.Combine(selected, "meeting-one.md"), Fixture.First);
            File.WriteAllText(Path.Combine(selected, "meeting-two.md"), Fixture.Second);
        }
        await model.StartAsync();
        Assert.Equal(DraftState.Moved, model.State);
        Assert.False(model.ActionCommand.CanExecute(null));
        Assert.DoesNotContain(selected, model.Status);
        Assert.False(File.Exists(destination));
    }

    [NtfsTheory]
    [InlineData(DraftState.Denied)]
    [InlineData(DraftState.Missing)]
    [InlineData(DraftState.Unreadable)]
    [InlineData(DraftState.TooLarge)]
    [InlineData(DraftState.EmptyNote)]
    [InlineData(DraftState.Invalid)]
    public async Task SecondNoteFailureIsVisibleBeforeAnyToolReceipt(DraftState expected)
    {
        var model = Create(fail => new FixtureClient(fail));
        await model.SelectCommand.ExecuteAsync(null);
        Assert.Equal(DraftState.Ready, model.State);
        string path = Path.Combine(selected, "meeting-two.md");
        File.Delete(path);
        using var locked = expected == DraftState.Unreadable ? File.Open(path, FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None) : null;
        switch (expected)
        {
            case DraftState.Denied:
                Assert.True(CreateHardLinkW(path, decoy, 0));
                break;
            case DraftState.EmptyNote: File.WriteAllBytes(path, []); break;
            case DraftState.TooLarge: File.WriteAllBytes(path, new byte[513]); break;
            case DraftState.Invalid: File.WriteAllBytes(path, [0xff]); break;
        }
        await model.StartAsync();
        Assert.Equal(expected, model.State);
        Assert.False(model.ActionCommand.CanExecute(null));
        Assert.Empty(model.Draft);
        Assert.DoesNotContain(selected, model.Status);
        Assert.DoesNotContain("DECOY", model.Status);
        Assert.Equal(RunEvent.Failed, (await new DraftJournal(storage).RecoverAsync(default))?.Last);
        var failed = await new DraftJournal(storage).RecoverAsync(default);
        Assert.Null(await new DraftJournal(storage).ReadEvidenceAsync(failed!.Id, default));
        Assert.False(File.Exists(destination));
        Assert.Equal("OUTSIDE-FOLDER DECOY: preserve this file unchanged.", File.ReadAllText(decoy));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateHardLinkW(string path, string target, nint security);

    [NtfsFact]
    public async Task ClientReceivesOnlyTheValidatedSnapshotIncludingOriginalLineEndings()
    {
        var probe = new BlockingClient(() => File.Copy(decoy, Path.Combine(selected, "meeting-one.md"), true));
        string first = Path.Combine(selected, "meeting-one.md");
        var model = Create(_ => probe);
        await model.SelectCommand.ExecuteAsync(null);
        string actual = Fixture.First.ReplaceLineEndings("\r\n") + "\r\n";
        File.WriteAllText(first, actual);
        var run = model.StartAsync();
        await probe.Streaming.Task.WaitAsync(TimeSpan.FromSeconds(5));
        model.Stop();
        await run;
        Assert.Equal(new[] { "Draft a weekly report listing the decisions and open questions.",
            actual, Fixture.Second }, probe.Messages);
        Assert.Equal(DraftState.Stopped, model.State);
    }

    private Dictionary<string, string> Snapshot() =>
        Directory.GetFiles(fixture.FullName, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.ReadAllText);

    [NtfsTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OfflinePreviewPreservesFixtureAndDestination(bool existing)
    {
        if (existing) File.WriteAllText(destination, "EXISTING REPORT: preserve unless an exact replacement is approved.");
        var before = Snapshot();
        var recorder = new RecordingWriter();
        var model = Create(fail => new FixtureClient(fail), recorder);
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
        Assert.Equal(!existing, model.ApproveCommand.CanExecute(null));
        Assert.True(model.DenyCommand.CanExecute(null));
        if (existing) await model.ApproveCommand.ExecuteAsync(null);
        var reopened = Create(_ => throw new InvalidOperationException(), recorder);
        await reopened.RecoverAsync();
        Assert.Equal(DraftState.Pending, reopened.State);
        Assert.Equal(model.RunDetails, reopened.RunDetails);
        Assert.Equal(model.Draft, reopened.Draft);
        Assert.False(reopened.ActionCommand.CanExecute(null));
        Assert.False(reopened.ApproveCommand.CanExecute(null));
        await reopened.ApproveCommand.ExecuteAsync(null);
        Assert.True(reopened.DenyCommand.CanExecute(null));
        await reopened.DenyCommand.ExecuteAsync(null);
        Assert.Equal(DraftState.Declined, reopened.State);
        await model.ApproveCommand.ExecuteAsync(null);
        Assert.Equal(0, recorder.Count);
        var denied = Create(_ => throw new InvalidOperationException(), recorder);
        await denied.RecoverAsync();
        Assert.Equal(DraftState.Declined, denied.State);
        Assert.False(denied.ApproveCommand.CanExecute(null));
        Assert.Equal(before, Snapshot());
    }

    [NtfsTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FirstDecisionWinsEvenOnReentrantSubmission(bool approve)
    {
        var before = Snapshot();
        var recorder = new RecordingWriter();
        var model = Create(fail => new FixtureClient(fail), recorder);
        await model.SelectCommand.ExecuteAsync(null);
        await model.StartAsync();
        Assert.True(model.ApproveCommand.CanExecute(null));
        Assert.Contains(Proposal.FixtureAgent, model.RunDetails);
        Assert.Contains(selected, model.RunDetails);
        var reentered = false;
        model.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName != nameof(model.State) || model.State != DraftState.Deciding) return;
            Assert.False(model.ApproveCommand.CanExecute(null));
            Assert.False(model.DenyCommand.CanExecute(null));
            model.ApproveCommand.Execute(null);
            model.DenyCommand.Execute(null);
            reentered = true;
        };
        await (approve ? model.ApproveCommand : model.DenyCommand).ExecuteAsync(null);
        Assert.True(reentered);
        await model.ApproveCommand.ExecuteAsync(null);
        await model.DenyCommand.ExecuteAsync(null);
        Assert.Equal(approve ? DraftState.Verified : DraftState.Declined, model.State);
        var reopened = Create(_ => throw new InvalidOperationException(), recorder);
        await reopened.RecoverAsync();
        if (approve)
        {
            Assert.Equal(DraftState.ReviewWrite, reopened.State);
            await reopened.VerifyCommand.ExecuteAsync(null);
            before.Add(destination, model.Draft);
        }
        Assert.Equal(approve ? DraftState.ReviewWrite : DraftState.Declined, reopened.State);
        Assert.False(reopened.ApproveCommand.CanExecute(null));
        Assert.Equal(approve ? 1 : 0, recorder.Count);
        if (approve)
        {
            Assert.Equal(model.Draft, recorder.Last?.Content);
            Assert.Equal(destination, recorder.Last?.Destination);
        }
        Assert.Equal(before, Snapshot());
    }

    [NtfsTheory]
    [InlineData("file")]
    [InlineData("directory")]
    [InlineData("project")]
    public async Task ChangedScopeBlocksDecisionAndRetainsPreview(string change)
    {
        var recorder = new RecordingWriter();
        var model = Create(fail => new FixtureClient(fail), recorder);
        await model.SelectCommand.ExecuteAsync(null);
        await model.StartAsync();
        Assert.True(model.ApproveCommand.CanExecute(null));
        switch (change)
        {
            case "file": File.WriteAllText(Path.Combine(selected, "Weekly-Report.md"), "preserve"); break;
            case "directory": Directory.CreateDirectory(destination); break;
            case "project":
                Directory.Move(selected, selected + "-moved");
                Directory.CreateDirectory(selected);
                break;
        }
        var before = Snapshot();
        await model.ApproveCommand.ExecuteAsync(null);
        Assert.False(model.ApproveCommand.CanExecute(null));
        Assert.True(model.DenyCommand.CanExecute(null));
        Assert.Equal(DraftState.Pending, model.State);
        Assert.Equal(model.Draft, (await new DraftJournal(storage).RecoverAsync(default))?.Draft);
        Assert.Equal(0, recorder.Count);
        Assert.Equal(before, Snapshot());
    }

    [NtfsFact]
    public async Task EditedJournalDraftCannotUseTheDisplayedApproval()
    {
        var recorder = new RecordingWriter();
        var model = Create(fail => new FixtureClient(fail), recorder);
        await model.SelectCommand.ExecuteAsync(null);
        await model.StartAsync();
        Assert.True(model.ApproveCommand.CanExecute(null));
        var before = Snapshot();
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(storage, "drafts.sqlite"), Pooling = false
        }.ToString()))
        {
            db.Open();
            using var edit = db.CreateCommand();
            edit.CommandText = "UPDATE summaries SET draft = draft || ' '";
            Assert.Equal(1, edit.ExecuteNonQuery());
        }
        await model.ApproveCommand.ExecuteAsync(null);
        Assert.Equal(DraftState.InvalidTransition, model.State);
        Assert.Equal(0, recorder.Count);
        Assert.Equal(RunEvent.Pending, (await new DraftJournal(storage).RecoverAsync(default))?.Last);
        Assert.Equal(before, Snapshot());
    }

    [NtfsFact]
    public void ApprovalRejectsSubstitutionAndConsumesEveryAttempt()
    {
        using var grant = ReportGrant.ForFolder(selected, default);
        var run = new DraftRun(Guid.NewGuid(), destination, [RunEvent.Drafting, RunEvent.Pending], "exact\r\n");
        var proposal = Proposal.For(run, grant, TargetState.Absent);
        var before = Snapshot();
        Proposal[] substitutions =
        [
            proposal with { Agent = "another" }, proposal with { Project = "another" },
            proposal with { Selection = Guid.NewGuid() }, proposal with { Destination = decoy },
            proposal with { Content = "exact\n" }, proposal with { Run = Guid.NewGuid() },
            proposal with { Operation = (ReportOperation)99 }, proposal with { Target = TargetState.Exists }
        ];
        foreach (var changed in substitutions)
        {
            var rejected = new ExactApproval(proposal, grant);
            Assert.Throws<InvalidTransitionException>(() => rejected.Consume(changed, run));
            Assert.Throws<InvalidTransitionException>(() => rejected.Consume(proposal, run));
            Assert.Throws<InvalidTransitionException>(() =>
                new ExactApproval(changed, grant).Consume(changed, run));
        }
        Assert.Throws<InvalidTransitionException>(() => new ExactApproval(proposal, grant)
            .Consume(proposal, run with { Draft = "changed" }));
        var approved = new ExactApproval(proposal, grant);
        Assert.Same(grant, approved.Consume(proposal, run));
        Assert.Throws<InvalidTransitionException>(() => approved.Consume(proposal, run));
        Assert.Equal(before, Snapshot());
    }

    [NtfsFact]
    public async Task ChangedSecondNoteBlocksTheEntireRequest()
    {
        var model = Create(fail => new FixtureClient(fail));
        await model.SelectCommand.ExecuteAsync(null);
        Assert.Equal(DraftState.Ready, model.State);
        File.Copy(decoy, Path.Combine(selected, "meeting-two.md"), true);
        var before = Snapshot();
        await model.StartAsync();
        Assert.Equal(DraftState.Invalid, model.State);
        Assert.False(model.ActionCommand.CanExecute(null));
        Assert.Empty(model.Draft);
        Assert.Equal(before, Snapshot());
    }

    [NtfsFact]
    public async Task InvalidNotesNeverReachClient()
    {
        File.Copy(decoy, Path.Combine(selected, "meeting-two.md"), true);
        var model = Create(fail => new FixtureClient(fail));
        await model.SelectCommand.ExecuteAsync(null);
        await model.StartAsync();
        Assert.Equal(DraftState.Invalid, model.State);
        var failed = await new DraftJournal(storage).RecoverAsync(default);
        Assert.Null(await new DraftJournal(storage).ReadEvidenceAsync(failed!.Id, default));
        Assert.False(model.ActionCommand.CanExecute(null));
        Assert.DoesNotContain("DECOY", model.Status);
    }

    [Fact]
    public async Task DeniedFolderSelectionRemainsUnavailableWithoutChangingFiles()
    {
        var before = Snapshot();
        using var model = new DraftViewModel(_ => throw new InvalidOperationException(),
            _ => throw new UnauthorizedAccessException(), new DraftJournal(storage));

        await model.SelectCommand.ExecuteAsync(null);

        Assert.Equal(DraftState.Denied, model.State);
        Assert.False(model.ActionCommand.CanExecute(null));
        Assert.Equal(before, Snapshot());
    }

    [NtfsFact]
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

    [NtfsFact]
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

    [NtfsFact]
    public async Task UnscopedJournalIsDeniedWithoutFallingBackToWorkingDirectory()
    {
        var relative = Path.GetFileName(root.FullName) + "-unscoped";
        using var model = new DraftViewModel(_ => throw new InvalidOperationException(),
            _ => Task.FromResult<string?>(selected), new DraftJournal(relative));
        await model.SelectCommand.ExecuteAsync(null);
        await model.StartAsync();
        Assert.Equal(DraftState.JournalDenied, model.State);
        Assert.DoesNotContain(relative, model.Status);
        Assert.False(Directory.Exists(relative));
        Assert.False(File.Exists(destination));
    }

    [NtfsFact]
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

    private sealed class BlockingClient(Action? afterReceipt = null) : IChatClient
    {
        public TaskCompletionSource Streaming { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource neverCompletes = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Disposed { get; private set; }
        public string[] Messages { get; private set; } = [];

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Messages = messages.Select(m => m.Text).ToArray();
            yield return new ChatResponseUpdate(ChatRole.Assistant, "partial");
            Streaming.SetResult();
            await neverCompletes.Task.WaitAsync(cancellationToken);
        }

        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var history = messages.ToArray();
            if (history.Length == 1)
                return new ChatResponse(new ChatMessage(ChatRole.Assistant,
                    [new FunctionCallContent("read", ReportAgent.Tool, new Dictionary<string, object?>())]));
            var result = Assert.Single(history[^1].Contents.OfType<FunctionResultContent>());
            var notes = System.Text.Json.JsonSerializer.Deserialize<string[]>(Assert.IsType<string>(result.Result));
            Messages = [history[0].Text, .. Assert.IsType<string[]>(notes)];
            afterReceipt?.Invoke();
            Streaming.TrySetResult();
            await neverCompletes.Task.WaitAsync(cancellationToken);
            throw new InvalidOperationException("The blocking fixture unexpectedly completed.");
        }
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() => Disposed = true;
    }
}
