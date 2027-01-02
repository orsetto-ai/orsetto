using System.Text.Json;
using Microsoft.AI.Foundry.Local;
using Xunit;

namespace Desktop.Tests;

public sealed class InitializationDiagnosticsTests
{
    [Theory]
    [InlineData(FoundryLocalErrorCode.Ok, 1)]
    [InlineData(FoundryLocalErrorCode.NotImplemented, 2)]
    [InlineData(FoundryLocalErrorCode.Internal, 3)]
    [InlineData(FoundryLocalErrorCode.InvalidArgument, 4)]
    [InlineData(FoundryLocalErrorCode.InvalidUsage, 5)]
    [InlineData(FoundryLocalErrorCode.OperationCancelled, 6)]
    [InlineData(FoundryLocalErrorCode.Network, 7)]
    [InlineData((FoundryLocalErrorCode)(-1), 8)]
    [InlineData((FoundryLocalErrorCode)99999, 8)]
    public async Task KnownCodesAreMappedAndUnknownCodesAreCollapsed(
        FoundryLocalErrorCode code, int category)
    {
        var failure = new FoundryLocalException("synthetic secret", code);
        Dictionary<string, double> result = [];

        var caught = await Assert.ThrowsAsync<FoundryLocalException>(
            () => InitializationDiagnostics.CreateAsync(() => Task.FromException(failure), result));

        Assert.Same(failure, caught);
        Assert.Equal(category, result["sdk_error_category"]);
        Assert.Single(result);
        Assert.DoesNotContain("synthetic secret", JsonSerializer.Serialize(result));
    }

    [Fact]
    public async Task NullCodeRemainsDistinctAndInnerExceptionsAreNotInspected()
    {
        var inner = new FoundryLocalException("synthetic secret", FoundryLocalErrorCode.Network);
        var failure = new FoundryLocalException("synthetic secret", inner);
        Dictionary<string, double> result = [];

        var caught = await Assert.ThrowsAsync<FoundryLocalException>(
            () => InitializationDiagnostics.CreateAsync(() => Task.FromException(failure), result));

        Assert.Same(failure, caught);
        Assert.Equal(0, result["sdk_error_category"]);
        Assert.Single(result);
        Assert.DoesNotContain("synthetic secret", JsonSerializer.Serialize(result));
    }

    [Fact]
    public async Task OtherExceptionsAreRethrownWithoutDiagnostics()
    {
        var inner = new FoundryLocalException("synthetic secret", FoundryLocalErrorCode.Network);
        var failure = new InvalidOperationException("synthetic secret", inner);
        Dictionary<string, double> result = [];

        var caught = await Assert.ThrowsAsync<InvalidOperationException>(
            () => InitializationDiagnostics.CreateAsync(() => Task.FromException(failure), result));

        Assert.Same(failure, caught);
        Assert.Empty(result);
    }

    [Fact]
    public async Task SuccessfulInitializationDoesNotAddDiagnostics()
    {
        Dictionary<string, double> result = [];

        await InitializationDiagnostics.CreateAsync(() => Task.CompletedTask, result);

        Assert.Empty(result);
    }
}
