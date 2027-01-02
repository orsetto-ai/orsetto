namespace Desktop.Tests;

internal static class PrototypeTestProcess
{
    private static async Task Main(string[] args)
    {
        if (args is ["handle-continuity-observer", var observerFixture])
        {
            HandleContinuityTests.RunObserverChild(observerFixture);
            return;
        }
        if (args is ["handle-continuity-read-sharing", var readSharingFixture])
        {
            HandleContinuityTests.RunReadSharingChild(readSharingFixture);
            return;
        }
        if (args is ["handle-continuity", var fixture])
        {
            HandleContinuityTests.RunChild(fixture);
            return;
        }
        if (args is ["conversation-owner", var ownerDirectory])
        {
            using var host = new ConversationHost(ownerDirectory);
            Console.WriteLine("owned");
            Console.Out.Flush();
            Console.ReadLine();
            return;
        }
        if (args is ["conversation", var directory])
        {
            using var host = new ConversationHost(directory);
            var recovery = new ConversationRecovery(host, new PausedGenerator(), TimeSpan.FromMinutes(1));
            await recovery.SummarizeAsync(default);
            return;
        }
        await JournalTests.Main(args);
    }

    private sealed class PausedGenerator : ISummaryGenerator
    {
        public Task<SummaryResponse> GenerateAsync(SummaryRequest request, CancellationToken token)
        {
            Console.WriteLine("generating");
            Console.Out.Flush();
            return new TaskCompletionSource<SummaryResponse>(TaskCreationOptions.RunContinuationsAsynchronously).Task;
        }
    }
}
