using System.Resources;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.AI;

namespace Desktop;

public enum DraftState
{
    Empty, Checking, Invalid, Ready, Waiting, Stopped, Failed, Pending, Interrupted,
    JournalDenied, JournalFailed, InvalidTransition, Recovering,
    Denied, Missing, Unreadable, EmptyNote, TooLarge, Moved, Unsupported,
    Deciding, Declined, SimulationEnded, ReviewWrite, Verified, Acknowledging, ClosedUnresolved,
    PreparingExisting, ReviewingExisting, AcceptingExisting, Summarizing
}

internal enum ReportComparison { NotChecked, Match, Mismatch, Unavailable, Cancelled, Denied, Unsupported, AcceptanceUnconfirmed }
internal enum ReauthorizationResult { None, DifferentDestination, TargetExists, Unavailable }

public sealed class DraftViewModel : ObservableObject, IDisposable
{
    private static readonly ResourceManager Resources = new("Desktop.Messages", typeof(DraftViewModel).Assembly);
    private static readonly SemaphoreSlim SummarySlots = new(2, 2);
    private readonly Func<bool, IChatClient> createClient;
    private readonly DraftJournal journal;
    private readonly RecordingWriter recorder;
    private readonly Func<ReportEvidence, CancellationToken, Task<SummaryResponse>> summarize;
    private readonly TimeSpan summaryTimeout;
    private readonly List<Task> summaryCleanup = [];
    private ReportEvidence? evidence;
    private Proposal? preview;
    private int deciding;
    private volatile bool disposed;
    private ExistingReportReview? existingReview;
    private string? destination;
    private ReportGrant? grant;
    private DraftRun? run;
    private CancellationTokenSource? pending;
    private DraftState state;
    private ReportComparison comparison;
    private ReauthorizationResult reauthorization;
    private bool simulateFailure;
    private bool simulateSummaryTimeout;
    private string draft = "";

    internal DraftViewModel(Func<bool, IChatClient> createClient, Func<string, Task<string?>> pickFolder,
        DraftJournal journal, RecordingWriter? recorder = null,
        Func<ReportEvidence, CancellationToken, Task<SummaryResponse>>? summarize = null, TimeSpan? summaryTimeout = null)
    {
        this.journal = journal;
        this.recorder = recorder ?? new RecordingWriter();
        this.summarize = summarize ?? ((context, _) => Task.FromResult(new SummaryResponse(context.Summary, SummaryCompletion.Complete)));
        this.summaryTimeout = summaryTimeout ?? TimeSpan.FromSeconds(2);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(this.summaryTimeout, TimeSpan.Zero);
        ApproveCommand = new AsyncRelayCommand(() => DecideAsync(true), () => CanApprove);
        DenyCommand = new AsyncRelayCommand(() => DecideAsync(false), () => CanDeny);
        VerifyCommand = new AsyncRelayCommand(() => VerifyAsync(pickFolder), () => !disposed && ShowVerify);
        PrepareExistingReportCommand = new AsyncRelayCommand(() => ReviewExistingAsync(pickFolder, accept: false), () => CanPrepareExisting);
        AcceptExistingReportCommand = new AsyncRelayCommand(() => ReviewExistingAsync(pickFolder, accept: true),
            () => ShowExistingDecision && existingReview is not null);
        CancelExistingReportCommand = new RelayCommand(() => { if (CanCancelExisting) Stop(); }, () => CanCancelExisting);
        AcknowledgeUnresolvedCommand = new AsyncRelayCommand(AcknowledgeUnresolvedAsync, () => CanAcknowledge);
        CancelAcknowledgmentCommand = new RelayCommand(CancelAcknowledgment, () => CanCancelAcknowledgment);
        this.createClient = createClient;
        SelectCommand = new AsyncRelayCommand(() => SelectAsync(pickFolder), () => CanConfigure);
        ReauthorizeCommand = new AsyncRelayCommand(() => ReauthorizeAsync(pickFolder), () => CanReauthorize);
        SummarizeCommand = new AsyncRelayCommand(SummarizeAsync, () => CanSummarize);
        ActionCommand = new AsyncRelayCommand(ToggleAsync, () => destination is not null &&
            State is DraftState.Ready or DraftState.Waiting or DraftState.Stopped or DraftState.Failed,
            AsyncRelayCommandOptions.AllowConcurrentExecutions);
    }

    public AsyncRelayCommand ActionCommand { get; }
    public AsyncRelayCommand SelectCommand { get; }
    /// <summary>Refresh the synthetic summary without changing the draft or approval.</summary>
    public AsyncRelayCommand SummarizeCommand { get; }
    /// <summary>Whether a summary attempt is available for the pending run.</summary>
    public bool CanSummarize => !disposed && State == DraftState.Pending && evidence is not null;
    public string SummarizeLabel => this["Summarize"];
    public string SummaryTimeoutLabel => this["SummaryTimeout"];
    public bool SimulateSummaryTimeout
    {
        get => simulateSummaryTimeout;
        set { if (CanConfigure) SetProperty(ref simulateSummaryTimeout, value); }
    }
    public bool ShowRunProgress => run is not null;
    /// <summary>The destination verified during this live write, not a continuity claim after restart.</summary>
    public string? VerifiedReportReference => State == DraftState.Verified && run?.Last == RunEvent.Verified
        ? run.Destination : null;
    /// <summary>Whether this live run has a verified report reference.</summary>
    public bool ShowVerifiedReportReference => VerifiedReportReference is not null;
    public string VerifiedReportLabel => this["VerifiedReportLabel"];
    public string RunSummary => evidence?.Summary ?? "";
    public string LastSuccessfulStep => this[run?.Last switch
    {
        RunEvent.Verified => "ProgressVerified",
        RunEvent.WriteIntent or RunEvent.ReconciledExisting => "ProgressIntent",
        RunEvent.Declined => "ProgressDenied",
        RunEvent.Pending when evidence?.SummaryUpdated == true => "ProgressSummary",
        RunEvent.Pending => "ProgressDraft",
        _ when evidence is not null => "ProgressRead",
        null => "ProgressNone",
        _ => "ProgressStarted"
    }];
    public string RecoveryAction => this[run?.Last switch
    {
        RunEvent.WriteIntent or RunEvent.ReconciledExisting => "RecoveryVerify",
        RunEvent.Pending when evidence?.SummaryState is ReportSummaryState.TimedOut or ReportSummaryState.Failed or ReportSummaryState.Busy
            or ReportSummaryState.Started => "ReportRecoverySummary",
        RunEvent.Pending => "RecoveryReview",
        RunEvent.Verified when State != DraftState.Verified => "RecoveryCompare",
        RunEvent.Verified or RunEvent.Declined or RunEvent.ClosedUnresolved => "RecoveryDone",
        _ => "RecoverySelect"
    }];
    /// <summary>Select the current folder for a recovered proposal without approving it.</summary>
    public AsyncRelayCommand ReauthorizeCommand { get; }
    /// <summary>Whether the pending proposal requires a fresh folder selection.</summary>
    public bool CanReauthorize => !disposed && State == DraftState.Pending &&
        run?.Last == RunEvent.Pending && grant is null;
    /// <summary>Label for selecting the current folder.</summary>
    public string ReauthorizeLabel => this["Reauthorize"];
    /// <summary>Explains the absence of historical folder identity evidence.</summary>
    public string ReauthorizeWarning => this["ReauthorizeWarning"];
    /// <summary>Approve a single create of the exact proposal.</summary>
    public AsyncRelayCommand ApproveCommand { get; }
    /// <summary>Obtain a fresh selection for read-only reconciliation.</summary>
    public AsyncRelayCommand VerifyCommand { get; }
    public string VerifyLabel => this["Verify"];
    public bool ShowVerify => State is (DraftState.ReviewWrite or DraftState.ReviewingExisting) &&
        run?.Last is (RunEvent.WriteIntent or RunEvent.Verified);
    public AsyncRelayCommand PrepareExistingReportCommand { get; }
    public AsyncRelayCommand AcceptExistingReportCommand { get; }
    public RelayCommand CancelExistingReportCommand { get; }
    public string PrepareExistingLabel => this["PrepareExisting"];
    public string AcceptExistingLabel => this["AcceptExisting"];
    public string CancelExistingLabel => this["CancelExisting"];
    public bool CanPrepareExisting => !disposed && ShowVerify && run?.Last == RunEvent.WriteIntent;
    public bool ShowExistingDecision => !disposed && State == DraftState.ReviewingExisting;
    public bool CanCancelExisting => !disposed && State is DraftState.PreparingExisting or DraftState.ReviewingExisting;
    /// <summary>Close the uncertain attempt without verifying or changing the report.</summary>
    public AsyncRelayCommand AcknowledgeUnresolvedCommand { get; }
    public RelayCommand CancelAcknowledgmentCommand { get; }
    public string CancelAcknowledgmentLabel => this["CancelAcknowledgment"];
    public bool CanCancelAcknowledgment => !disposed && State == DraftState.Acknowledging &&
        pending is { IsCancellationRequested: false };
    /// <summary>Explicit acknowledgment for the displayed run only.</summary>
    public string AcknowledgeUnresolvedLabel => this["AcknowledgeUnresolved"];
    /// <summary>Explains the consequence of leaving the original write unresolved.</summary>
    public string UnresolvedWarning => this["UnresolvedWarning"];
    private bool Unresolved => run?.Last is RunEvent.WriteIntent or RunEvent.ReconciledExisting;
    public bool CanAcknowledge => !disposed && State == DraftState.ReviewWrite && Unresolved;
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
        DraftState.Acknowledging when pending?.IsCancellationRequested == true => "AcknowledgmentCancelRequested",
        DraftState.Summarizing => "SummaryRunning",
        DraftState.Stopped when destination is null => "RecoveredStopped",
        DraftState.Failed when destination is null => "RecoveredFailed",
        DraftState.Pending when preview is null && reauthorization == ReauthorizationResult.DifferentDestination => "ReauthorizeMismatch",
        DraftState.Pending when preview is null && reauthorization == ReauthorizationResult.TargetExists => "ReauthorizeTargetExists",
        DraftState.Pending when preview is null && reauthorization == ReauthorizationResult.Unavailable => "ReauthorizeUnavailable",
        DraftState.Pending when evidence?.SummaryState == ReportSummaryState.Busy => "SummaryBusy",
        DraftState.Pending when evidence?.SummaryState == ReportSummaryState.TimedOut => "SummaryTimedOut",
        DraftState.Pending when preview is null => "RecoveredPending",
        DraftState.Pending when preview?.Target == TargetState.Exists => "TargetExists",
        DraftState.Pending when preview?.Target == TargetState.Unverified => "Unverified",
        DraftState.ReviewWrite when run?.Last == RunEvent.ReconciledExisting => "ReconciledExisting",
        DraftState.ReviewWrite when run?.Last == RunEvent.Verified => comparison switch
        {
            ReportComparison.Match => "ReceiptComparisonMatch",
            ReportComparison.Mismatch => "ReceiptComparisonMismatch",
            ReportComparison.Unavailable => "ReceiptComparisonUnavailable",
            _ => "RecoveredReceipt"
        },
        DraftState.ReviewWrite when comparison == ReportComparison.Match => "ComparisonMatch",
        DraftState.ReviewWrite when comparison == ReportComparison.Mismatch => "ComparisonMismatch",
        DraftState.ReviewWrite when comparison == ReportComparison.Unavailable => "ComparisonUnavailable",
        DraftState.ReviewWrite when comparison == ReportComparison.AcceptanceUnconfirmed => "AcceptanceUnconfirmed",
        DraftState.ReviewWrite when comparison == ReportComparison.Cancelled => "ExistingCancelled",
        DraftState.ReviewWrite when comparison == ReportComparison.Denied => "ExistingDenied",
        DraftState.ReviewWrite when comparison == ReportComparison.Unsupported => "ExistingUnsupported",
        _ => State.ToString()
    }];
    public string RunDetails => run is null ? "" : string.Format(
        this[Unresolved || run.Last == RunEvent.ClosedUnresolved ? "ExistingDetails" : "RunDetails"], run.Id, run.Destination,
        Proposal.FixtureAgent, Path.GetDirectoryName(run.Destination));
    public bool CanConfigure => !disposed && !Unresolved &&
        State is not (DraftState.Waiting or DraftState.Checking
        or DraftState.Recovering or DraftState.Deciding or DraftState.Acknowledging or DraftState.Summarizing);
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
            OnPropertyChanged(nameof(CanReauthorize));
            NotifyProgress();
            OnPropertyChanged(nameof(ShowVerify));
            OnPropertyChanged(nameof(CanPrepareExisting));
            OnPropertyChanged(nameof(ShowExistingDecision));
            OnPropertyChanged(nameof(CanCancelExisting));
            OnPropertyChanged(nameof(CanAcknowledge));
            OnPropertyChanged(nameof(CanCancelAcknowledgment));
            CancelAcknowledgmentCommand.NotifyCanExecuteChanged();
            PrepareExistingReportCommand.NotifyCanExecuteChanged();
            AcceptExistingReportCommand.NotifyCanExecuteChanged();
            CancelExistingReportCommand.NotifyCanExecuteChanged();
            VerifyCommand.NotifyCanExecuteChanged();
            AcknowledgeUnresolvedCommand.NotifyCanExecuteChanged();
            ApproveCommand.NotifyCanExecuteChanged();
            DenyCommand.NotifyCanExecuteChanged();
            ActionCommand.NotifyCanExecuteChanged();
            SelectCommand.NotifyCanExecuteChanged();
            ReauthorizeCommand.NotifyCanExecuteChanged();
            SummarizeCommand.NotifyCanExecuteChanged();
        }
    }

    private void NotifyProgress()
    {
        OnPropertyChanged(nameof(ShowRunProgress));
        OnPropertyChanged(nameof(VerifiedReportReference));
        OnPropertyChanged(nameof(ShowVerifiedReportReference));
        OnPropertyChanged(nameof(RunSummary));
        OnPropertyChanged(nameof(LastSuccessfulStep));
        OnPropertyChanged(nameof(RecoveryAction));
        OnPropertyChanged(nameof(CanSummarize));
        SummarizeCommand.NotifyCanExecuteChanged();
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
            evidence = run is null ? null : await journal.ReadEvidenceAsync(run.Id, source.Token);
            Draft = run?.Draft ?? "";
            State = run?.Last switch
            {
                null => DraftState.Empty,
                RunEvent.Pending => DraftState.Pending,
                RunEvent.Declined => DraftState.Declined,
                RunEvent.SimulationEnded => DraftState.SimulationEnded,
                RunEvent.WriteIntent or RunEvent.Verified or RunEvent.ReconciledExisting => DraftState.ReviewWrite,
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
        if (!ShowVerify || disposed || run is not { } current) return;
        using var source = new CancellationTokenSource();
        if (Interlocked.CompareExchange(ref pending, source, null) is not null) return;
        ReleaseExisting();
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

    private void ReleaseExisting() => Interlocked.Exchange(ref existingReview, null)?.Dispose();

    // Acquire and clean up on the worker even if the window closes before the UI resumes.
    private async Task PrepareExistingAsync(DraftRun current, string folder, CancellationToken token)
    {
        ReportGrant? selection = ReportGrant.ForFolder(folder, token);
        try
        {
            var review = await journal.PrepareExistingReportAsync(current, selection, token).ConfigureAwait(false);
            selection = null; // The review now owns the grant.
            Interlocked.Exchange(ref existingReview, review)?.Dispose();
            if (token.IsCancellationRequested || disposed) ReleaseExisting();
        }
        finally
        {
            selection?.Dispose();
        }
    }

    private async Task<DraftRun> AcceptExistingAsync(DraftRun current, CancellationToken token)
    {
        // Transfer ownership once. Stop may cancel but must not unlock during the transaction.
        using var review = Interlocked.Exchange(ref existingReview, null) ?? throw new InvalidTransitionException();
        token.ThrowIfCancellationRequested();
        return await journal.AcceptExistingReportAsync(current, review, token).ConfigureAwait(false);
    }

    private async Task ReviewExistingAsync(Func<string, Task<string?>> pickFolder, bool accept)
    {
        if (accept ? !ShowExistingDecision : !CanPrepareExisting) return;
        if (run is not { Last: RunEvent.WriteIntent } current) return;
        using var source = new CancellationTokenSource();
        if (Interlocked.CompareExchange(ref pending, source, null) is not null) return;
        var result = DraftState.ReviewWrite;
        comparison = ReportComparison.NotChecked;
        try
        {
            if (disposed || current != run || current.Draft != Draft) throw new InvalidTransitionException();
            if (accept)
            {
                State = DraftState.AcceptingExisting;
                var updated = await AcceptExistingAsync(current, source.Token);
                if (updated.Last != RunEvent.ReconciledExisting || updated.Id != current.Id ||
                    updated.Destination != current.Destination || updated.Draft != current.Draft)
                    throw new InvalidTransitionException();
                run = updated;
            }
            else
            {
                ReleaseExisting();
                State = DraftState.PreparingExisting;
                source.Token.ThrowIfCancellationRequested();
                var folder = await pickFolder(PrepareExistingLabel);
                if (folder is null) throw new OperationCanceledException();
                await Task.Run(() => PrepareExistingAsync(current, folder, source.Token), source.Token);
                source.Token.ThrowIfCancellationRequested();
                if (existingReview is not null && !disposed) result = DraftState.ReviewingExisting;
            }
        }
        catch (OperationCanceledException) { comparison = ReportComparison.Cancelled; }
        catch (NoteException ex)
        {
            comparison = ex.Failure switch
            {
                ReadFailure.Invalid or ReadFailure.Moved or ReadFailure.Missing => ReportComparison.Mismatch,
                ReadFailure.Denied => ReportComparison.Denied,
                ReadFailure.Unsupported => ReportComparison.Unsupported,
                _ => ReportComparison.Unavailable
            };
        }
        catch (UnauthorizedAccessException) { comparison = ReportComparison.Denied; }
        catch (NotSupportedException) { comparison = ReportComparison.Unsupported; }
        catch (Exception ex) when (ex is IOException or InvalidTransitionException or JournalException
            or ArgumentException or InvalidOperationException)
        {
            comparison = ReportComparison.Unavailable;
        }
        finally
        {
            // Without a confirmed receipt, the journal may still have committed the decision.
            if (accept && run?.Last == RunEvent.WriteIntent)
                comparison = ReportComparison.AcceptanceUnconfirmed;
            if (result != DraftState.ReviewingExisting || disposed || source.IsCancellationRequested)
            {
                ReleaseExisting();
                result = DraftState.ReviewWrite;
            }
            pending = null;
            if (!disposed) State = result;
        }
    }

    private void CancelAcknowledgment()
    {
        if (!CanCancelAcknowledgment) return;
        // Only the journal result can tell us whether cancellation preceded commit.
        pending?.Cancel();
        OnPropertyChanged(nameof(CanCancelAcknowledgment));
        CancelAcknowledgmentCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(Status));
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
            evidence = null;
            Draft = "";
        }
        State = result;
    }

    private async Task ReauthorizeAsync(Func<string, Task<string?>> pickFolder)
    {
        if (!CanReauthorize || run is not { Draft: not null } current || current.Draft != Draft) return;
        using var source = new CancellationTokenSource();
        if (Interlocked.CompareExchange(ref pending, source, null) is not null) return;
        reauthorization = ReauthorizationResult.None;
        preview = null;
        State = DraftState.Checking;
        ReportGrant? candidate = null;
        try
        {
            var folder = await pickFolder(ReauthorizeLabel);
            source.Token.ThrowIfCancellationRequested();
            if (folder is null) return;
            candidate = await Task.Run(() => ReportGrant.ForFolder(folder, source.Token), source.Token);
            if (candidate.Destination != current.Destination)
            {
                reauthorization = ReauthorizationResult.DifferentDestination;
                return;
            }

            await Task.Run(() => candidate.CheckCreate(source.Token), source.Token);
            source.Token.ThrowIfCancellationRequested();
            if (disposed || current != run || current.Draft != Draft) throw new InvalidTransitionException();
            preview = Proposal.For(current, candidate, TargetState.Absent);
            grant = candidate;
            candidate = null;
        }
        catch (TargetExistsException) { reauthorization = ReauthorizationResult.TargetExists; }
        catch (OperationCanceledException) { reauthorization = ReauthorizationResult.None; }
        catch (Exception ex) when (ex is NoteException or IOException or UnauthorizedAccessException
            or NotSupportedException or InvalidTransitionException)
        {
            reauthorization = ReauthorizationResult.Unavailable;
        }
        finally
        {
            candidate?.Dispose();
            pending = null;
            if (!disposed) State = DraftState.Pending;
        }
    }

    private static async Task<SummaryResponse> TimeoutFixtureAsync(CancellationToken token)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, token).ConfigureAwait(false);
        throw new InvalidOperationException("The timeout fixture unexpectedly completed.");
    }

    internal Task WhenSummaryIdleAsync()
    {
        lock (summaryCleanup) return Task.WhenAll(summaryCleanup.ToArray());
    }

    private void TrackSummaryCleanup(Task<SummaryResponse> work, Task cancellation, CancellationTokenSource source)
    {
        var cleanup = CleanupSummaryAsync(work, cancellation, source);
        _ = cleanup.ContinueWith(static task => { _ = task.Exception; }, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        lock (summaryCleanup)
        {
            summaryCleanup.RemoveAll(task => task.IsCompletedSuccessfully);
            summaryCleanup.Add(cleanup);
        }
    }

    private static async Task CleanupSummaryAsync(Task<SummaryResponse> work, Task cancellation, CancellationTokenSource source)
    {
        try
        {
            await Task.WhenAll(work, cancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested && !work.IsFaulted && !cancellation.IsFaulted)
        {
            return;
        }
        finally
        {
            source.Dispose();
            SummarySlots.Release();
        }
    }

    private async Task SummarizeAsync()
    {
        if (!CanSummarize || run is not { } current) return;
        using var source = new CancellationTokenSource();
        if (Interlocked.CompareExchange(ref pending, source, null) is not null) return;
        State = DraftState.Summarizing;
        try
        {
            var started = await journal.StartSummaryAsync(current, source.Token);
            evidence = started;
            var outcome = ReportSummaryState.Busy;
            string? text = null;
            if (await SummarySlots.WaitAsync(0, source.Token))
            {
                var generatorCancellation = new CancellationTokenSource();
                var simulate = SimulateSummaryTimeout;
                var work = Task.Run(() => simulate
                    ? TimeoutFixtureAsync(generatorCancellation.Token)
                    : summarize(started, generatorCancellation.Token));
                Task cancellation = Task.CompletedTask;
                outcome = ReportSummaryState.Failed;
                try
                {
                    var response = await work.WaitAsync(summaryTimeout, source.Token);
                    if (response.Completion == SummaryCompletion.Complete && !string.IsNullOrWhiteSpace(response.Text))
                    {
                        outcome = ReportSummaryState.Updated;
                        text = response.Text;
                    }
                }
                catch (TimeoutException)
                {
                    outcome = ReportSummaryState.TimedOut;
                    cancellation = generatorCancellation.CancelAsync();
                }
                catch (OperationCanceledException) when (source.IsCancellationRequested)
                {
                    cancellation = generatorCancellation.CancelAsync();
                }
                catch (OperationCanceledException) { outcome = ReportSummaryState.Failed; }
                catch (Exception ex) when (ex is DraftUnavailableException or IOException or InvalidOperationException or NotSupportedException)
                {
                    outcome = ReportSummaryState.Failed;
                }
                finally
                {
                    TrackSummaryCleanup(work, cancellation, generatorCancellation);
                }
            }
            try
            {
                evidence = await journal.FinishSummaryAsync(current, started, outcome, text,
                    outcome == ReportSummaryState.Updated ? source.Token : CancellationToken.None);
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested)
            {
                evidence = await journal.FinishSummaryAsync(current, started, ReportSummaryState.Failed, null, CancellationToken.None);
            }
        }
        catch (Exception ex) when (ex is JournalException or InvalidTransitionException or UnauthorizedAccessException)
        {
            if (!disposed) State = JournalError(ex);
            return;
        }
        catch (OperationCanceledException)
        {
            if (!disposed) State = DraftState.Pending;
            return;
        }
        finally
        {
            pending = null;
        }
        if (!disposed) State = DraftState.Pending;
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

    public void Stop()
    {
        pending?.Cancel();
        ReleaseExisting();
        if (!disposed && State == DraftState.ReviewingExisting)
        {
            comparison = ReportComparison.Cancelled;
            State = DraftState.ReviewWrite;
        }
    }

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
        evidence = null;
        Draft = "";
        State = DraftState.Waiting;
        DraftState result;
        try
        {
            run = await journal.BeginAsync(destination, source.Token);
            try
            {
                var text = await Task.Run(() => GenerateAsync(run.Id, selection, fail, source.Token), source.Token);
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
            if (run is not null)
                evidence = await journal.ReadEvidenceAsync(run.Id, CancellationToken.None);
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

    private async Task<string> GenerateAsync(Guid runId, ReportGrant selection, bool fail, CancellationToken token)
    {
        try
        {
            using var client = createClient(fail);
            token.ThrowIfCancellationRequested();
            return await ReportAgent.RunAsync(client, selection,
                (callId, notes, cancellation) => journal.RecordReadAsync(runId, callId, notes, cancellation), token);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or NotSupportedException)
        {
            throw new DraftUnavailableException();
        }
    }
}
