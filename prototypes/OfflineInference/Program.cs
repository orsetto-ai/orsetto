using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Desktop;
using Microsoft.AI.Foundry.Local;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

internal static class Program
{
    private const string ResultPath = "/state/result.json";
    private const string ModelId = "orsetto-tiny-eos15-generic-cpu:1";
    private const string FirstPrompt = "[user]Fixed prompt.[assistant]";
    private const int EosToken = 15;
    private const int OutputBudget = 40;

    private enum ProofStage
    {
        Guards, Positive, Confinement, Completed, Fixture, Initialization,
        Model, FirstTurn, SecondTurn, Cancellation, Timeout, Unavailable, ModelCleanup
    }

    private enum ProofError { None, Condition, Cancellation, Timeout, Runtime }

    private static Task<int> Main(string[] args) =>
        ExecuteAsync(result => Run(args, result), json => File.WriteAllText(ResultPath, json));

    internal static async Task<int> ExecuteAsync(
        Func<Dictionary<string, double>, Task> run, Action<string> writeResult)
    {
        Dictionary<string, double> result = new() { ["passed"] = 0, ["stage"] = 0, ["error"] = 0 };
        try
        {
            await run(result);
            result["passed"] = 1;
        }
        catch (Exception failure)
        {
            // Provider exceptions and native diagnostics must never leave the container.
            result["passed"] = 0;
            result["error"] = (double)(failure switch
            {
                TimeoutException => ProofError.Timeout,
                OperationCanceledException => ProofError.Cancellation,
                InvalidOperationException => ProofError.Condition,
                _ => ProofError.Runtime
            });
        }
        try
        {
            writeResult(JsonSerializer.Serialize(result));
        }
        catch (Exception)
        {
            return 2;
        }
        return result["passed"] == 1 ? 0 : 1;
    }

    private static async Task Run(string[] args, Dictionary<string, double> result)
    {
        Require(OperatingSystem.IsLinux() && args.Length == 1);
        Require(Environment.GetEnvironmentVariable("ORSETTO_OFFLINE_PROOF") == "1");
        Directory.CreateDirectory("/state/tmp");
        ValidateFilesystem();
        if (args[0] == "--positive")
        {
            result["stage"] = (double)ProofStage.Positive;
            await PositiveControls();
        }
        else
        {
            Require(args[0] is "--offline" or "--trained" or "--agent");
            result["stage"] = (double)ProofStage.Confinement;
            await ValidateConfinement();
            result["stage"] = (double)ProofStage.Fixture;
            if (args[0] is "--trained" or "--agent")
            {
                TrainedProof.ValidateAssets("/model");
                if (args[0] == "--agent") await LocalAgentProof.RunAsync(result);
                else await TrainedProof.RunAsync(result);
            }
            else
            {
                ValidateFixture();
                await RunNative(result);
            }
            result["stage"] = (double)ProofStage.Completed;
        }
    }

    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Proof condition failed.");
    }

    private static void ValidateFilesystem()
    {
        Require(Environment.UserName != "root");
        foreach (string path in new[]
        {
            "/var/run/docker.sock", "/run/dbus/system_bus_socket",
            "/run/systemd/resolve/io.systemd.Resolve", "/run/nscd/socket"
        })
        {
            Require(!Path.Exists(path));
            using Socket broker = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                broker.Connect(new UnixDomainSocketEndPoint(path));
                throw new InvalidOperationException("Unexpected broker.");
            }
            catch (SocketException error) when (error.SocketErrorCode == SocketError.AddressNotAvailable)
            {
                // .NET maps UNIX ENOENT to AddressNotAvailable, losing the original errno.
                Require(!Path.Exists(path));
            }
        }
        string status = File.ReadAllText("/proc/self/status");
        Require(status.Split('\n').Any(line => line.StartsWith("NoNewPrivs:") && line.EndsWith("\t1")));
        foreach (string name in new[] { "CapEff:", "CapPrm:", "CapBnd:" })
            Require(status.Split('\n').Any(line => line.StartsWith(name) && line.EndsWith("0000000000000000")));
        foreach (string descriptor in Directory.GetFiles("/proc/self/fd"))
        {
            string? target = new FileInfo(descriptor).LinkTarget;
            Require(target is null || !target.StartsWith("socket:", StringComparison.Ordinal));
        }
    }

    private static async Task PositiveControls()
    {
        foreach (AddressFamily family in new[] { AddressFamily.InterNetwork, AddressFamily.InterNetworkV6 })
        {
            // IPv4-mapped IPv6 works even when Docker's none driver omits ::1.
            IPAddress address = family == AddressFamily.InterNetwork
                ? IPAddress.Loopback : IPAddress.Loopback.MapToIPv6();
            using Socket listener = new(family, SocketType.Stream, ProtocolType.Tcp);
            if (family == AddressFamily.InterNetworkV6) listener.DualMode = true;
            listener.Bind(new IPEndPoint(address, 0));
            listener.Listen(1);
            using Socket sender = new(family, SocketType.Stream, ProtocolType.Tcp);
            if (family == AddressFamily.InterNetworkV6) sender.DualMode = true;
            await sender.ConnectAsync(listener.LocalEndPoint!).WaitAsync(TimeSpan.FromSeconds(2));
            using Socket accepted = await listener.AcceptAsync().WaitAsync(TimeSpan.FromSeconds(2));
            await sender.SendAsync(new byte[] { 42 }, SocketFlags.None);
            byte[] data = new byte[1];
            Require(await accepted.ReceiveAsync(data, SocketFlags.None).WaitAsync(TimeSpan.FromSeconds(2)) == 1
                && data[0] == 42);
            using Socket receiver = new(family, SocketType.Dgram, ProtocolType.Udp);
            using Socket datagram = new(family, SocketType.Dgram, ProtocolType.Udp);
            if (family == AddressFamily.InterNetworkV6)
            {
                receiver.DualMode = true;
                datagram.DualMode = true;
            }
            receiver.Bind(new IPEndPoint(address, 0));
            datagram.SendTo(new byte[] { 42 }, receiver.LocalEndPoint!);
            Require(await receiver.ReceiveAsync(data, SocketFlags.None).WaitAsync(TimeSpan.FromSeconds(2)) == 1
                && data[0] == 42);
        }
        Require((await Dns.GetHostAddressesAsync("localhost")).Length > 0);
        string privateSocket = "/state/control.sock";
        using Socket unixListener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        unixListener.Bind(new UnixDomainSocketEndPoint(privateSocket));
        unixListener.Listen(1);
        using Socket unixSender = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        unixSender.Connect(new UnixDomainSocketEndPoint(privateSocket));
        using Socket unixAccepted = unixListener.Accept();
    }

    private static async Task ValidateConfinement()
    {
        Require(Directory.GetDirectories("/sys/class/net").Select(Path.GetFileName).SequenceEqual(new[] { "lo" }));
        Require(File.ReadAllLines("/proc/net/route").Length == 1);
        Require(File.ReadAllLines("/proc/net/ipv6_route").All(line =>
            line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[^1] == "lo"));
        Require(File.ReadAllText("/proc/self/status").Split('\n')
            .Any(line => line.StartsWith("Seccomp:") && line.EndsWith("\t2")));
        int denied = 0;
        foreach (AddressFamily family in new[] { AddressFamily.InterNetwork, AddressFamily.InterNetworkV6 })
        {
            foreach (SocketType type in new[] { SocketType.Stream, SocketType.Dgram })
            {
                try
                {
                    using Socket forbidden = new(family, type, ProtocolType.Unspecified);
                    throw new InvalidOperationException("Network socket creation permitted.");
                }
                catch (SocketException error) when (error.SocketErrorCode == SocketError.AccessDenied)
                {
                    denied++;
                }
            }
        }
        Require(denied == 4);
        try
        {
            await Dns.GetHostAddressesAsync("orsetto-offline-proof.invalid").WaitAsync(TimeSpan.FromSeconds(3));
            throw new InvalidOperationException("Unexpected DNS success.");
        }
        catch (SocketException error) when (error.SocketErrorCode is SocketError.HostNotFound
            or SocketError.TryAgain or SocketError.AccessDenied)
        {
            Require(error.NativeErrorCode != 0);
        }
        foreach (string name in new[] { "CI", "GITHUB_ACTIONS", "TF_BUILD", "HTTP_PROXY", "HTTPS_PROXY",
            "ALL_PROXY", "http_proxy", "https_proxy", "all_proxy" })
            Require(Environment.GetEnvironmentVariable(name) is null);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static async Task RunNative(Dictionary<string, double> result,
        Func<bool>? isInitialized = null, Func<Task>? create = null)
    {
        result["stage"] = (double)ProofStage.Initialization;
        Require((isInitialized is null) == (create is null));
        Require(!(isInitialized?.Invoke() ?? FoundryLocalManager.IsInitialized));
        await InitializationDiagnostics.CreateAsync(create ?? (() => FoundryLocalManager.CreateAsync(new Configuration
        {
            AppName = "orsetto-offline-proof",
            AppDataDir = "/state/app",
            ModelCacheDir = "/state/models",
            LogsDir = "/state/logs",
            DisableNonessentialTelemetry = true,
            UseSharedHost = false,
            Web = null
        }, NullLogger.Instance)), result);
        using FoundryLocalManager manager = FoundryLocalManager.Instance;
        Require(manager.Urls is null);
        result["stage"] = (double)ProofStage.Model;
        ICatalog catalog = await manager.GetCatalogAsync(CatalogType.Local);
        ModelInfoBuilder metadata = new ModelInfoBuilder()
            .SetStringProperty(ModelInfoPropertyKeys.Task, "chat-completion")
            .SetStringProperty(ModelInfoPropertyKeys.DeviceType, "CPU")
            .SetStringProperty(ModelInfoPropertyKeys.ExecutionProvider, "CPUExecutionProvider");
        IModel model = await catalog.RegisterModelAsync("/model", ModelId, metadata);
        await model.LoadAsync();
        try
        {
            ChatSession session = new(model);
            FoundryLocalStreamingBackend inference;
            try
            {
                session.SetOptions(new RequestOptions
                {
                    Search = new SearchOptions { MaxOutputTokens = OutputBudget, DoSample = false }
                });
                inference = new FoundryLocalStreamingBackend(session);
            }
            catch
            {
                session.Dispose();
                throw;
            }
            // Ownership has transferred; only the adapter may now use or dispose the session.
            RecordingBackend backend = new(inference);
            await using StreamingChatClient client = new(backend, TimeSpan.FromSeconds(15));
            result["stage"] = (double)ProofStage.FirstTurn;
            Stopwatch clock = Stopwatch.StartNew();
            string expected = Reference(FirstPrompt);
            StringBuilder output = new();
            int updates = 0;
            int terminal = 0;
            await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(
                new[] { new ChatMessage(ChatRole.User, "Fixed prompt.") }))
            {
                if (updates++ == 0) result["first_token_ms"] = clock.Elapsed.TotalMilliseconds;
                output.Append(update.Text);
                Require(expected.StartsWith(output.ToString(), StringComparison.Ordinal));
            }
            terminal++;
            await client.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Require(output.ToString() == expected && updates > 1 && terminal == 1);
            result["completion_ms"] = clock.Elapsed.TotalMilliseconds;
            result["updates"] = updates;
            result["terminal_results"] = terminal;
            result["peak_working_set_bytes"] = Process.GetCurrentProcess().PeakWorkingSet64;
            int secondUpdates = 0;
            result["stage"] = (double)ProofStage.SecondTurn;
            StringBuilder secondOutput = new();
            string secondExpected = Reference(FirstPrompt + expected + "[user]Continue.[assistant]");
            await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(
                new[]
                {
                    new ChatMessage(ChatRole.User, "Fixed prompt."),
                    new ChatMessage(ChatRole.Assistant, output.ToString()),
                    new ChatMessage(ChatRole.User, "Continue.")
                }))
            {
                if (!string.IsNullOrEmpty(update.Text)) secondUpdates++;
                secondOutput.Append(update.Text);
                Require(secondExpected.StartsWith(secondOutput.ToString(), StringComparison.Ordinal));
            }
            await client.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Require(secondUpdates > 1 && secondOutput.ToString() == secondExpected
                && backend.MaximumActive == 1);
            result["second_turn"] = 1;
        }
        finally
        {
            await UnloadModel(model, result);
        }
        result["stage"] = (double)ProofStage.Cancellation;
        await StoppedTurn(model, result, timeout: false);
        result["stage"] = (double)ProofStage.Timeout;
        await StoppedTurn(model, result, timeout: true);
        result["stage"] = (double)ProofStage.Unavailable;
        IModel? missing = await catalog.GetModelVariantAsync("orsetto-missing:1");
        Require(missing is null);
        result["unavailable_model"] = 1;
        result["stage"] = (double)ProofStage.ModelCleanup;
        await catalog.UnregisterModelAsync(ModelId);
        Require(manager.Urls is null);
    }

    private static async Task StoppedTurn(IModel model, Dictionary<string, double> result, bool timeout)
    {
        await model.LoadAsync();
        try
        {
            ChatSession session = new(model);
            FoundryLocalStreamingBackend inference;
            try
            {
                session.SetOptions(new RequestOptions
                {
                    Search = new SearchOptions { MaxOutputTokens = OutputBudget, DoSample = false }
                });
                inference = new FoundryLocalStreamingBackend(session);
            }
            catch
            {
                session.Dispose();
                throw;
            }
            RecordingBackend backend = new(inference) { Hold = true };
            using CancellationTokenSource caller = new();
            using CancellationTokenSource deadline = new();
            bool deadlineUsed = false;
            await using StreamingChatClient client = new(backend, TimeSpan.FromSeconds(15),
                () =>
                {
                    if (timeout && !deadlineUsed)
                    {
                        deadlineUsed = true;
                        return deadline;
                    }
                    return new CancellationTokenSource(TimeSpan.FromSeconds(15));
                });
            Task turn = Consume(client, caller.Token);
            await backend.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            try
            {
                await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(
                    new[] { new ChatMessage(ChatRole.User, "Overlap.") }))
                    throw new InvalidOperationException("Overlapping request admitted.");
                throw new InvalidOperationException("Busy state missing.");
            }
            catch (InferenceBusyException)
            {
                result["busy_rejected"] = 1;
            }
            Stopwatch cleanup = Stopwatch.StartNew();
            if (timeout) deadline.Cancel(); else caller.Cancel();
            try
            {
                await turn.WaitAsync(TimeSpan.FromSeconds(5));
                throw new InvalidOperationException("Stop was not reported.");
            }
            catch (TimeoutException) when (timeout && turn.IsFaulted)
            {
                Require(turn.Exception?.InnerException is TimeoutException);
            }
            catch (OperationCanceledException) when (!timeout)
            {
                Require(caller.IsCancellationRequested);
            }
            await client.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Require(backend.Active == 0 && backend.MaximumActive == 1 && client.TakeFailure() is null);
            result[timeout ? "timeout_cleanup_ms" : "cancel_cleanup_ms"] = cleanup.Elapsed.TotalMilliseconds;
            backend.Hold = false;
            // The next full request, not an external UndoTurns, determines recovery context.
            await Consume(client, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
            await client.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            await UnloadModel(model, result);
        }
    }

    private static async Task UnloadModel(IModel model, Dictionary<string, double> result)
    {
        try
        {
            await model.UnloadAsync();
        }
        catch
        {
            result["stage"] = (double)ProofStage.ModelCleanup;
            throw;
        }
    }

    private static async Task Consume(StreamingChatClient client, CancellationToken token)
    {
        string expected = Reference(FirstPrompt);
        StringBuilder output = new();
        await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(
            new[] { new ChatMessage(ChatRole.User, "Fixed prompt.") }, cancellationToken: token))
        {
            Require(!string.IsNullOrEmpty(update.Text));
            output.Append(update.Text);
            Require(expected.StartsWith(output.ToString(), StringComparison.Ordinal));
        }
        Require(output.ToString() == expected);
    }

    private static string Reference(string prompt)
    {
        Require(prompt.All(character => character is >= ' ' and <= '~'));
        long total = prompt.Sum(character => character - 32 + 3);
        long length = prompt.Length;
        StringBuilder result = new();
        for (int index = 0; index < OutputBudget; index++)
        {
            int token = (int)(3 + (total + 7 * length) % 95);
            if (token == EosToken) return result.ToString();
            result.Append((char)(token - 3 + 32));
            total += token;
            length++;
        }
        throw new InvalidOperationException("Synthetic reference did not reach EOS.");
    }

    private static void ValidateFixture()
    {
        foreach ((string name, string identity) in new[]
        {
            ("genai_config.json", "23a84b46d12a2ad36f585913bb3907f92d942c1792513e2db10e8f25ed94d977"),
            ("tokenizer.json", "521e67e7a9486b1f10e4b234e2471b75a7721ca15e992c5d57bf5969e51b2e1f"),
            ("tokenizer_config.json", "7c5ce2bda57333b8c5b6fb93dedce9e68ed0eb3edf8d8afdaaf26fbfb19d5ca2")
        })
        {
            byte[] bytes = File.ReadAllBytes(Path.Combine("/model", name));
            Require(Convert.ToHexStringLower(SHA256.HashData(bytes)) == identity);
        }
        byte[] graph = File.ReadAllBytes("/model/decoder.onnx");
        Require(graph.Length == 5175);
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        hash.AppendData(Encoding.ASCII.GetBytes("blob 5175\0"));
        hash.AppendData(graph);
        Require(Convert.ToHexStringLower(hash.GetHashAndReset()) == "8a29c990a3da1f89d23c0c2fd56eac53c49aac5c");
        Require(Reference(FirstPrompt) == ".Fvwy}&6V7X;`K!");
        Require(Reference(FirstPrompt + Reference(FirstPrompt) + "[user]Continue.[assistant]")
            == "BngY=dS1L#0J~(:^Gx{\".Fvwy}&6V7X;`K!");
    }

    private sealed class RecordingBackend(IStreamingBackend inner) : IStreamingBackend
    {
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Hold;
        internal int Active;
        internal int MaximumActive;

        public async Task RunAsync(IEnumerable<ChatMessage> messages, ChatOptions? options,
            Func<ChatResponseUpdate, ValueTask> publish, CancellationToken cancellationToken)
        {
            int active = Interlocked.Increment(ref Active);
            MaximumActive = Math.Max(MaximumActive, active);
            try
            {
                await inner.RunAsync(messages, options, async update =>
                {
                    if (Hold)
                    {
                        Entered.TrySetResult();
                        await Task.Delay(Timeout.Infinite, cancellationToken);
                    }
                    await publish(update);
                }, cancellationToken);
            }
            finally
            {
                Interlocked.Decrement(ref Active);
            }
        }

        public void Dispose() => inner.Dispose();
    }
}
