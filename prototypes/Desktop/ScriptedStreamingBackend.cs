using Microsoft.Extensions.AI;

namespace Desktop;

internal enum StreamingScenario { Complete, Timeout, Unavailable, Failure }

// Script selection is independent of prompt content. No model or tool is invoked.
internal sealed class ScriptedStreamingBackend : IStreamingBackend
{
    internal const string ScenarioKey = "SyntheticScenario";
    internal const string ModelName = "Orsetto-Demo";

    public async Task RunAsync(IEnumerable<ChatMessage> messages, ChatOptions? options,
        Func<ChatResponseUpdate, ValueTask> publish, CancellationToken cancellationToken)
    {
        var scenario = (StreamingScenario)options!.AdditionalProperties![ScenarioKey]!;
        if (scenario == StreamingScenario.Unavailable)
            throw new ModelUnavailableException(ModelName);

        foreach (var key in new[] { "First", "Second", "Third" })
        {
            await Task.Delay(900, cancellationToken);
            await publish(new ChatResponseUpdate(ChatRole.Assistant, StreamingViewModel.Text(key)));
            if (scenario == StreamingScenario.Failure) throw new InferenceFailedException();
            if (scenario == StreamingScenario.Timeout)
            {
                // Deliberately keep the slot occupied after the demo deadline or Stop.
                try { await Task.Delay(Timeout.Infinite, cancellationToken); }
                finally { await Task.Delay(3000, CancellationToken.None); }
            }
        }
    }

    public void Dispose() { }
}
