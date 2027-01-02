using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace Desktop.Tests;

// This isolated fixture is not connected to the report writer or its journal.
public sealed class HandleContinuityTests
{
    private static readonly byte[] Expected = Encoding.UTF8.GetBytes("Synthetic continuity fixture\n");

    [NtfsFact]
    public async Task DuplicatedExclusiveHandlesSurviveChildExitButNotObserverLoss()
    {
        var fixture = Guid.NewGuid().ToString("N");
        var directory = Path.GetFullPath(fixture);
        var selected = Path.Combine(directory, "selected");
        var destination = Path.Combine(selected, "weekly-report.md");
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            ArgumentList = { typeof(HandleContinuityTests).Assembly.Location, "handle-continuity", fixture }
        };
        Process? child = null;
        await RunWithCleanupAsync(async () =>
        {
            Directory.CreateDirectory(selected);
            child = Process.Start(start) ?? throw new InvalidOperationException("Child did not start.");
            var line = await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20));
            Assert.NotNull(line);
            var values = line.Split(' ');
            Assert.Equal(2, values.Length);
            Assert.False(child.HasExited);
            using var process = OpenProcess(0x0040, false, child.Id); // PROCESS_DUP_HANDLE
            Check(process);
            Assert.Throws<Win32Exception>(() => Duplicate(process, 0));
            using (var folder = Duplicate(process, long.Parse(values[0])))
            using (var file = Duplicate(process, long.Parse(values[1])))
            {
                Assert.False(child.HasExited);
                if (!child.HasExited) child.Kill();
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

                var folderIdentity = Identity(folder);
                var fileIdentity = Identity(file);
                using var currentFolder = OpenMetadata(selected, directory: true);
                using var currentFile = OpenMetadata(destination, directory: false);
                Assert.Equal(folderIdentity, Identity(currentFolder));
                Assert.Equal(fileIdentity, Identity(currentFile));
                Assert.Throws<IOException>(() => File.OpenHandle(destination, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                Assert.Throws<IOException>(() => File.Move(destination, destination + ".moved"));
                Assert.Throws<IOException>(() => Directory.Move(selected, selected + ".moved"));
                Assert.Equal(Expected.Length, RandomAccess.GetLength(file));
                var actual = new byte[Expected.Length];
                Assert.Equal(actual.Length, RandomAccess.Read(file, actual, 0));
                Assert.Equal(Expected, actual);
            }

            // Once the last observer handles close, identical recreation is possible.
            File.Delete(destination);
            File.WriteAllBytes(destination, Expected);
            Assert.Equal(Expected, File.ReadAllBytes(destination));
        },
        () =>
        {
            if (child is not null && !child.HasExited) child.Kill();
            return Task.CompletedTask;
        },
        async () =>
        {
            if (child is not null)
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        },
        () =>
        {
            child?.Dispose();
            return Task.CompletedTask;
        },
        () =>
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
            return Task.CompletedTask;
        });
    }

    [NtfsFact]
    public async Task RetainedReadSharingHandlePermitsFreshReadButNotWritesOrRenamesAfterChildExit()
    {
        var fixture = Guid.NewGuid().ToString("N");
        var directory = Path.GetFullPath(fixture);
        var selected = Path.Combine(directory, "selected");
        var destination = Path.Combine(selected, "weekly-report.md");
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            ArgumentList = { typeof(HandleContinuityTests).Assembly.Location, "handle-continuity-read-sharing", fixture }
        };
        Process? child = null;
        await RunWithCleanupAsync(async () =>
        {
            Directory.CreateDirectory(selected);
            child = Process.Start(start) ?? throw new InvalidOperationException("Child did not start.");
            var line = await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20));
            Assert.NotNull(line);
            var values = line.Split(' ');
            Assert.Equal(2, values.Length);
            Assert.False(child.HasExited);
            using var process = OpenProcess(0x0040, false, child.Id); // PROCESS_DUP_HANDLE
            Check(process);
            using (var folder = Duplicate(process, long.Parse(values[0])))
            using (var file = Duplicate(process, long.Parse(values[1])))
            {
                Assert.False(child.HasExited);
                if (!child.HasExited) child.Kill();
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));

                var folderIdentity = Identity(folder);
                using (var currentFolder = OpenMetadata(selected, directory: true))
                    Assert.Equal(folderIdentity, Identity(currentFolder));
                var fileIdentity = Identity(file);
                var parentId = $"{folderIdentity.Volume:X8}:{folderIdentity.High:X8}{folderIdentity.Low:X8}";
                var fileId = $"{fileIdentity.Volume:X8}:{fileIdentity.High:X8}{fileIdentity.Low:X8}";
                using (var grant = ReportGrant.ForFolder(selected, default))
                {
                    Assert.ThrowsAny<OperationCanceledException>(() =>
                        grant.CompareReport(parentId, fileId, Encoding.UTF8.GetString(Expected), new CancellationToken(true)));
                    var error = Assert.Throws<NoteException>(() =>
                        grant.CompareReport(parentId, fileId, Encoding.UTF8.GetString(Expected), default));
                    Assert.Equal(ReadFailure.Unreadable, error.Failure);
                    grant.Dispose();
                    error = Assert.Throws<NoteException>(() =>
                        grant.CompareReport(parentId, fileId, Encoding.UTF8.GetString(Expected), default));
                    Assert.Equal(ReadFailure.Denied, error.Failure);
                }
                // Share checks are bidirectional: a fresh reader must share the retained writer's access.
                Assert.Throws<IOException>(() => File.OpenHandle(destination,
                    FileMode.Open, FileAccess.Read, FileShare.Read));
                using (var reader = File.OpenHandle(destination,
                    FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    Assert.Equal(fileIdentity, Identity(reader));
                    Assert.Equal(Expected.Length, RandomAccess.GetLength(reader));
                    var actual = new byte[Expected.Length];
                    Assert.Equal(actual.Length, RandomAccess.Read(reader, actual, 0));
                    Assert.Equal(Expected, actual);
                    Assert.Throws<IOException>(() => File.OpenHandle(destination,
                        FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete));
                    Assert.Throws<IOException>(() => File.Move(destination, destination + ".moved"));
                    Assert.Throws<IOException>(() => Directory.Move(selected, selected + ".moved"));
                }

                // Closing the fresh reader must not release the original writer's restrictions.
                Assert.Throws<IOException>(() => File.OpenHandle(destination,
                    FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete));
                Assert.Throws<IOException>(() => File.Move(destination, destination + ".moved"));
                Assert.Throws<IOException>(() => Directory.Move(selected, selected + ".moved"));
                file.Dispose();
                Assert.Throws<ObjectDisposedException>(() => RandomAccess.GetLength(file));
            }

            // Observer loss is fail-closed for handle evidence. Identical bytes can be recreated;
            // this path read is not continuity evidence, a restored permission or a receipt.
            File.Delete(destination);
            File.WriteAllBytes(destination, Expected);
            Assert.Equal(Expected, File.ReadAllBytes(destination));
        },
        () =>
        {
            if (child is not null && !child.HasExited) child.Kill();
            return Task.CompletedTask;
        },
        async () =>
        {
            if (child is not null)
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        },
        () =>
        {
            child?.Dispose();
            return Task.CompletedTask;
        },
        () =>
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
            return Task.CompletedTask;
        });
    }

    [NtfsFact]
    public async Task ReducedRightsHandleTransfersToNewChildAfterWriterExit()
    {
        var fixture = Guid.NewGuid().ToString("N");
        var directory = Path.GetFullPath(fixture);
        var selected = Path.Combine(directory, "selected");
        var destination = Path.Combine(selected, "weekly-report.md");
        Process? writer = null;
        Process? observer = null;
        await RunWithCleanupAsync(async () =>
        {
            Directory.CreateDirectory(selected);
            var writerStart = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
                ArgumentList = { typeof(HandleContinuityTests).Assembly.Location, "handle-continuity-read-sharing", fixture }
            };
            writer = Process.Start(writerStart) ?? throw new InvalidOperationException("Writer did not start.");
            var line = await writer.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20));
            Assert.NotNull(line);
            var values = line.Split(' ');
            Assert.Equal(2, values.Length);
            using var writerProcess = OpenProcess(0x0040, false, writer.Id);
            Check(writerProcess);
            using var folder = Duplicate(writerProcess, long.Parse(values[0]));
            using var file = Duplicate(writerProcess, long.Parse(values[1]));
            Assert.False(writer.HasExited);
            writer.Kill();
            await writer.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            var identity = Identity(file);

            var observerStart = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
                RedirectStandardError = true,
                ArgumentList = { typeof(HandleContinuityTests).Assembly.Location, "handle-continuity-observer", fixture }
            };
            observer = Process.Start(observerStart) ?? throw new InvalidOperationException("Observer did not start.");
            Assert.Equal("ready", await observer.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)));
            using var observerProcess = OpenProcess(0x0040, false, observer.Id);
            Check(observerProcess);
            const uint fileGenericRead = 0x00120089;
            if (!DuplicateHandleToProcess(GetCurrentProcess(), file.DangerousGetHandle(), observerProcess,
                out var transferred, fileGenericRead, false, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            await observer.StandardInput.WriteLineAsync($"{transferred.ToInt64()} {identity.Volume} {identity.High} {identity.Low}");
            await observer.StandardInput.FlushAsync();
            Assert.Equal("received", await observer.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)));
            file.Dispose();
            await observer.StandardInput.WriteLineAsync("continue");
            await observer.StandardInput.FlushAsync();
            Assert.Equal("verified", await observer.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)));
            Assert.Throws<IOException>(() => File.OpenHandle(destination, FileMode.Open,
                FileAccess.Write, FileShare.ReadWrite | FileShare.Delete));
            await observer.StandardInput.WriteLineAsync("exit");
            await observer.StandardInput.FlushAsync();
            await observer.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            var errors = await observer.StandardError.ReadToEndAsync();
            Assert.True(observer.ExitCode == 0, errors);
        },
        () =>
        {
            if (writer is not null && !writer.HasExited) writer.Kill();
            return Task.CompletedTask;
        },
        () =>
        {
            if (observer is not null && !observer.HasExited) observer.Kill();
            return Task.CompletedTask;
        },
        async () =>
        {
            if (writer is not null) await writer.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        },
        async () =>
        {
            if (observer is not null) await observer.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        },
        () =>
        {
            writer?.Dispose();
            observer?.Dispose();
            return Task.CompletedTask;
        },
        () =>
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task CleanupReportsOriginalAndAllCleanupFailures()
    {
        var original = new InvalidOperationException("experiment");
        var firstCleanup = new IOException("child cleanup");
        var secondCleanup = new IOException("directory cleanup");
        var error = await Assert.ThrowsAsync<AggregateException>(() => RunWithCleanupAsync(
            () => Task.FromException(original),
            () => Task.FromException(firstCleanup),
            () => Task.FromException(secondCleanup)));

        Assert.Equal(new Exception[] { original, firstCleanup, secondCleanup }, error.InnerExceptions);
    }

    [Fact]
    public async Task CleanupRunsAfterFailureAndReportsItWithoutAnOriginalFailure()
    {
        var failure = new IOException("cleanup");
        var subsequentCleanupRan = false;
        var error = await Assert.ThrowsAsync<IOException>(() => RunWithCleanupAsync(
            () => Task.CompletedTask,
            () => Task.FromException(failure),
            () =>
            {
                subsequentCleanupRan = true;
                return Task.CompletedTask;
            }));

        Assert.Same(failure, error);
        Assert.True(subsequentCleanupRan);
    }

    private static async Task RunWithCleanupAsync(Func<Task> body, params Func<Task>[] cleanup)
    {
        var failures = new List<Exception>();
        var failure = await Record.ExceptionAsync(body);
        if (failure is not null) failures.Add(failure);
        foreach (var action in cleanup)
        {
            failure = await Record.ExceptionAsync(action);
            if (failure is not null) failures.Add(failure);
        }
        if (failures.Count == 1) ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures.Count > 1) throw new AggregateException("Experiment and/or cleanup failed.", failures);
    }

    internal static void RunChild(string fixture)
    {
        if (!Guid.TryParseExact(fixture, "N", out _)) throw new ArgumentException("Invalid fixture.", nameof(fixture));
        var selected = Path.Combine(Path.GetFullPath(fixture), "selected");
        using var folder = OpenMetadata(selected, directory: true);
        using var file = File.OpenHandle(Path.Combine(selected, "weekly-report.md"),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        RandomAccess.Write(file, Expected, 0);
        RandomAccess.FlushToDisk(file);
        Console.WriteLine($"{folder.DangerousGetHandle().ToInt64()} {file.DangerousGetHandle().ToInt64()}");
        Console.Out.Flush();
        Console.ReadLine();
    }

    internal static void RunReadSharingChild(string fixture)
    {
        if (!Guid.TryParseExact(fixture, "N", out _)) throw new ArgumentException("Invalid fixture.", nameof(fixture));
        var selected = Path.Combine(Path.GetFullPath(fixture), "selected");
        using var folder = OpenMetadata(selected, directory: true);
        using var file = File.OpenHandle(Path.Combine(selected, "weekly-report.md"),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
        RandomAccess.Write(file, Expected, 0);
        RandomAccess.FlushToDisk(file);
        Console.WriteLine($"{folder.DangerousGetHandle().ToInt64()} {file.DangerousGetHandle().ToInt64()}");
        Console.Out.Flush();
        Console.ReadLine();
    }

    internal static void RunObserverChild(string fixture)
    {
        if (!Guid.TryParseExact(fixture, "N", out _)) throw new ArgumentException("Invalid fixture.", nameof(fixture));
        Console.WriteLine("ready");
        Console.Out.Flush();
        var values = (Console.ReadLine() ?? throw new InvalidOperationException("Missing handle.")).Split(' ');
        if (values.Length != 4) throw new InvalidOperationException("Invalid handle message.");
        using var file = new SafeFileHandle(new IntPtr(long.Parse(values[0])), ownsHandle: true);
        Check(file);
        var expectedIdentity = (uint.Parse(values[1]), uint.Parse(values[2]), uint.Parse(values[3]));
        Console.WriteLine("received");
        Console.Out.Flush();
        if (Console.ReadLine() != "continue") throw new InvalidOperationException("Missing continuation.");

        var destination = Path.Combine(Path.GetFullPath(fixture), "selected", "weekly-report.md");
        using var reader = File.OpenHandle(destination, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Assert.Equal(expectedIdentity, Identity(file));
        Assert.Equal(expectedIdentity, Identity(reader));
        Assert.Equal(Expected.Length, RandomAccess.GetLength(file));
        Assert.Equal(Expected.Length, RandomAccess.GetLength(reader));
        var retainedBytes = new byte[Expected.Length];
        var freshBytes = new byte[Expected.Length];
        Assert.Equal(Expected.Length, RandomAccess.Read(file, retainedBytes, 0));
        Assert.Equal(Expected.Length, RandomAccess.Read(reader, freshBytes, 0));
        Assert.Equal(Expected, retainedBytes);
        Assert.Equal(Expected, freshBytes);
        Assert.Throws<UnauthorizedAccessException>(() => RandomAccess.Write(file, [0], 0));
        Assert.Throws<IOException>(() => File.OpenHandle(destination, FileMode.Open,
            FileAccess.Write, FileShare.ReadWrite | FileShare.Delete));
        Assert.Equal(Expected.Length, RandomAccess.Read(reader, freshBytes, 0));
        Assert.Equal(Expected, freshBytes);
        Console.WriteLine("verified");
        Console.Out.Flush();
        if (Console.ReadLine() != "exit") throw new InvalidOperationException("Missing exit.");
    }

    private static SafeFileHandle Duplicate(SafeProcessHandle process, long value)
    {
        if (!DuplicateHandle(process, new IntPtr(value), GetCurrentProcess(), out var handle, 0, false, 2))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        Check(handle);
        return handle;
    }

    private static SafeFileHandle OpenMetadata(string path, bool directory)
    {
        const uint readAttributes = 0x80, openExisting = 3, openReparsePoint = 0x00200000, backupSemantics = 0x02000000;
        var share = directory ? FileShare.ReadWrite : FileShare.ReadWrite | FileShare.Delete;
        var handle = CreateFileW(path, readAttributes, share,
            IntPtr.Zero, openExisting, openReparsePoint | (directory ? backupSemantics : 0), IntPtr.Zero);
        Check(handle);
        return handle;
    }

    private static (uint Volume, uint High, uint Low) Identity(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out var info)) throw new Win32Exception(Marshal.GetLastWin32Error());
        return (info.Volume, info.High, info.Low);
    }

    private static void Check(SafeHandle handle)
    {
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        internal uint Attributes;
        internal System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
        internal uint Volume, SizeHigh, SizeLow, Links, High, Low;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DuplicateHandle(SafeProcessHandle sourceProcess, IntPtr sourceHandle,
        IntPtr targetProcess, out SafeFileHandle targetHandle, uint access, bool inherit, uint options);

    [DllImport("kernel32.dll", EntryPoint = "DuplicateHandle", SetLastError = true)]
    private static extern bool DuplicateHandleToProcess(IntPtr sourceProcess, IntPtr sourceHandle,
        SafeProcessHandle targetProcess, out IntPtr targetHandle, uint access, bool inherit, uint options);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
        IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);
}
