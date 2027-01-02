using System.Diagnostics;
using Microsoft.AI.Foundry.Local;
using Xunit;

namespace Desktop.Tests;

public sealed class OfflineInferenceHandoffTests
{
    [Fact]
    public Task MissingNativeLibraryIsSerializedAndAcceptedByPython() =>
        AssertFailureHandoff(
            new FoundryLocalException("synthetic secret",
                new DllNotFoundException("synthetic secret")),
            """{"passed":0,"stage":5,"error":4,"sdk_error_category":0,"managed_error_category":1}""");

    [Fact]
    public Task KnownSdkErrorIsSerializedAndAcceptedByPython() =>
        AssertFailureHandoff(
            new FoundryLocalException("synthetic secret", FoundryLocalErrorCode.Network),
            """{"passed":0,"stage":5,"error":4,"sdk_error_category":7}""");

    [Fact]
    public async Task AlreadyInitializedManagerPreventsCreation()
    {
        bool createCalled = false;
        string? json = null;

        int exitCode = await global::Program.ExecuteAsync(
            result => global::Program.RunNative(result, () => true, () =>
            {
                createCalled = true;
                return Task.CompletedTask;
            }),
            value => json = value);

        Assert.Equal(1, exitCode);
        Assert.False(createCalled);
        Assert.Equal("""{"passed":0,"stage":5,"error":1}""", json);
    }

    private static async Task AssertFailureHandoff(FoundryLocalException failure, string expected)
    {
        int createCalls = 0;
        string? json = null;

        int exitCode = await global::Program.ExecuteAsync(
            result => global::Program.RunNative(result, () => false, () =>
            {
                createCalls++;
                return Task.FromException(failure);
            }),
            value => json = value);

        Assert.Equal(1, exitCode);
        Assert.Equal(1, createCalls);
        string serialized = Assert.IsType<string>(json);
        Assert.DoesNotContain("synthetic secret", serialized);

        string proofDirectory = Path.Combine(AppContext.BaseDirectory, "OfflineInference");
        ProcessStartInfo start = new(OperatingSystem.IsWindows() ? "python" : "python3")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        start.ArgumentList.Add("-I");
        start.ArgumentList.Add("-B");
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("""
            import io, json, sys, tarfile
            def no_network(event, args):
                if event.startswith("socket."):
                    raise RuntimeError("Network is forbidden in this test.")
            sys.addaudithook(no_network)
            sys.path.insert(0, sys.argv[1])
            import run
            data = sys.stdin.buffer.read()
            buffer = io.BytesIO()
            with tarfile.open(fileobj=buffer, mode="w") as archive:
                entry = tarfile.TarInfo("result.json")
                entry.size = len(data)
                archive.addfile(entry, io.BytesIO(data))
            if run.read_result(buffer.getvalue(), True) != json.loads(sys.argv[2]):
                raise ValueError("Unexpected proof result.")
            print("validated")
            """);
        start.ArgumentList.Add(proofDirectory);
        start.ArgumentList.Add(expected);

        using Process process = Process.Start(start)
            ?? throw new InvalidOperationException("Could not start Python.");
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
        try
        {
            await process.StandardInput.WriteAsync(serialized);
            process.StandardInput.Close();
            Task<string> stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            Task<string> stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            Assert.True(process.ExitCode == 0, await stderr);
            Assert.Equal("validated", (await stdout).Trim());
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
    }
}
