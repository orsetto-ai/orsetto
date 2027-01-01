using Microsoft.Data.Sqlite;

namespace Desktop.Tests;

// Test only: path checks do not defend against aliases or substitution.
internal sealed class ConversationHost : ConversationSession
{
    internal string DirectoryPath { get; }
    internal string DatabasePath => Path.Combine(DirectoryPath, "conversation.sqlite");

    internal ConversationHost(string directory) : base(Claim(directory, out var fullPath))
    {
        DirectoryPath = fullPath;
        Initialize();
        try { Store.MarkInterrupted(); }
        catch { Dispose(); throw; }
    }

    private static FileStream Claim(string directory, out string fullPath)
    {
        if (!Path.IsPathFullyQualified(directory)) throw new UnauthorizedAccessException();
        fullPath = Path.GetFullPath(directory);
        var database = Path.Combine(fullPath, "conversation.sqlite");
        CheckPaths(fullPath, database);
        return new FileStream(database + ".owner", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private static void CheckPaths(string path, string database)
    {
        for (var directory = new DirectoryInfo(path); directory is not null; directory = directory.Parent)
            if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new UnauthorizedAccessException();
        foreach (var suffix in new[] { "", ".owner", "-journal", "-wal", "-shm" })
            if (new FileInfo(database + suffix).LinkTarget is not null)
                throw new UnauthorizedAccessException();
    }

    internal override string ConnectionString
    {
        get
        {
            CheckPaths(DirectoryPath, DatabasePath);
            return new SqliteConnectionStringBuilder
            {
                DataSource = DatabasePath, Pooling = false, ForeignKeys = true, DefaultTimeout = 2
            }.ToString();
        }
    }
}
