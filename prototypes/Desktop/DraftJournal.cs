using Microsoft.Data.Sqlite;

namespace Desktop;

internal enum RunEvent { Drafting, Stopped, Failed, Pending, Declined, SimulationEnded }

internal sealed record DraftRun(Guid Id, string Destination, IReadOnlyList<RunEvent> Events, string? Draft)
{
    public RunEvent Last => Events[^1];
}

internal sealed class InvalidTransitionException : Exception { }
internal sealed class JournalException(Exception cause) : Exception("Journal unavailable.", cause) { }

// The directory is supplied by the host, never by the fixture or the model.
internal sealed class DraftJournal(string directory)
{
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
        ExecuteAsync(command =>
        {
            var id = Guid.NewGuid();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS runs(id TEXT PRIMARY KEY NOT NULL, destination TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS events(
                    run TEXT NOT NULL REFERENCES runs(id), sequence INTEGER NOT NULL,
                    state TEXT NOT NULL, PRIMARY KEY(run, sequence));
                CREATE TABLE IF NOT EXISTS summaries(
                    run TEXT PRIMARY KEY NOT NULL REFERENCES runs(id), draft TEXT NOT NULL);
                """;
            command.ExecuteNonQuery();
            command.CommandText = """
                INSERT INTO runs(id, destination) VALUES ($id, $destination);
                INSERT INTO events(run, sequence, state) VALUES ($id, 1, 'Drafting');
                """;
            command.Parameters.AddWithValue("$id", id.ToString());
            command.Parameters.AddWithValue("$destination", destination);
            command.ExecuteNonQuery();
            return new DraftRun(id, destination, [RunEvent.Drafting], null);
        }, token, create: true);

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

    internal Task<DraftRun> DecideAsync(DraftRun preview, ExactApproval? approval, RecordingWriter recorder,
        CancellationToken token, Action? beforeCommit = null) =>
        ExecuteTransactionAsync((command, commit) =>
        {
            var current = ReadLatest(command);
            if (current is not { Last: RunEvent.Pending } || current.Id != preview.Id ||
                current.Destination != preview.Destination || current.Draft != preview.Draft)
                throw new InvalidTransitionException();

            var outcome = approval is null ? RunEvent.Declined : RunEvent.SimulationEnded;
            command.CommandText = "INSERT INTO events(run, sequence, state) VALUES ($id, 3, $state)";
            command.Parameters.AddWithValue("$id", current.Id.ToString());
            command.Parameters.AddWithValue("$state", outcome.ToString());
            command.ExecuteNonQuery();
            var decided = current with { Events = [.. current.Events, outcome] };
            // The recorder validates under the same transaction as ReadLatest.
            // Publish only if SQLite accepts the decision.
            if (approval is null)
                commit();
            else
                recorder.Record(approval, approval.Requested, current, token, commit);
            return decided;
        }, token, beforeCommit: beforeCommit);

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
            decision is not (RunEvent.Declined or RunEvent.SimulationEnded) ||
            decision.ToString() != reader.GetString(3) || reader.Read())
            throw new InvalidTransitionException();
        return run with { Events = [.. run.Events, decision] };
    }

    // Microsoft.Data.Sqlite performs synchronous I/O even through its async APIs.
    private Task<T> ExecuteAsync<T>(Func<SqliteCommand, T> operation, CancellationToken token, bool create = false) =>
        ExecuteTransactionAsync((command, commit) =>
        {
            var result = operation(command);
            commit();
            return result;
        }, token, create);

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
