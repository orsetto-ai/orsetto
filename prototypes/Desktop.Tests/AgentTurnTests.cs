using Microsoft.Extensions.AI;
using Xunit;
using static Desktop.Tests.AgentTurnFixture;

namespace Desktop.Tests;

public sealed class AgentTurnTests
{
    private static Grant Allowed() => new(Workspace, Note, true);
    private static ChatResponse Reply(params AIContent[] contents) =>
        new(new ChatMessage(ChatRole.Assistant, contents));
    private static FunctionCallContent Call(string id = "call-1", string name = Tool,
        IDictionary<string, object?>? args = null) =>
        new(id, name, args ?? new Dictionary<string, object?> { ["note"] = Note });

    [Fact]
    public async Task ValidCallIsBoundDispatchedAndFollowedByActualResult()
    {
        using var client = new ScriptedClient(Reply(Call()), Reply(new TextContent("Done.")));

        var result = await RunAsync(client, Allowed(), 2, default);

        Assert.Equal(Status.Success, result.Status);
        Assert.Equal("Done.", result.Text);
        var receipt = Assert.Single(result.Receipts);
        Assert.Equal(new Receipt("call-1", Workspace, Note, Contents), receipt);
        Assert.Equal(1, client.ReadCount);
        Assert.Equal(2, client.Requests.Count);
        var first = client.Requests[0];
        Assert.Equal(Agent, client.BoundAgentName);
        Assert.Equal(Model, first.Options?.ModelId);
        Assert.Equal(Instructions, first.Options?.Instructions);
        Assert.Contains(first.Messages, m => m.Text.Contains(Workspace, StringComparison.Ordinal));
        var offered = Assert.Single(first.Options!.Tools!);
        Assert.IsAssignableFrom<AIFunctionDeclaration>(offered);
        Assert.IsNotAssignableFrom<AIFunction>(offered);
        Assert.Equal(Tool, offered.Name);
        Assert.Contains(client.Requests[1].Messages,
            m => m.Contents.OfType<FunctionResultContent>().Any(c => c.CallId == receipt.CallId && Equals(c.Result, receipt.Result)));
    }

    public static IEnumerable<object[]> InvalidCalls()
    {
        yield return [Call(name: "not_offered")];
        yield return [Call(name: Tool.ToUpperInvariant())];
        yield return [Call(id: "")];
        yield return [Call(args: new Dictionary<string, object?>())];
        yield return [Call(args: new Dictionary<string, object?> { ["note"] = 42 })];
        yield return [Call(args: new Dictionary<string, object?> { ["note"] = "other" })];
        yield return [Call(args: new Dictionary<string, object?> { ["note"] = Note, ["extra"] = true })];
        yield return [Call(args: new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["NOTE"] = Note })];
        yield return [new FunctionCallContent("call-1", Tool, null)];
        yield return [new FunctionCallContent("call-1", Tool, new Dictionary<string, object?> { ["note"] = Note }) { InformationalOnly = true }];
        yield return [new FunctionCallContent("call-1", Tool, new Dictionary<string, object?> { ["note"] = Note }) { Exception = new FormatException() }];
    }

    [Theory]
    [MemberData(nameof(InvalidCalls))]
    public async Task InvalidCallNeverInvokesTool(FunctionCallContent call)
    {
        using var client = new ScriptedClient(Reply(call));
        var result = await RunAsync(client, Allowed(), 2, default);
        Assert.Equal(Status.Invalid, result.Status);
        Assert.Empty(result.Receipts);
        Assert.Equal(0, client.ReadCount);
        Assert.Single(client.Requests);
    }

    [Fact]
    public async Task MultipleCallsAreRejectedBeforeAnyInvocation()
    {
        using var client = new ScriptedClient(Reply(Call(), Call("call-2", "not_offered")));
        var result = await RunAsync(client, Allowed(), 2, default);
        Assert.Equal(Status.Invalid, result.Status);
        Assert.Empty(result.Receipts);
    }

    [Fact]
    public async Task MixedTextAndCallAreRejectedBeforeAnyInvocation()
    {
        using var client = new ScriptedClient(Reply(new TextContent("pretend result"), Call()));
        var result = await RunAsync(client, Allowed(), 2, default);
        Assert.Equal(Status.Invalid, result.Status);
        Assert.Empty(result.Receipts);
        Assert.Equal(0, client.ReadCount);
    }

    [Theory]
    [InlineData(false, Workspace, Note)]
    [InlineData(true, "different-workspace", Note)]
    [InlineData(true, Workspace, "different-note")]
    public async Task GrantIsCheckedAtAction(bool allowed, string workspace, string note)
    {
        using var client = new ScriptedClient(Reply(Call()));
        var result = await RunAsync(client, new Grant(workspace, note, allowed), 2, default);
        Assert.Equal(Status.Denied, result.Status);
        Assert.Empty(result.Receipts);
        Assert.Equal(0, client.ReadCount);
    }

    [Fact]
    public async Task RepeatedCallIdIsRejectedWithoutSecondInvocation()
    {
        using var client = new ScriptedClient(Reply(Call()), Reply(Call()));
        var result = await RunAsync(client, Allowed(), 3, default);
        Assert.Equal(Status.Invalid, result.Status);
        Assert.Single(result.Receipts);
        Assert.Equal(2, client.Requests.Count);
    }

    [Fact]
    public async Task RepeatedDistinctCallsStopAtBudget()
    {
        using var client = new ScriptedClient(Reply(Call()), Reply(Call("call-2")), Reply(Call("call-3")));
        var result = await RunAsync(client, Allowed(), 2, default);
        Assert.Equal(Status.BudgetExhausted, result.Status);
        Assert.Equal(2, result.Receipts.Count);
        Assert.Equal(2, client.Requests.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task EmptyOutputIsNotSuccess(string text)
    {
        using var client = new ScriptedClient(Reply(new TextContent(text)));
        var result = await RunAsync(client, Allowed(), 1, default);
        Assert.Equal(Status.Empty, result.Status);
        Assert.Empty(result.Receipts);
    }

    [Fact]
    public async Task FabricatedToolResultTextDoesNotCreateReceipt()
    {
        using var client = new ScriptedClient(Reply(new TextContent("read_synthetic_note: Synthetic note contents.")));
        var result = await RunAsync(client, Allowed(), 1, default);
        Assert.Equal(Status.MissingTool, result.Status);
        Assert.Empty(result.Receipts);
        Assert.Equal(0, client.ReadCount);
    }

    [Fact]
    public async Task CancellationIsPropagatedBeforeDispatch()
    {
        using var client = new ScriptedClient(Reply(Call()));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(client, Allowed(), 2, cancellation.Token));
        Assert.Empty(client.Requests);
    }

    [Fact]
    public async Task CancellationAfterModelResponsePreventsAction()
    {
        using var cancellation = new CancellationTokenSource();
        using var client = new ScriptedClient(Reply(Call())) { BeforeResponse = cancellation.Cancel };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(client, Allowed(), 2, cancellation.Token));
        Assert.Single(client.Requests);
        Assert.Equal(0, client.ReadCount);
    }

    [Fact]
    public async Task MissingToolCallAndTextIsEmpty()
    {
        using var client = new ScriptedClient(Reply());
        var result = await RunAsync(client, Allowed(), 1, default);
        Assert.Equal(Status.Empty, result.Status);
        Assert.Empty(result.Receipts);
    }

    [Fact]
    public async Task ClientFailureIsNotReportedAsSuccess()
    {
        using var client = new ScriptedClient();
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(client, Allowed(), 2, default));
    }
}
