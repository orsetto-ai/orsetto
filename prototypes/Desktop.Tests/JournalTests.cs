using System.Diagnostics;
using Xunit;

namespace Desktop.Tests;

public sealed class JournalTests : IDisposable
{
    private const string Proposal = "Pending\r\nStopped\nDecisions: café 🐻\n\n";
    private readonly string directory = Path.GetFullPath(Guid.NewGuid().ToString("N"));
    private string Destination => Path.Combine(directory, "selected", "weekly-report.md");

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
    }

    [Fact]
    public async Task CancelBeforeCommitRollsBackBothEventAndSummary()
    {
        using var source = new CancellationTokenSource();
        var journal = new DraftJournal(directory);
        var run = await journal.BeginAsync(Destination, default);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            journal.FinishAsync(run.Id, RunEvent.Pending, Proposal, source.Token, source.Cancel));
        var recovered = await new DraftJournal(directory).RecoverAsync(default);
        Assert.Equal(new[] { RunEvent.Drafting }, recovered!.Events);
        Assert.Null(recovered.Draft);
        await journal.FinishAsync(run.Id, RunEvent.Pending, Proposal, default);
        await Assert.ThrowsAsync<InvalidTransitionException>(() =>
            journal.FinishAsync(run.Id, RunEvent.Stopped, null, default));
        recovered = await new DraftJournal(directory).RecoverAsync(default);
        Assert.Equal(new[] { RunEvent.Drafting, RunEvent.Pending }, recovered!.Events);
        Assert.Equal(Proposal, recovered.Draft);
    }

    [Theory]
    [InlineData("before")]
    [InlineData("after")]
    public async Task ForcedExitRecoversOnlyCommittedEventsTwice(string checkpoint)
    {
        var run = await new DraftJournal(directory).BeginAsync(Destination, default);
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            ArgumentList = { typeof(JournalTests).Assembly.Location, directory, run.Id.ToString(), checkpoint }
        };
        using var child = Process.Start(start)!;
        try
        {
            Assert.Equal(checkpoint, await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)));
            Assert.False(child.HasExited);
        }
        finally
        {
            if (!child.HasExited) child.Kill();
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }

        for (int i = 0; i < 2; i++)
        {
            var recovered = await new DraftJournal(directory).RecoverAsync(default);
            Assert.Equal(run.Id, recovered!.Id);
            Assert.Equal(Destination, recovered.Destination);
            RunEvent[] expected = checkpoint == "after"
                ? [RunEvent.Drafting, RunEvent.Pending] : [RunEvent.Drafting];
            Assert.Equal(expected, recovered.Events);
            Assert.Equal(checkpoint == "after" ? Proposal : null, recovered.Draft);
            Assert.False(File.Exists(Destination));
        }
    }

    // Only the child executable enters here; the test runner discovers tests via the adapter.
    internal static async Task Main(string[] args)
    {
        if (args is not [var directory, var id, "before" or "after"]) return;
        var journal = new DraftJournal(directory);
        await journal.FinishAsync(Guid.Parse(id), RunEvent.Pending, Proposal, default,
            args[2] == "before" ? Pause : null);
        if (args[2] == "after") Pause();

        void Pause()
        {
            Console.WriteLine(args[2]);
            Console.Out.Flush();
            Console.ReadLine();
        }
    }
}
