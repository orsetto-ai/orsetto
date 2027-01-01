using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Microsoft.Data.Sqlite;

namespace Desktop.Tests;

internal enum ConversationEntryKind { User, Assistant, Pin, ToolResult }
internal enum SummaryCompletion { Complete, Truncated, Unknown }
internal enum SummaryStatus { Started, Updated, Partial, TimedOut, Cancelled, Empty, Truncated, Unknown, Failed, Superseded, Interrupted, Busy }

internal sealed record ConversationEntry(long Sequence, ConversationEntryKind Kind, string Content);
internal sealed record SummaryRequest(IReadOnlyList<ConversationEntry> Messages,
    IReadOnlyList<ConversationEntry> Pins, IReadOnlyList<ConversationEntry> ToolResults)
{
    internal IEnumerable<ConversationEntry> All => Messages.Concat(Pins).Concat(ToolResults);
    internal long Characters => All.Sum(entry => (long)entry.Content.Length);
}
internal sealed record SummaryResponse(string Text, SummaryCompletion Completion);
internal sealed record ConversationSummary(string Text, long Attempt, IReadOnlyList<long> Sources);
internal sealed record ConversationContext(ConversationSummary? Summary, IReadOnlyList<ConversationEntry> UncoveredMessages,
    IReadOnlyList<ConversationEntry> Pins, IReadOnlyList<ConversationEntry> ToolResults);
internal sealed record SummaryOutcome(SummaryStatus Status, ConversationSummary? Summary);

internal interface ISummaryGenerator
{
    Task<SummaryResponse> GenerateAsync(SummaryRequest request, CancellationToken token);
}

// Test-only fixture: the path checks do not defend against aliases or substitution.
internal sealed class ConversationHost : IDisposable
{
    private readonly FileStream ownership;
    private readonly object gate = new();
    private int active;
    private bool disposed;
    internal SemaphoreSlim Slots { get; } = new(2, 2);
    internal ConversationStore Store { get; }
    internal string DirectoryPath { get; }
    internal string DatabasePath => Path.Combine(DirectoryPath, "conversation.sqlite");

    internal ConversationHost(string directory)
    {
        if (!Path.IsPathFullyQualified(directory)) throw new UnauthorizedAccessException();
        DirectoryPath = Path.GetFullPath(directory);
        CheckPaths();
        ownership = new FileStream(DatabasePath + ".owner", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            Store = new ConversationStore(this);
            Store.Initialize();
            Store.MarkInterrupted();
        }
        catch
        {
            ownership.Dispose();
            throw;
        }
    }

    internal void CheckPaths()
    {
        for (var directory = new DirectoryInfo(DirectoryPath); directory is not null; directory = directory.Parent)
            if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new UnauthorizedAccessException();
        foreach (var suffix in new[] { "", ".owner", "-journal", "-wal", "-shm" })
            if (new FileInfo(DatabasePath + suffix).LinkTarget is not null)
                throw new UnauthorizedAccessException();
    }

    internal IDisposable Acquire(ConversationStore? store = null)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (store is not null && !ReferenceEquals(Store, store))
                throw new InvalidOperationException("Store is not owned by this host.");
            active++;
            return new Lease(this);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            if (active == 0) ownership.Dispose();
        }
    }

    private void Release()
    {
        lock (gate)
        {
            active--;
            if (disposed && active == 0) ownership.Dispose();
        }
    }

    private sealed class Lease(ConversationHost host) : IDisposable
    {
        private ConversationHost? owner = host;
        public void Dispose() => Interlocked.Exchange(ref owner, null)?.Release();
    }
}

internal sealed class ConversationStore(ConversationHost host)
{
    private SqliteConnection Open()
    {
        host.CheckPaths();
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = host.DatabasePath, Pooling = false, ForeignKeys = true, DefaultTimeout = 2
        }.ToString());
        db.Open();
        return db;
    }

    internal void Initialize()
    {
        using var lease = host.Acquire(this);
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS entries(sequence INTEGER PRIMARY KEY, kind TEXT NOT NULL, content TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS attempts(id INTEGER PRIMARY KEY, status TEXT NOT NULL, characters INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS summaries(attempt INTEGER PRIMARY KEY REFERENCES attempts(id), text TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS sources(attempt INTEGER NOT NULL REFERENCES summaries(attempt),
                sequence INTEGER NOT NULL REFERENCES entries(sequence), PRIMARY KEY(attempt, sequence));
            """;
        command.ExecuteNonQuery();
    }

    internal void Append(ConversationEntryKind kind, string content)
    {
        using var lease = host.Acquire(this);
        ArgumentException.ThrowIfNullOrWhiteSpace(content);
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "INSERT INTO entries(kind, content) VALUES ($kind, $content)";
        command.Parameters.AddWithValue("$kind", kind.ToString());
        command.Parameters.AddWithValue("$content", content);
        command.ExecuteNonQuery();
    }

    internal IReadOnlyList<ConversationEntry> Entries()
    {
        using var lease = host.Acquire(this);
        using var db = Open();
        using var command = db.CreateCommand();
        return ReadEntries(command);
    }

    private static IReadOnlyList<ConversationEntry> ReadEntries(SqliteCommand command)
    {
        command.Parameters.Clear();
        command.CommandText = "SELECT sequence, kind, content FROM entries ORDER BY sequence";
        using var reader = command.ExecuteReader();
        var entries = new List<ConversationEntry>();
        while (reader.Read()) entries.Add(new(reader.GetInt64(0),
            Enum.Parse<ConversationEntryKind>(reader.GetString(1)), reader.GetString(2)));
        return entries;
    }

    internal long Start(long characters, bool retry)
    {
        using var lease = host.Acquire(this);
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: false);
        using var command = db.CreateCommand();
        command.Transaction = tx;
        if (retry)
        {
            command.CommandText = "SELECT status, characters FROM attempts ORDER BY id DESC LIMIT 1";
            using var reader = command.ExecuteReader();
            if (!reader.Read() || Enum.Parse<SummaryStatus>(reader.GetString(0)) is SummaryStatus.Started or SummaryStatus.Updated
                || characters >= reader.GetInt64(1))
                throw new InvalidOperationException("Retry requires a failed attempt and a smaller request.");
        }
        command.CommandText = "INSERT INTO attempts(status, characters) VALUES ('Started', $characters); SELECT last_insert_rowid()";
        command.Parameters.AddWithValue("$characters", characters);
        var id = (long)(command.ExecuteScalar() ?? throw new InvalidOperationException());
        tx.Commit();
        return id;
    }

    internal void MarkInterrupted()
    {
        using var lease = host.Acquire(this);
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "UPDATE attempts SET status = 'Interrupted' WHERE status = 'Started'";
        command.ExecuteNonQuery();
    }

    internal SummaryStatus? LatestStatus()
    {
        using var lease = host.Acquire(this);
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT status FROM attempts ORDER BY id DESC LIMIT 1";
        return command.ExecuteScalar() is string status ? Enum.Parse<SummaryStatus>(status) : null;
    }

    internal SummaryStatus Finish(long id, SummaryStatus status, string? text, IReadOnlyList<long> sources)
    {
        using var lease = host.Acquire(this);
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: false);
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "SELECT status, id = (SELECT MAX(id) FROM attempts) FROM attempts WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read() || reader.GetString(0) != nameof(SummaryStatus.Started))
                throw new InvalidOperationException("Attempt is not active.");
            if (reader.GetInt64(1) == 0) status = SummaryStatus.Superseded;
        }
        if (status == SummaryStatus.Updated)
        {
            command.CommandText = "SELECT sequence FROM sources WHERE attempt = (SELECT MAX(attempt) FROM summaries)";
            var covered = sources.ToHashSet();
            using var reader = command.ExecuteReader();
            while (reader.Read())
                if (!covered.Contains(reader.GetInt64(0))) status = SummaryStatus.Partial;
        }
        command.CommandText = "UPDATE attempts SET status = $status WHERE id = $id AND status = 'Started'";
        command.Parameters.AddWithValue("$status", status.ToString());
        if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("Attempt changed.");
        if (status == SummaryStatus.Updated)
        {
            command.CommandText = "INSERT INTO summaries(attempt, text) VALUES ($id, $text)";
            command.Parameters.AddWithValue("$text", text ?? throw new InvalidOperationException());
            command.ExecuteNonQuery();
            command.CommandText = "INSERT INTO sources(attempt, sequence) VALUES ($id, $sequence)";
            var sequence = command.Parameters.Add("$sequence", SqliteType.Integer);
            foreach (var source in sources)
            {
                sequence.Value = source;
                command.ExecuteNonQuery();
            }
        }
        tx.Commit();
        return status;
    }

    internal ConversationSummary? CurrentSummary()
    {
        using var lease = host.Acquire(this);
        using var db = Open();
        using var command = db.CreateCommand();
        return ReadSummary(command);
    }

    private static ConversationSummary? ReadSummary(SqliteCommand command)
    {
        command.CommandText = "SELECT attempt, text FROM summaries ORDER BY attempt DESC LIMIT 1";
        long id;
        string text;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read()) return null;
            id = reader.GetInt64(0);
            text = reader.GetString(1);
        }
        command.CommandText = "SELECT sequence FROM sources WHERE attempt = $id ORDER BY sequence";
        command.Parameters.AddWithValue("$id", id);
        using var rows = command.ExecuteReader();
        var sources = new List<long>();
        while (rows.Read()) sources.Add(rows.GetInt64(0));
        return new(text, id, sources);
    }

    internal ConversationContext NextTurn(Action? afterSummaryRead = null)
    {
        using var lease = host.Acquire(this);
        using var db = Open();
        using var transaction = db.BeginTransaction(deferred: true);
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        var summary = ReadSummary(command);
        afterSummaryRead?.Invoke();
        var covered = summary?.Sources.ToHashSet() ?? [];
        var entries = ReadEntries(command);
        transaction.Commit();
        return new(summary, entries.Where(e => e.Kind is ConversationEntryKind.User or ConversationEntryKind.Assistant)
            .Where(e => !covered.Contains(e.Sequence)).ToArray(),
            entries.Where(e => e.Kind == ConversationEntryKind.Pin).ToArray(),
            entries.Where(e => e.Kind == ConversationEntryKind.ToolResult).ToArray());
    }
}

internal sealed class ConversationRecovery
{
    private readonly ConversationHost host;
    private readonly ISummaryGenerator generator;
    private readonly TimeSpan timeout;
    private readonly List<Task> cleanup = [];

    internal ConversationRecovery(ConversationHost host, ISummaryGenerator generator, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(generator);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        if (timeout.TotalMilliseconds > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(timeout));
        this.host = host;
        this.generator = generator;
        this.timeout = timeout;
    }

    internal Task WhenIdleAsync()
    {
        lock (cleanup) return Task.WhenAll(cleanup.ToArray());
    }

    internal Task<SummaryOutcome> SummarizeAsync(CancellationToken token) =>
        Task.Run(() => RunAsync(Build(null, null), token, false), token);

    internal Task<SummaryOutcome> RetryAsync(IReadOnlyCollection<long> selection, long maxCharacters, CancellationToken token) =>
        Task.Run(() => RunAsync(Build(selection, maxCharacters), token, true), token);

    private SummaryRequest Build(IReadOnlyCollection<long>? selection, long? maxCharacters)
    {
        var entries = host.Store.Entries();
        var selected = selection?.ToHashSet();
        var messages = entries.Where(e => e.Kind is ConversationEntryKind.User or ConversationEntryKind.Assistant)
            .Where(e => selected is null || selected.Contains(e.Sequence)).ToArray();
        if (selection is not null && (selected is null || selected.Count == 0 ||
            selected.Count != selection.Count || messages.Length != selected.Count))
            throw new ArgumentException("Select distinct existing messages.");
        var request = new SummaryRequest(messages, entries.Where(e => e.Kind == ConversationEntryKind.Pin).ToArray(),
            entries.Where(e => e.Kind == ConversationEntryKind.ToolResult).ToArray());
        if (maxCharacters is not null && request.Characters > maxCharacters)
            throw new ArgumentException("Selected input exceeds its character limit.");
        return request;
    }

    private async Task<SummaryOutcome> RunAsync(SummaryRequest request, CancellationToken token, bool retry)
    {
        using var operation = host.Acquire();
        token.ThrowIfCancellationRequested();
        if (!await host.Slots.WaitAsync(0, token).ConfigureAwait(false))
            return new(SummaryStatus.Busy, host.Store.CurrentSummary());
        IDisposable generatorLease;
        try { generatorLease = host.Acquire(); }
        catch { host.Slots.Release(); throw; }
        long id;
        try { id = host.Store.Start(request.Characters, retry); }
        catch { generatorLease.Dispose(); host.Slots.Release(); throw; }
        var source = new CancellationTokenSource();
        long started = Stopwatch.GetTimestamp();
        var work = Task.Run(async () =>
        {
            try
            {
                source.Token.ThrowIfCancellationRequested();
                return await generator.GenerateAsync(request, source.Token).ConfigureAwait(false);
            }
            finally { generatorLease.Dispose(); host.Slots.Release(); }
        });
        var status = SummaryStatus.Failed;
        bool abandoned = false;
        SummaryResponse? response = null;
        try
        {
            response = await work.WaitAsync(timeout, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (Stopwatch.GetElapsedTime(started) >= timeout) throw new TimeoutException();
            status = response.Completion switch
            {
                SummaryCompletion.Truncated => SummaryStatus.Truncated,
                SummaryCompletion.Unknown => SummaryStatus.Unknown,
                SummaryCompletion.Complete when string.IsNullOrWhiteSpace(response.Text) => SummaryStatus.Empty,
                SummaryCompletion.Complete => SummaryStatus.Updated,
                _ => SummaryStatus.Unknown
            };
        }
        catch (TimeoutException) { status = SummaryStatus.TimedOut; abandoned = true; }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { status = SummaryStatus.Cancelled; abandoned = true; }
        catch (OperationCanceledException) { status = SummaryStatus.Failed; }
        catch
        {
            host.Store.Finish(id, SummaryStatus.Failed, null, []);
            throw;
        }
        finally
        {
            if (abandoned || !work.IsCompleted)
            {
                var release = CancelAndDisposeAsync(source, work);
                _ = release.ContinueWith(static task => { _ = task.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                lock (cleanup)
                {
                    cleanup.RemoveAll(task => task.IsCompletedSuccessfully);
                    cleanup.Add(release);
                }
            }
            else source.Dispose();
        }
        bool cancelled = status == SummaryStatus.Cancelled;
        status = host.Store.Finish(id, status, response?.Text, request.All.Select(e => e.Sequence).ToArray());
        if (cancelled) throw new OperationCanceledException(token);
        return new(status, host.Store.CurrentSummary());
    }

    private static async Task CancelAndDisposeAsync(CancellationTokenSource source, Task work)
    {
        try
        {
            var cancellation = work.IsCompleted ? Task.CompletedTask : source.CancelAsync();
            var completion = Task.WhenAll(cancellation, ObserveGeneratorAsync(work, source.Token));
            try { await completion.ConfigureAwait(false); }
            catch when (completion.IsFaulted)
            {
                var errors = completion.Exception ?? throw new InvalidOperationException("Cleanup fault was unavailable.");
                if (errors.InnerExceptions.Count == 1) ExceptionDispatchInfo.Capture(errors.InnerExceptions[0]).Throw();
                throw errors;
            }
        }
        finally { source.Dispose(); }
    }

    private static async Task ObserveGeneratorAsync(Task work, CancellationToken token)
    {
        try { await work.ConfigureAwait(false); }
        catch (OperationCanceledException error) when (token.IsCancellationRequested && error.CancellationToken == token)
        {
            return;
        }
    }
}
