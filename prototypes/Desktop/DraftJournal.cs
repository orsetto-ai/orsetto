using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;

namespace Desktop;

internal enum RunEvent
{
    Drafting, Stopped, Failed, Pending, Declined, SimulationEnded, WriteIntent,
    Verified, ReconciledExisting, ClosedUnresolved
}

internal sealed record DraftRun(Guid Id, string Destination, IReadOnlyList<RunEvent> Events, string? Draft)
{
    public RunEvent Last => Events[^1];
}
internal enum ReportSummaryState { Ready, Started, Updated, TimedOut, Failed, Busy }
internal sealed record ReportEvidence(string CallId, string First, string Second, string Summary,
    ReportSummaryState SummaryState, string Attempt, bool SummaryUpdated);

internal sealed class InvalidTransitionException : Exception { }
internal sealed class JournalException(Exception cause) : Exception("Journal unavailable.", cause) { }

// The directory is supplied by the host, never by the fixture or the model.
internal sealed class DraftJournal(string directory)
{
    // Ownership is the lifetime of a newly created Windows kernel object, not
    // its signal state. Unlike a mutex, disposal can follow an await on another
    // thread. Never wait for, reset or take over an existing owner's object.
    private static EventWaitHandle ClaimRun(Guid id)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10))
            throw new InvalidTransitionException();
        try
        {
            var handle = new EventWaitHandle(false, EventResetMode.ManualReset,
                $@"Global\Orsetto.DraftPrototype.Write.{id:N}", out bool created);
            if (created) return handle;
            handle.Dispose();
            throw new InvalidTransitionException();
        }
        catch (Exception ex) when (ex is IOException or WaitHandleCannotBeOpenedException or NotSupportedException)
        {
            throw new JournalException(ex);
        }
    }

    internal async Task<DraftRun?> RecoverAsync(CancellationToken token)
    {
        try
        {
            return await ExecuteAsync(ReadLatest, token).ConfigureAwait(false);
        }
        catch (JournalException ex) when (ex.InnerException is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    internal Task<DraftRun> BeginAsync(string destination, CancellationToken token) =>
        ExecuteTransactionAsync((command, commit) =>
        {
            var id = Guid.NewGuid();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS runs(id TEXT PRIMARY KEY NOT NULL, destination TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS events(
                    run TEXT NOT NULL REFERENCES runs(id), sequence INTEGER NOT NULL,
                    state TEXT NOT NULL, PRIMARY KEY(run, sequence));
                CREATE TABLE IF NOT EXISTS summaries(
                    run TEXT PRIMARY KEY NOT NULL REFERENCES runs(id), draft TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS report_context(
                    run TEXT PRIMARY KEY NOT NULL REFERENCES runs(id), call_id TEXT NOT NULL,
                    first_note TEXT NOT NULL, second_note TEXT NOT NULL,
                    summary TEXT NOT NULL, summary_state TEXT NOT NULL, attempt TEXT NOT NULL,
                    summary_updated INTEGER NOT NULL);
                """;
            command.ExecuteNonQuery();
            // A second instance must not displace the only recoverable run.
            var latest = ReadLatest(command);
            if (latest?.Last is RunEvent.WriteIntent or RunEvent.ReconciledExisting)
                throw new InvalidTransitionException();
            // Serialize with approval admission and the tail of receipt commit.
            using var ownership = OperatingSystem.IsWindowsVersionAtLeast(10) &&
                latest is { Last: RunEvent.Pending or RunEvent.Verified }
                ? ClaimRun(latest.Id) : null;
            command.CommandText = """
                INSERT INTO runs(id, destination) VALUES ($id, $destination);
                INSERT INTO events(run, sequence, state) VALUES ($id, 1, 'Drafting');
                """;
            command.Parameters.AddWithValue("$id", id.ToString());
            command.Parameters.AddWithValue("$destination", destination);
            command.ExecuteNonQuery();
            commit();
            return new DraftRun(id, destination, [RunEvent.Drafting], null);
        }, token, create: true);

    internal Task RecordReadAsync(Guid id, string callId, string[] notes, CancellationToken token) =>
        ExecuteAsync(command =>
        {
            var current = ReadLatest(command);
            if (current?.Id != id || current.Last != RunEvent.Drafting || notes.Length != 2 ||
                string.IsNullOrWhiteSpace(callId))
                throw new InvalidTransitionException();
            command.Parameters.AddWithValue("$id", id.ToString());
            command.Parameters.AddWithValue("$call", callId);
            command.Parameters.AddWithValue("$first", notes[0]);
            command.Parameters.AddWithValue("$second", notes[1]);
            command.Parameters.AddWithValue("$summary", string.Join("\n\n", notes));
            command.CommandText = """
                INSERT INTO report_context(run, call_id, first_note, second_note, summary, summary_state, attempt, summary_updated)
                VALUES ($id, $call, $first, $second, $summary, 'Ready', '', 0)
                """;
            command.ExecuteNonQuery();
            return true;
        }, token);

    internal Task<ReportEvidence?> ReadEvidenceAsync(Guid id, CancellationToken token) =>
        ExecuteAsync(command => ReadEvidence(command, id), token);

    private static ReportEvidence? ReadEvidence(SqliteCommand command, Guid id)
    {
        command.Parameters.Clear();
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'report_context'";
        if (command.ExecuteScalar() is null) return null;
        command.Parameters.AddWithValue("$id", id.ToString());
        command.CommandText = """
            SELECT call_id, first_note, second_note, summary, summary_state, attempt, summary_updated
            FROM report_context WHERE run = $id
            """;
        using var rows = command.ExecuteReader();
        if (!rows.Read()) return null;
        if (!Enum.TryParse<ReportSummaryState>(rows.GetString(4), out var state) ||
            state.ToString() != rows.GetString(4))
            throw new InvalidTransitionException();
        return new(rows.GetString(0), rows.GetString(1), rows.GetString(2), rows.GetString(3), state, rows.GetString(5),
            rows.GetInt64(6) == 1);
    }

    internal Task<ReportEvidence> StartSummaryAsync(DraftRun run, CancellationToken token) =>
        ExecuteAsync(command =>
        {
            var current = ReadLatest(command);
            if (current?.Id != run.Id || current.Last != RunEvent.Pending ||
                current.Destination != run.Destination || current.Draft != run.Draft)
                throw new InvalidTransitionException();
            var evidence = ReadEvidence(command, run.Id) ?? throw new InvalidTransitionException();
            var attempt = Guid.NewGuid().ToString("N");
            command.Parameters.AddWithValue("$attempt", attempt);
            command.CommandText = "UPDATE report_context SET summary_state = 'Started', attempt = $attempt WHERE run = $id";
            command.ExecuteNonQuery();
            return evidence with { SummaryState = ReportSummaryState.Started, Attempt = attempt };
        }, token);

    internal Task<ReportEvidence> FinishSummaryAsync(DraftRun run, ReportEvidence started,
        ReportSummaryState outcome, string? summary, CancellationToken token, Action? beforeCommit = null) =>
        ExecuteAsync(command =>
        {
            var current = ReadLatest(command);
            var evidence = ReadEvidence(command, run.Id);
            if (current?.Id != run.Id || current.Last != RunEvent.Pending ||
                current.Destination != run.Destination || current.Draft != run.Draft ||
                evidence != started || started.SummaryState != ReportSummaryState.Started ||
                outcome is not (ReportSummaryState.Updated or ReportSummaryState.TimedOut or ReportSummaryState.Failed or ReportSummaryState.Busy) ||
                outcome == ReportSummaryState.Updated && string.IsNullOrWhiteSpace(summary))
                throw new InvalidTransitionException();
            command.Parameters.AddWithValue("$state", outcome.ToString());
            var resultSummary = outcome == ReportSummaryState.Updated
                ? summary ?? throw new InvalidTransitionException() : started.Summary;
            command.Parameters.AddWithValue("$summary", resultSummary);
            command.Parameters.AddWithValue("$updated", outcome == ReportSummaryState.Updated || started.SummaryUpdated ? 1 : 0);
            command.CommandText = """
                UPDATE report_context SET summary = $summary, summary_state = $state, summary_updated = $updated
                WHERE run = $id
                """;
            command.ExecuteNonQuery();
            return started with { Summary = resultSummary, SummaryState = outcome,
                SummaryUpdated = outcome == ReportSummaryState.Updated || started.SummaryUpdated };
        }, token, beforeCommit: beforeCommit);

    internal Task<DraftRun> FinishAsync(Guid id, RunEvent next, string? draft, CancellationToken token,
        Action? beforeCommit = null) =>
        ExecuteAsync(command =>
        {
            var run = ReadLatest(command);
            if (run is null || run.Id != id || run.Last != RunEvent.Drafting ||
                !ValidOutcome(next, draft))
                throw new InvalidTransitionException();

            command.Parameters.AddWithValue("$id", id.ToString());
            command.Parameters.AddWithValue("$state", next.ToString());
            command.CommandText = "INSERT INTO events(run, sequence, state) VALUES ($id, 2, $state)";
            command.ExecuteNonQuery();
            if (draft is not null)
            {
                command.Parameters.AddWithValue("$text", draft);
                command.CommandText = "INSERT INTO summaries(run, draft) VALUES ($id, $text)";
                command.ExecuteNonQuery();
            }
            beforeCommit?.Invoke();
            return run with { Events = [RunEvent.Drafting, next], Draft = draft };
        }, token);

    internal async Task<DraftRun> DecideAsync(DraftRun preview, ExactApproval? approval, RecordingWriter recorder,
        CancellationToken token, Action? beforeCommit = null)
    {
        token.ThrowIfCancellationRequested();
        using var ownership = approval is null ? null : ClaimRun(preview.Id);
        ReportGrant? grant = null;
        var decision = await ExecuteTransactionAsync((command, commit) =>
        {
            var current = ReadLatest(command);
            if (current is not { Last: RunEvent.Pending } || current.Id != preview.Id ||
                current.Destination != preview.Destination || current.Draft != preview.Draft)
                throw new InvalidTransitionException();

            var outcome = approval is null ? RunEvent.Declined : RunEvent.WriteIntent;
            command.CommandText = "INSERT INTO events(run, sequence, state) VALUES ($id, 3, $state)";
            command.Parameters.AddWithValue("$id", current.Id.ToString());
            command.Parameters.AddWithValue("$state", outcome.ToString());
            command.ExecuteNonQuery();
            var decided = current with { Events = [.. current.Events, outcome] };
            if (approval is null)
                commit();
            else
            {
                grant = approval.Consume(approval.Requested, current);
                grant.CheckCreate(token, parent =>
                {
                    command.CommandText = """
                        CREATE TABLE IF NOT EXISTS report_intents(
                            run TEXT PRIMARY KEY NOT NULL REFERENCES runs(id), destination TEXT NOT NULL,
                            digest BLOB NOT NULL, parent TEXT NOT NULL, created_file TEXT);
                        INSERT INTO report_intents(run, destination, digest, parent)
                        VALUES ($id, $path, $digest, $parent);
                        """;
                    command.Parameters.AddWithValue("$path", current.Destination);
                    command.Parameters.AddWithValue("$digest", Digest(approval.Requested.Content));
                    command.Parameters.AddWithValue("$parent", parent);
                    command.ExecuteNonQuery();
                    commit();
                });
            }
            return decided;
        }, token, beforeCommit: beforeCommit).ConfigureAwait(false);
        if (approval is null || grant is null) return decision;

        // Only this continuation owns the consumed approval. A reopened intent
        // cannot enter the create path, even if the destination is absent.
        try
        {
            // Exercise the gap after publishing intent without relying on a
            // SQLite transaction to exclude a competing acknowledgment.
            recorder.Checkpoint(WritePoint.BeforeCreate);
            return await ExecuteTransactionAsync((command, commit) =>
            {
                var (parent, file) = ReadIntent(command, decision, grant);
                if (file is not null) throw new InvalidTransitionException();
                grant.SaveNew(parent, approval.Requested, recorder, token, Bind, RecordReceipt);
                return decision with { Events = [.. decision.Events, RunEvent.Verified] };

                void Bind(string identity)
                {
                    command.CommandText = "UPDATE report_intents SET created_file = $file WHERE run = $id AND created_file IS NULL";
                    command.Parameters.AddWithValue("$file", identity);
                    if (command.ExecuteNonQuery() != 1) throw new InvalidTransitionException();
                    commit();
                }

                // Bind has committed. Recheck the durable evidence in a new transaction
                // while SaveNew still owns the exclusive create handle and parent chain.
                void RecordReceipt(string identity) => Execute((receipt, finish) =>
                {
                    if (ReadIntent(receipt, decision, grant) != (parent, identity))
                        throw new InvalidTransitionException();
                    receipt.CommandText = "INSERT INTO events(run, sequence, state) VALUES ($id, 4, 'Verified')";
                    receipt.ExecuteNonQuery();
                    finish();
                    return decision;
                }, token, create: false, beforeCommit: null);
            }, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is NoteException or JournalException or UnauthorizedAccessException
            or OperationCanceledException or InvalidTransitionException)
        {
            // The intent committed. Never present this as pending or safe to retry.
            return decision;
        }
    }

    // This closes only the displayed intent. No grant or filesystem access is needed.
    internal Task<DraftRun> AcknowledgeUnresolvedAsync(DraftRun run, CancellationToken token,
        Action? beforeCommit = null) =>
        ExecuteTransactionAsync((command, commit) =>
        {
            if (run.Last is not (RunEvent.WriteIntent or RunEvent.ReconciledExisting))
                throw new InvalidTransitionException();
            using var ownership = ClaimRun(run.Id);
            ReadIntent(command, run);
            command.CommandText = """
                INSERT INTO events(run, sequence, state)
                VALUES ($id, $sequence, 'ClosedUnresolved')
                """;
            command.Parameters.AddWithValue("$sequence", run.Last == RunEvent.WriteIntent ? 4 : 5);
            if (command.ExecuteNonQuery() != 1) throw new InvalidTransitionException();
            commit();
            return run with { Events = [.. run.Events, RunEvent.ClosedUnresolved] };
        }, token, beforeCommit: beforeCommit);

    internal async Task<ExistingReportReview> PrepareExistingReportAsync(
        DraftRun run, ReportGrant grant, CancellationToken token)
    {
        ExistingReportReview? prepared = null;
        bool transferred = false;
        try
        {
            var review = await ExecuteAsync(command =>
            {
                if (run.Last != RunEvent.WriteIntent) throw new InvalidTransitionException();
                var (parent, _) = ReadIntent(command, run, grant);
                return prepared = grant.PrepareExistingReport(run, parent, token);
            }, token).ConfigureAwait(false);
            review.TransferGrant();
            transferred = true;
            return review;
        }
        finally
        {
            if (!transferred) prepared?.Dispose();
        }
    }

    internal async Task<DraftRun> AcceptExistingReportAsync(
        DraftRun run, ExistingReportReview review, CancellationToken token, Action? beforeCommit = null)
    {
        try
        {
            using var ownership = ClaimRun(run.Id);
            return await ExecuteTransactionAsync((command, commit) =>
            {
                if (run.Last != RunEvent.WriteIntent) throw new InvalidTransitionException();
                ReadIntent(command, run);
                review.Commit(run, () =>
                {
                    command.CommandText = """
                        INSERT INTO events(run, sequence, state)
                        VALUES ($id, 4, 'ReconciledExisting')
                        """;
                    if (command.ExecuteNonQuery() != 1) throw new InvalidTransitionException();
                    commit();
                }, token);
                return run with { Events = [.. run.Events, RunEvent.ReconciledExisting] };
            }, token, beforeCommit: beforeCommit).ConfigureAwait(false);
        }
        finally
        {
            review.Dispose();
        }
    }

    // A reopened NTFS file index can be reused. A comparison can disprove a match,
    // but cannot establish continuous ownership or promote an intent to a receipt.
    internal Task CompareReportAsync(DraftRun run, ReportGrant grant, CancellationToken token) =>
        ExecuteAsync(command =>
        {
            var (parent, file) = ReadIntent(command, run, grant);
            if (file is null || run.Draft is null) throw new InvalidTransitionException();
            grant.CompareReport(parent, file, run.Draft, token);
            return run;
        }, token);

    private static byte[] Digest(string draft) => SHA256.HashData(Encoding.UTF8.GetBytes(draft));

    private static (string Parent, string? File) ReadIntent(SqliteCommand command, DraftRun run, ReportGrant? grant = null)
    {
        var current = ReadLatest(command);
        if (run.Last is not (RunEvent.WriteIntent or RunEvent.Verified or RunEvent.ReconciledExisting) ||
            run.Draft is null ||
            current?.Id != run.Id || current.Last != run.Last || current.Draft != run.Draft ||
            current.Destination != run.Destination || (grant is not null && run.Destination != grant.Destination))
            throw new InvalidTransitionException();
        command.CommandText = """
            SELECT parent, created_file FROM report_intents
            WHERE run = $id AND destination = $path AND digest = $digest
            """;
        command.Parameters.AddWithValue("$id", run.Id.ToString());
        command.Parameters.AddWithValue("$path", run.Destination);
        command.Parameters.AddWithValue("$digest", Digest(run.Draft));
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new InvalidTransitionException();
        return (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1));
    }

    private static bool ValidOutcome(RunEvent next, string? draft) => next switch
    {
        RunEvent.Pending => !string.IsNullOrWhiteSpace(draft),
        RunEvent.Stopped or RunEvent.Failed => draft is null,
        _ => false
    };

    private static DraftRun? ReadLatest(SqliteCommand command)
    {
        command.CommandText = """
            SELECT r.id, r.destination, e.sequence, e.state, s.draft
            FROM (SELECT * FROM runs ORDER BY rowid DESC LIMIT 1) r
            LEFT JOIN events e ON e.run = r.id
            LEFT JOIN summaries s ON s.run = r.id
            ORDER BY e.sequence
            """;
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        if (!Guid.TryParse(reader.GetString(0), out var id) || reader.IsDBNull(2) ||
            reader.GetInt64(2) != 1 || reader.GetString(3) != nameof(RunEvent.Drafting))
            throw new InvalidTransitionException();
        var destination = reader.GetString(1);
        var draft = reader.IsDBNull(4) ? null : reader.GetString(4);
        if (!reader.Read())
        {
            if (draft is not null) throw new InvalidTransitionException();
            return new DraftRun(id, destination, [RunEvent.Drafting], null);
        }
        if (reader.GetInt64(2) != 2 || !Enum.TryParse<RunEvent>(reader.GetString(3), out var last) ||
            last.ToString() != reader.GetString(3) || !ValidOutcome(last, draft))
            throw new InvalidTransitionException();
        var run = new DraftRun(id, destination, [RunEvent.Drafting, last], draft);
        if (!reader.Read()) return run;
        if (last != RunEvent.Pending || reader.GetInt64(2) != 3 ||
            !Enum.TryParse<RunEvent>(reader.GetString(3), out var decision) ||
            decision is not (RunEvent.Declined or RunEvent.SimulationEnded or RunEvent.WriteIntent) ||
            decision.ToString() != reader.GetString(3))
            throw new InvalidTransitionException();
        run = run with { Events = [.. run.Events, decision] };
        if (!reader.Read()) return run;
        if (decision != RunEvent.WriteIntent || reader.GetInt64(2) != 4)
            throw new InvalidTransitionException();
        var terminal = reader.GetString(3) switch
        {
            nameof(RunEvent.Verified) => RunEvent.Verified,
            nameof(RunEvent.ReconciledExisting) => RunEvent.ReconciledExisting,
            nameof(RunEvent.ClosedUnresolved) => RunEvent.ClosedUnresolved,
            _ => throw new InvalidTransitionException()
        };
        run = run with { Events = [.. run.Events, terminal] };
        if (!reader.Read()) return run;
        if (terminal != RunEvent.ReconciledExisting || reader.GetInt64(2) != 5 ||
            reader.GetString(3) != nameof(RunEvent.ClosedUnresolved) || reader.Read())
            throw new InvalidTransitionException();
        return run with { Events = [.. run.Events, RunEvent.ClosedUnresolved] };
    }

    // Microsoft.Data.Sqlite performs synchronous I/O even through its async APIs.
    private Task<T> ExecuteAsync<T>(Func<SqliteCommand, T> operation, CancellationToken token,
        bool create = false, Action? beforeCommit = null) =>
        ExecuteTransactionAsync((command, commit) =>
        {
            var result = operation(command);
            commit();
            return result;
        }, token, create, beforeCommit);

    private Task<T> ExecuteTransactionAsync<T>(Func<SqliteCommand, Action, T> operation,
        CancellationToken token, bool create = false, Action? beforeCommit = null) =>
        Task.Run(() =>
        {
            try
            {
                return Execute(operation, token, create, beforeCommit);
            }
            catch (Exception ex) when (ex is SqliteException or IOException or NotSupportedException)
            {
                throw new JournalException(ex);
            }
        }, token);

    private T Execute<T>(Func<SqliteCommand, Action, T> operation, CancellationToken token, bool create,
        Action? beforeCommit)
    {
        if (!Path.IsPathFullyQualified(directory)) throw new UnauthorizedAccessException();
        if (create) Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "drafts.sqlite");
        if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint) ||
            new[] { path, path + "-journal", path + "-wal", path + "-shm" }
                .Any(file => new FileInfo(file).LinkTarget is not null))
            throw new UnauthorizedAccessException();
        if (!create) File.GetAttributes(path);

        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false,
            ForeignKeys = true,
            DefaultTimeout = 2,
            Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite
        }.ToString());
        db.Open();
        using var transaction = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        token.ThrowIfCancellationRequested();
        return operation(command, () =>
        {
            beforeCommit?.Invoke();
            token.ThrowIfCancellationRequested();
            transaction.Commit();
        });
    }
}
