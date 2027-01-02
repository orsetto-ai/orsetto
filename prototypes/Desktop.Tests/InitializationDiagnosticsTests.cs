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
    public async Task NullCodeAndUnrecognizedDirectInnerRemainDistinct()
    {
        var inner = new FoundryLocalException("synthetic secret", FoundryLocalErrorCode.Network);
        var failure = new FoundryLocalException("synthetic secret", inner);
        Dictionary<string, double> result = [];

        var caught = await Assert.ThrowsAsync<FoundryLocalException>(
            () => InitializationDiagnostics.CreateAsync(() => Task.FromException(failure), result));

        Assert.Same(failure, caught);
        Assert.Equal(0, result["sdk_error_category"]);
        Assert.Equal(4, result["managed_error_category"]);
        Assert.Equal(2, result.Count);
        Assert.DoesNotContain("synthetic secret", JsonSerializer.Serialize(result));
    }

    [Fact]
    public Task MissingNativeLibraryIsAClassifiedDirectInnerException() =>
        AssertDirectInnerCategory(new DllNotFoundException("synthetic secret"), 1);

    [Fact]
    public Task MissingEntryPointIsAClassifiedDirectInnerException() =>
        AssertDirectInnerCategory(new EntryPointNotFoundException("synthetic secret"), 2);

    [Fact]
    public Task InvalidBinaryFormatIsAClassifiedDirectInnerException() =>
        AssertDirectInnerCategory(new BadImageFormatException("synthetic secret"), 3);

    [Fact]
    public Task NestedExceptionsAreNotTraversed() =>
        AssertDirectInnerCategory(new TypeInitializationException("synthetic secret",
            new DllNotFoundException("synthetic secret")), 4);

    [Fact]
    public async Task MissingInnerExceptionHasItsOwnCategory()
    {
        var failure = new FoundryLocalException("synthetic secret");
        Dictionary<string, double> result = [];

        var caught = await Assert.ThrowsAsync<FoundryLocalException>(
            () => InitializationDiagnostics.CreateAsync(() => Task.FromException(failure), result));

        Assert.Same(failure, caught);
        Assert.Equal(0, result["sdk_error_category"]);
        Assert.Equal(0, result["managed_error_category"]);
        Assert.Equal(2, result.Count);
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

    private static async Task AssertDirectInnerCategory(Exception inner, int category)
    {
        var failure = new FoundryLocalException("synthetic secret", inner);
        Dictionary<string, double> result = [];

        var caught = await Assert.ThrowsAsync<FoundryLocalException>(
            () => InitializationDiagnostics.CreateAsync(() => Task.FromException(failure), result));

        Assert.Same(failure, caught);
        Assert.Equal(0, result["sdk_error_category"]);
        Assert.Equal(category, result["managed_error_category"]);
        Assert.Equal(2, result.Count);
        Assert.DoesNotContain("synthetic secret", JsonSerializer.Serialize(result));
    }
}
