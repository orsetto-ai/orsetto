using Microsoft.Data.Sqlite;

namespace Desktop;

internal enum RunEvent { Drafting, Stopped, Failed, Pending }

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
            last.ToString() != reader.GetString(3) || !ValidOutcome(last, draft) || reader.Read())
            throw new InvalidTransitionException();
        return new DraftRun(id, destination, [RunEvent.Drafting, last], draft);
    }

    // Microsoft.Data.Sqlite performs synchronous I/O even through its async APIs.
    private Task<T> ExecuteAsync<T>(Func<SqliteCommand, T> operation, CancellationToken token, bool create = false) =>
        Task.Run(() =>
        {
            try
            {
                return Execute(operation, token, create);
            }
            catch (Exception ex) when (ex is SqliteException or IOException or NotSupportedException)
            {
                throw new JournalException(ex);
            }
        }, token);

    private T Execute<T>(Func<SqliteCommand, T> operation, CancellationToken token, bool create)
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
        var result = operation(command);
        token.ThrowIfCancellationRequested();
        transaction.Commit();
        return result;
    }
}
