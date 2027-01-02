using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Orsetto.Desktop.Hosting;

namespace Orsetto.Desktop.Tests;

internal sealed class SyntheticJobService(string databasePath) : BackgroundService, IRecoverableWork
{
    private readonly CancellationTokenSource work = new();
    public TaskCompletionSource JobStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool JobCanceled { get; private set; }
    public int Saves { get; private set; }
    public bool IsDisposed { get; private set; }

    public static string? ReadCheckpoint(string databasePath)
    {
        using var connection = Open(databasePath);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT state FROM checkpoint WHERE job = 'synthetic-job'";
        return (string?)command.ExecuteScalar();
    }

    public async Task CancelWorkAsync(CancellationToken cancellationToken)
    {
        await work.CancelAsync();
        if (ExecuteTask is { } running) await running.WaitAsync(cancellationToken);
    }

    public async Task<bool> SaveRecoveryPointAsync(CancellationToken cancellationToken)
    {
        Saves++;
        await using var connection = Open(databasePath);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS checkpoint (job TEXT PRIMARY KEY, state TEXT NOT NULL);
            INSERT OR REPLACE INTO checkpoint (job, state) VALUES ('synthetic-job', $state);
            """;
        command.Parameters.AddWithValue("$state", JobCanceled ? "interrupted" : "running");
        await command.ExecuteNonQueryAsync(cancellationToken);
        return true;
    }

    public override void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        base.Dispose();
        work.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, work.Token);
        JobStarted.SetResult();
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try { await pending.Task.WaitAsync(linked.Token); }
        catch (OperationCanceledException) when (linked.IsCancellationRequested) { JobCanceled = true; }
    }

    private static SqliteConnection Open(string databasePath)
    {
        var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }
}
