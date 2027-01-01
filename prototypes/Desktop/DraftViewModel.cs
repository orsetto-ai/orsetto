using System.Resources;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.AI;

namespace Desktop;

public enum DraftState
{
    Empty, Checking, Invalid, Ready, Waiting, Stopped, Failed, Pending, Interrupted,
    JournalDenied, JournalFailed, InvalidTransition, Recovering,
    Denied, Missing, Unreadable, EmptyNote, TooLarge, Moved, Unsupported,
    Deciding, Declined, SimulationEnded, ReviewWrite, Verified, Acknowledging, ClosedUnresolved
}

internal enum ReportComparison { NotChecked, Match, Mismatch, Unavailable }

public sealed class DraftViewModel : ObservableObject, IDisposable
{
    private static readonly ResourceManager Resources = new("Desktop.Messages", typeof(DraftViewModel).Assembly);
    private readonly Func<bool, IChatClient> createClient;
    private readonly DraftJournal journal;
    private readonly RecordingWriter recorder;
    private Proposal? preview;
    private int deciding;
    private bool disposed;
    private string? destination;
    private ReportGrant? grant;
    private DraftRun? run;
    private CancellationTokenSource? pending;
    private DraftState state;
    private ReportComparison comparison;
    private bool simulateFailure;
    private string draft = "";

    internal DraftViewModel(Func<bool, IChatClient> createClient, Func<string, Task<string?>> pickFolder,
        DraftJournal journal, RecordingWriter? recorder = null)
    {
        this.journal = journal;
        this.recorder = recorder ?? new RecordingWriter();
        ApproveCommand = new AsyncRelayCommand(() => DecideAsync(true), () => CanApprove);
        DenyCommand = new AsyncRelayCommand(() => DecideAsync(false), () => CanDeny);
        VerifyCommand = new AsyncRelayCommand(() => VerifyAsync(pickFolder), () => !disposed && ShowVerify);
        AcknowledgeUnresolvedCommand = new AsyncRelayCommand(AcknowledgeUnresolvedAsync, () => CanAcknowledge);
        this.createClient = createClient;
        SelectCommand = new AsyncRelayCommand(() => SelectAsync(pickFolder), () => CanConfigure);
        ActionCommand = new AsyncRelayCommand(ToggleAsync, () => destination is not null &&
            State is DraftState.Ready or DraftState.Waiting or DraftState.Stopped or DraftState.Failed,
            AsyncRelayCommandOptions.AllowConcurrentExecutions);
    }

    public AsyncRelayCommand ActionCommand { get; }
    public AsyncRelayCommand SelectCommand { get; }
    /// <summary>Approve a single create of the exact proposal.</summary>
    public AsyncRelayCommand ApproveCommand { get; }
    /// <summary>Obtain a fresh selection for read-only reconciliation.</summary>
    public AsyncRelayCommand VerifyCommand { get; }
    public string VerifyLabel => this["Verify"];
    public bool ShowVerify => State == DraftState.ReviewWrite;
    /// <summary>Close the uncertain attempt without verifying or changing the report.</summary>
    public AsyncRelayCommand AcknowledgeUnresolvedCommand { get; }
    /// <summary>Explicit acknowledgment for the displayed run only.</summary>
    public string AcknowledgeUnresolvedLabel => this["AcknowledgeUnresolved"];
    /// <summary>Explains the consequence of closing review without a receipt.</summary>
    public string UnresolvedWarning => this["UnresolvedWarning"];
    /// <summary>Only an open intent can be closed without verification.</summary>
    public bool CanAcknowledge => !disposed && ShowVerify && run?.Last == RunEvent.WriteIntent;
    /// <summary>Decline the pending request without accessing its destination.</summary>
    public AsyncRelayCommand DenyCommand { get; }
    public string ApproveLabel => this["Approve"];
    public string DenyLabel => this["Deny"];
    public bool ShowDecision => State is DraftState.Pending or DraftState.Deciding;
    private bool CanDeny => !disposed && State == DraftState.Pending && run?.Last == RunEvent.Pending;
    private bool CanApprove => CanDeny && preview?.Target == TargetState.Absent && grant is not null;
    private string this[string key] => Resources.GetString(key) ?? throw new MissingManifestResourceException(key);
    public string Title => this["Title"];
    public string Instructions => this["Instructions"];
    public string SelectLabel => this["Select"];
    public string SimulateLabel => this["Simulate"];
    public string PreviewLabel => this["Preview"];
    public string Status => this[State switch
    {
        DraftState.Stopped when destination is null => "RecoveredStopped",
        DraftState.Failed when destination is null => "RecoveredFailed",
        DraftState.Pending when preview is null => "RecoveredPending",
        DraftState.Pending when preview?.Target == TargetState.Exists => "TargetExists",
        DraftState.Pending when preview?.Target == TargetState.Unverified => "Unverified",
        DraftState.ReviewWrite when comparison == ReportComparison.Match => "ComparisonMatch",
        DraftState.ReviewWrite when comparison == ReportComparison.Mismatch => "ComparisonMismatch",
        DraftState.ReviewWrite when comparison == ReportComparison.Unavailable => "ComparisonUnavailable",
        _ => State.ToString()
    }];
    public string RunDetails => run is null ? "" : string.Format(this["RunDetails"], run.Id, run.Destination,
        Proposal.FixtureAgent, Path.GetDirectoryName(run.Destination));
    public bool CanConfigure => !disposed && run?.Last != RunEvent.WriteIntent &&
        State is not (DraftState.Waiting or DraftState.Checking
        or DraftState.Recovering or DraftState.Deciding or DraftState.Acknowledging);
    public string ActionLabel => this[State switch
    {
        DraftState.Waiting => "Stop",
        DraftState.Stopped or DraftState.Failed => "Restart",
        _ => "Start"
    }];

    public DraftState State
    {
        get => state;
        private set
        {
            if (!SetProperty(ref state, value)) return;
            OnPropertyChanged(nameof(Status));
            OnPropertyChanged(nameof(RunDetails));
            OnPropertyChanged(nameof(CanConfigure));
            OnPropertyChanged(nameof(ActionLabel));
            OnPropertyChanged(nameof(ShowDecision));
            OnPropertyChanged(nameof(ShowVerify));
            OnPropertyChanged(nameof(CanAcknowledge));
            VerifyCommand.NotifyCanExecuteChanged();
            AcknowledgeUnresolvedCommand.NotifyCanExecuteChanged();
            ApproveCommand.NotifyCanExecuteChanged();
            DenyCommand.NotifyCanExecuteChanged();
            ActionCommand.NotifyCanExecuteChanged();
            SelectCommand.NotifyCanExecuteChanged();
        }
    }

    internal async Task RecoverAsync()
    {
        if (State != DraftState.Empty || pending is not null) return;
        using var source = new CancellationTokenSource();
        pending = source;
        State = DraftState.Recovering;
        try
        {
            run = await journal.RecoverAsync(source.Token);
            Draft = run?.Draft ?? "";
            State = run?.Last switch
            {
                null => DraftState.Empty,
                RunEvent.Pending => DraftState.Pending,
                RunEvent.Declined => DraftState.Declined,
                RunEvent.SimulationEnded => DraftState.SimulationEnded,
                RunEvent.WriteIntent or RunEvent.Verified => DraftState.ReviewWrite,
                RunEvent.ClosedUnresolved => DraftState.ClosedUnresolved,
                RunEvent.Stopped => DraftState.Stopped,
                RunEvent.Failed => DraftState.Failed,
                _ => DraftState.Interrupted
            };
        }
        catch (OperationCanceledException)
        {
            State = DraftState.Empty;
        }
        catch (Exception ex) when (ex is JournalException or InvalidTransitionException or UnauthorizedAccessException)
        {
            State = JournalError(ex);
        }
        finally
        {
            pending = null;
        }
    }

    private async Task VerifyAsync(Func<string, Task<string?>> pickFolder)
    {
        if (!ShowVerify || disposed || pending is not null || run is not { } current) return;
        using var source = new CancellationTokenSource();
        pending = source;
        comparison = ReportComparison.NotChecked;
        State = DraftState.Checking;
        try
        {
            var folder = await pickFolder(VerifyLabel);
            if (folder is null) return;
            using var selection = await Task.Run(() => ReportGrant.ForFolder(folder, source.Token), source.Token);
            await journal.CompareReportAsync(current, selection, source.Token);
            comparison = ReportComparison.Match;
        }
        catch (OperationCanceledException) { comparison = ReportComparison.NotChecked; }
        catch (NoteException ex) when (ex.Failure is ReadFailure.Invalid or ReadFailure.Missing or ReadFailure.Moved)
        {
            comparison = ReportComparison.Mismatch;
        }
        catch (Exception ex) when (ex is NoteException or InvalidTransitionException or JournalException
            or UnauthorizedAccessException or IOException or NotSupportedException)
        {
            comparison = ReportComparison.Unavailable;
        }

        finally
        {
            pending = null;
            State = DraftState.ReviewWrite;
        }
    }

    private async Task AcknowledgeUnresolvedAsync()
    {
        if (!CanAcknowledge || pending is not null || run is not { } current) return;
        using var source = new CancellationTokenSource();
        pending = source;
        State = DraftState.Acknowledging;
        DraftState result;
        try
        {
            run = await journal.AcknowledgeUnresolvedAsync(current, source.Token);
            result = DraftState.ClosedUnresolved;
        }
        catch (OperationCanceledException)
        {
            result = DraftState.ReviewWrite;
        }
        catch (Exception ex) when (ex is JournalException or InvalidTransitionException or UnauthorizedAccessException)
        {
            result = JournalError(ex);
        }
        finally
        {
            pending = null;
        }
        State = result;
    }

    private static DraftState JournalError(Exception ex) => ex switch
    {
        UnauthorizedAccessException => DraftState.JournalDenied,
        InvalidTransitionException => DraftState.InvalidTransition,
        _ => DraftState.JournalFailed
    };

    private async Task SelectAsync(Func<string, Task<string?>> pickFolder)
    {
        if (!CanConfigure) return;
        var previous = State;
        using var source = new CancellationTokenSource();
        pending = source;
        State = DraftState.Checking;
        DraftState result;
        try
        {
            var folder = await pickFolder(SelectLabel);
            source.Token.ThrowIfCancellationRequested();
            result = previous;
            if (folder is not null)
            {
                var candidate = await Task.Run(() => ReportGrant.ForFolder(folder, source.Token), source.Token);
                try
                {
                    await Task.Run(() => Fixture.Request(candidate, source.Token), source.Token);
                    source.Token.ThrowIfCancellationRequested();
                    ClearGrant();
                    grant = candidate;
                    destination = candidate.Destination;
                    result = DraftState.Ready;
                }
                finally
                {
                    if (grant != candidate) candidate.Dispose();
                }
            }
        }
        catch (OperationCanceledException)
        {
            result = previous;
        }
        catch (NoteException ex)
        {
            result = ReadError(ex);
        }
        catch (IOException)
        {
            result = DraftState.Unreadable;
        }
        catch (UnauthorizedAccessException)
        {
            result = DraftState.Denied;
        }
        catch (NotSupportedException)
        {
            result = DraftState.Unsupported;
        }
        finally
        {
            pending = null;
        }
        if (IsReadError(result)) ClearGrant();
        if (IsReadError(result) || result == DraftState.Ready)
        {
            run = null;
            Draft = "";
        }
        State = result;
    }

    public bool SimulateFailure
    {
        get => simulateFailure;
        set
        {
            if (CanConfigure) SetProperty(ref simulateFailure, value);
        }
    }

    public string Draft
    {
        get => draft;
        private set => SetProperty(ref draft, value);
    }

    // The same focused button remains available to cancel while awaiting the worker.
    private Task ToggleAsync()
    {
        if (pending is null) return StartAsync();
        if (State == DraftState.Waiting) Stop();
        return Task.CompletedTask;
    }

    public void Stop() => pending?.Cancel();

    private static DraftState ReadError(NoteException error) => error.Failure switch
    {
        ReadFailure.Denied => DraftState.Denied,
        ReadFailure.Missing => DraftState.Missing,
        ReadFailure.Unreadable => DraftState.Unreadable,
        ReadFailure.EmptyNote => DraftState.EmptyNote,
        ReadFailure.TooLarge => DraftState.TooLarge,
        ReadFailure.Moved => DraftState.Moved,
        ReadFailure.Unsupported => DraftState.Unsupported,
        _ => DraftState.Invalid
    };

    internal static bool IsReadError(DraftState value) => value is DraftState.Invalid or DraftState.Denied
        or DraftState.Missing or DraftState.Unreadable or DraftState.EmptyNote or DraftState.TooLarge
        or DraftState.Moved or DraftState.Unsupported;

    private void ClearGrant()
    {
        preview = null;
        grant?.Dispose();
        grant = null;
        destination = null;
    }

    /// <summary>Cancel pending work and release the in-memory picker grant.</summary>
    public void Dispose()
    {
        disposed = true;
        Stop();
        ClearGrant();
    }

    private async Task DecideAsync(bool approve)
    {
        if (Interlocked.CompareExchange(ref deciding, 1, 0) != 0) return;
        try
        {
            if (pending is not null || !CanDeny || run is not { } current || (approve && !CanApprove)) return;
            using var source = new CancellationTokenSource();
            pending = source;
            State = DraftState.Deciding;
            DraftState result;
            try
            {
                ExactApproval? approval = null;
                if (approve)
                {
                    if (preview is null || grant is null || preview.Content != Draft)
                        throw new InvalidTransitionException();
                    approval = new ExactApproval(preview, grant);
                }
                run = await journal.DecideAsync(current, approval, recorder, source.Token);
                comparison = ReportComparison.NotChecked;
                result = run.Last switch
                {
                    RunEvent.Verified => DraftState.Verified,
                    RunEvent.Declined => DraftState.Declined,
                    _ => DraftState.ReviewWrite
                };
            }
            catch (Exception ex) when (ex is NoteException or TargetExistsException or OperationCanceledException)
            {
                if (preview is not null)
                    preview = preview with { Target = ex is TargetExistsException ? TargetState.Exists : TargetState.Unverified };
                result = DraftState.Pending;
            }
            catch (Exception ex) when (ex is JournalException or InvalidTransitionException or UnauthorizedAccessException)
            {
                result = JournalError(ex);
            }
            finally
            {
                pending = null;
                grant?.Dispose();
                grant = null;
                destination = null;
            }
            State = result;
        }
        finally
        {
            Volatile.Write(ref deciding, 0);
        }
    }

    private static TargetState Probe(ReportGrant selection, CancellationToken token)
    {
        try
        {
            selection.CheckCreate(token);
            return TargetState.Absent;
        }
        catch (TargetExistsException) { return TargetState.Exists; }
        catch (NoteException) { return TargetState.Unverified; }
    }

    public async Task StartAsync()
    {
        var selection = grant;
        if (!ActionCommand.CanExecute(null) || pending is not null || destination is null || selection is null) return;
        using var source = new CancellationTokenSource();
        pending = source;
        var fail = SimulateFailure;
        run = null;
        Draft = "";
        State = DraftState.Waiting;
        DraftState result;
        try
        {
            run = await journal.BeginAsync(destination, source.Token);
            try
            {
                var text = await Task.Run(() => GenerateAsync(selection, fail, source.Token), source.Token);
                var target = await Task.Run(() => Probe(selection, source.Token), source.Token);
                run = await journal.FinishAsync(run.Id, RunEvent.Pending, text, source.Token);
                preview = Proposal.For(run, selection, target);
                if (target != TargetState.Absent)
                {
                    selection.Dispose();
                    grant = null;
                    destination = null;
                }
                Draft = text;
                result = DraftState.Pending;
            }
            catch (NoteException ex)
            {
                ClearGrant();
                await journal.FinishAsync(run.Id, RunEvent.Failed, null, CancellationToken.None);
                run = null;
                result = ReadError(ex);
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested)
            {
                // Cancellation stops generation, not the short transaction recording that it stopped.
                run = await journal.FinishAsync(run.Id, RunEvent.Stopped, null, CancellationToken.None);
                result = DraftState.Stopped;
            }
            catch (Exception ex) when (ex is DraftUnavailableException or OperationCanceledException)
            {
                run = await journal.FinishAsync(run.Id, RunEvent.Failed, null, CancellationToken.None);
                result = DraftState.Failed;
            }
        }
        catch (OperationCanceledException)
        {
            result = source.IsCancellationRequested ? DraftState.Stopped : DraftState.Failed;
        }
        catch (Exception ex) when (ex is JournalException or InvalidTransitionException or UnauthorizedAccessException)
        {
            result = JournalError(ex);
        }
        finally
        {
            pending = null;
        }
        State = result;
    }

    private async Task<string> GenerateAsync(ReportGrant selection, bool fail, CancellationToken token)
    {
        try
        {
            var request = Fixture.Request(selection, token);
            token.ThrowIfCancellationRequested();
            using var client = createClient(fail);
            token.ThrowIfCancellationRequested();
            var text = new StringBuilder();
            await foreach (var update in client.GetStreamingResponseAsync(request, cancellationToken: token))
            {
                token.ThrowIfCancellationRequested();
                text.Append(update.Text);
            }
            var draftText = text.ToString();
            return string.IsNullOrWhiteSpace(draftText) ? throw new DraftUnavailableException() : draftText;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or NotSupportedException)
        {
            throw new DraftUnavailableException();
        }
    }
}
