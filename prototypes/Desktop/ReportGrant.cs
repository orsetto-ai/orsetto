using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Desktop;

internal enum ReadFailure { Denied, Missing, Unreadable, EmptyNote, TooLarge, Moved, Unsupported, Invalid }

internal sealed class NoteException(ReadFailure failure) : Exception("Cannot read the synthetic fixture.")
{
    internal ReadFailure Failure => failure;
}

// Only a picker selection creates a grant. Keep the selected object's identity alive
// without preventing moves between selection and use. Never persist this handle.
internal sealed class ReportGrant : IDisposable
{
    private const int Limit = 512;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly SafeFileHandle selected;
    private readonly string? singleName;
    private readonly string folder;

    private ReportGrant(string folder, string? singleName, SafeFileHandle selected)
    {
        this.folder = folder;
        this.singleName = singleName;
        this.selected = selected;
    }

    internal static ReportGrant ForFolder(string path, CancellationToken token) =>
        Select(path, null, token);

    internal string Project => folder;
    internal Guid SelectionId { get; } = Guid.NewGuid();
    internal string Destination => Path.Combine(folder, "weekly-report.md");

    // Only a metadata probe, never a reservation. Keep the verified directory
    // chain open through the in-memory observation. Not safe for a real create.
    internal void CheckCreate(CancellationToken token, Action<string>? observe = null)
    {
        if (singleName is not null) throw new NoteException(ReadFailure.Denied);
        using var scope = new NtfsScope();
        var root = scope.OpenFolder(folder, token);
        CheckSelection(root, token);
        scope.RequireAbsent(root, Path.GetFileName(Destination));
        token.ThrowIfCancellationRequested();
        observe?.Invoke(NtfsScope.Identity(root));
    }

    internal void SaveNew(string parentId, Proposal proposal, RecordingWriter recorder,
        CancellationToken token, Action<string> bind, Action<string> receipt)
    {
        if (proposal.Selection != SelectionId || proposal.Project != folder || proposal.Destination != Destination ||
            proposal.Operation != ReportOperation.Create || proposal.Target != TargetState.Absent)
            throw new NoteException(ReadFailure.Denied);
        using var scope = new NtfsScope();
        var root = scope.OpenFolder(folder, token);
        CheckProject(root, parentId, token);
        token.ThrowIfCancellationRequested();
        var file = scope.CreateReport(root);
        recorder.Created(proposal);
        token.ThrowIfCancellationRequested();
        var expected = Utf8.GetBytes(proposal.Content);
        RandomAccess.Write(file, expected, 0);
        RandomAccess.FlushToDisk(file);
        recorder.Checkpoint(WritePoint.Flushed);
        NtfsScope.CheckFile(file);
        var identity = NtfsScope.Identity(file);
        bind(identity);
        recorder.Checkpoint(WritePoint.Saved);
        CheckProject(root, parentId, token);
        VerifyBytes(file, identity, expected, token);
        receipt(identity);
        recorder.Checkpoint(WritePoint.Receipt);
    }

    internal void CompareReport(string parentId, string fileId, string draft, CancellationToken token)
    {
        using var scope = new NtfsScope();
        var root = scope.OpenFolder(folder, token);
        CheckProject(root, parentId, token);
        var file = scope.Open(root, "weekly-report.md", directory: false);
        VerifyBytes(file, fileId, Utf8.GetBytes(draft), token);
    }

    internal ExistingReportReview PrepareExistingReport(DraftRun run, string parentId, CancellationToken token)
    {
        if (run.Draft is null || run.Destination != Destination)
            throw new InvalidTransitionException();
        var scope = new NtfsScope();
        bool prepared = false;
        try
        {
            var root = scope.OpenFolder(folder, token);
            CheckProject(root, parentId, token);
            var file = scope.Open(root, "weekly-report.md", directory: false, exclusive: true);
            var identity = NtfsScope.Identity(file);
            var expected = Utf8.GetBytes(run.Draft);
            VerifyBytes(file, identity, expected, token);
            var review = new ExistingReportReview(run, this, scope, (commit, cancellation) =>
            {
                CheckProject(root, parentId, cancellation);
                VerifyBytes(file, identity, expected, cancellation);
                commit();
            });
            prepared = true;
            return review;
        }
        finally
        {
            if (!prepared) scope.Dispose();
        }
    }

    private static void VerifyBytes(SafeFileHandle file, string fileId, byte[] expected, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (NtfsScope.Identity(file) != fileId || RandomAccess.GetLength(file) != expected.Length)
            throw new NoteException(ReadFailure.Invalid);
        var bytes = new byte[expected.Length];
        ReadFully(bytes, (buffer, offset) => RandomAccess.Read(file, buffer, offset), token);
        if (!bytes.AsSpan().SequenceEqual(expected))
            throw new NoteException(ReadFailure.Invalid);
        NtfsScope.CheckFile(file);
    }

    internal static void ReadFully(Span<byte> bytes, Func<Span<byte>, int, int> read, CancellationToken token)
    {
        int offset = 0;
        while (offset < bytes.Length)
        {
            token.ThrowIfCancellationRequested();
            int count = read(bytes[offset..], offset);
            if (count == 0) throw new NoteException(ReadFailure.Unreadable);
            offset += count;
        }
        token.ThrowIfCancellationRequested();
    }

    private void CheckProject(SafeFileHandle root, string parentId, CancellationToken token)
    {
        if (singleName is not null) throw new NoteException(ReadFailure.Denied);
        CheckSelection(root, token);
        if (NtfsScope.Identity(root) != parentId) throw new NoteException(ReadFailure.Moved);
    }

    internal static ReportGrant ForFile(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var name = Path.GetFileName(path);
        ValidateName(name);
        return Select(Path.GetDirectoryName(path) ?? "", name, token);
    }

    private static ReportGrant Select(string path, string? name, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var scope = new NtfsScope();
        var folder = Path.TrimEndingDirectorySeparator(path);
        var root = scope.OpenFolder(folder, token, rememberRoot: name is null);
        var handle = name is null ? root : scope.Open(root, name, directory: false, remember: true);
        return new ReportGrant(folder, name, scope.Detach(handle));
    }

    private static void ValidateName(string name)
    {
        if (name is not ("meeting-one.md" or "meeting-two.md"))
            throw new NoteException(ReadFailure.Denied);
    }

    internal string[] Read(CancellationToken token, params string[] names)
    {
        token.ThrowIfCancellationRequested();
        if (names.Length is < 1 or > 2 || singleName is not null && names.Length != 1)
            throw new NoteException(ReadFailure.Denied);
        var requested = names.ToArray();
        foreach (var name in requested)
        {
            ValidateName(name);
            if (singleName is not null && name != singleName)
                throw new NoteException(ReadFailure.Denied);
        }

        using var scope = new NtfsScope();
        var root = scope.OpenFolder(folder, token);
        if (singleName is null) CheckSelection(root, token);
        var notes = new string[requested.Length];
        for (int i = 0; i < requested.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var file = scope.Open(root, requested[i], directory: false);
            if (singleName is not null) CheckSelection(file, token);
            notes[i] = ReadText(file, token);
        }
        token.ThrowIfCancellationRequested();
        return notes;
    }

    private void CheckSelection(SafeFileHandle current, CancellationToken token)
    {
        // Closing the window cancels the worker and releases the remembered handle.
        lock (selected)
        {
            token.ThrowIfCancellationRequested();
            if (selected.IsClosed) throw new NoteException(ReadFailure.Denied);
            NtfsScope.CheckIdentity(selected, current);
        }
    }

    private static string ReadText(SafeFileHandle file, CancellationToken token)
    {
        try
        {
            long size = RandomAccess.GetLength(file);
            if (size > Limit) throw new NoteException(ReadFailure.TooLarge);
            if (size == 0) throw new NoteException(ReadFailure.EmptyNote);
            Span<byte> bytes = stackalloc byte[(int)size];
            ReadFully(bytes, (buffer, offset) => RandomAccess.Read(file, buffer, offset), token);
            NtfsScope.CheckFile(file);
            var text = Utf8.GetString(bytes);
            if (text.Contains('\0')) throw new NoteException(ReadFailure.Invalid);
            return text;
        }
        catch (DecoderFallbackException) { throw new NoteException(ReadFailure.Invalid); }
        catch (UnauthorizedAccessException) { throw new NoteException(ReadFailure.Denied); }
        catch (IOException) { throw new NoteException(ReadFailure.Unreadable); }
    }

    public void Dispose()
    {
        lock (selected) selected.Dispose();
    }
}

internal sealed class ExistingReportReview(
    DraftRun run, ReportGrant grant, IDisposable scope, Action<Action, CancellationToken> verify) : IDisposable
{
    private readonly object gate = new();
    private bool ownsGrant;
    private bool consumed;
    private bool disposed;

    internal void TransferGrant()
    {
        lock (gate)
        {
            if (disposed) throw new InvalidTransitionException();
            ownsGrant = true;
        }
    }

    internal void Commit(DraftRun current, Action commit, CancellationToken token)
    {
        lock (gate)
        {
            if (disposed || consumed || current.Id != run.Id || current.Last != RunEvent.WriteIntent ||
                current.Destination != run.Destination || current.Draft != run.Draft)
                throw new InvalidTransitionException();
            consumed = true;
            verify(commit, token);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            scope.Dispose();
            if (ownsGrant) grant.Dispose();
        }
    }
}

// Walk from a local volume, never through a path-based reopen. Keep every parent
// open without delete sharing until both reads finish. Reject all reparse tags.
file sealed class NtfsScope : IDisposable
{
    private readonly List<SafeFileHandle> handles = [];

    internal SafeFileHandle OpenFolder(string path, CancellationToken token, bool rememberRoot = false)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10) || path.StartsWith(@"\\", StringComparison.Ordinal))
            throw new NoteException(ReadFailure.Unsupported);
        if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1..3] != @":\" ||
            path.Contains('/') || path.Contains('\0'))
            throw new NoteException(ReadFailure.Denied);
        var parts = path[3..].Split('\\');
        if (parts.Length > 128 || parts.Any(p => p.Length is 0 or > 255 ||
            p[^1] is ' ' or '.' || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new NoteException(ReadFailure.Denied);

        var device = new StringBuilder(1024);
        const string prefix = @"\Device\HarddiskVolume";
        if (QueryDosDeviceW(path[..2], device, device.Capacity) == 0)
            throw new NoteException(ReadFailure.Unsupported);
        string volume = device.ToString();
        if (!volume.StartsWith(prefix, StringComparison.Ordinal) || volume.Length == prefix.Length ||
            volume.AsSpan(prefix.Length).ContainsAnyExceptInRange('0', '9'))
            throw new NoteException(ReadFailure.Unsupported);

        var current = Open(null, volume + @"\", directory: true);
        var fs = new StringBuilder(32);
        if (!GetVolumeInformationByHandleW(current, 0, 0, out _, out _, out _, fs, fs.Capacity) ||
            fs.ToString() != "NTFS")
            throw new NoteException(ReadFailure.Unsupported);
        for (int i = 0; i < parts.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            current = Open(current, parts[i], directory: true, remember: rememberRoot && i == parts.Length - 1);
        }
        return current;
    }

    internal SafeFileHandle Open(SafeFileHandle? parent, string name, bool directory, bool remember = false,
        bool exclusive = false)
    {
        const uint attributes = 0x80, traverse = 0x20, readData = 1, synchronize = 0x100000;
        const uint openReparsePoint = 0x200000, synchronous = 0x20, folderOnly = 1, fileOnly = 0x40;
        uint access = attributes | synchronize | (directory ? traverse : remember ? 0 : readData);
        var share = exclusive ? FileShare.None : remember ? FileShare.ReadWrite | FileShare.Delete :
            directory ? FileShare.ReadWrite : FileShare.Read;
        int status = OpenNative(parent, name, access, share,
            openReparsePoint | synchronous | (directory ? folderOnly : fileOnly), out var handle);
        handles.Add(handle);
        if (status != 0 || handle.IsInvalid)
            throw new NoteException((uint)status switch
            {
                0xC0000034 or 0xC000003A => directory ? ReadFailure.Moved : ReadFailure.Missing,
                0xC0000022 or 0xC00000BA or 0xC0000103 or 0xC000050B => ReadFailure.Denied,
                _ => ReadFailure.Unreadable
            });
        if (directory) Inspect(handle);
        else CheckFile(handle);
        return handle;
    }

    internal void RequireAbsent(SafeFileHandle parent, string name)
    {
        const uint readAttributes = 0x80, openReparsePoint = 0x200000;
        int status = OpenNative(parent, name, readAttributes, FileShare.ReadWrite | FileShare.Delete,
            openReparsePoint, out var handle, ignoreCase: true);
        handles.Add(handle);
        // Only STATUS_OBJECT_NAME_NOT_FOUND is positive evidence of absence.
        if ((uint)status == 0xC0000034) return;
        if (status == 0) throw new TargetExistsException();
        throw new NoteException(ReadFailure.Denied);
    }

    internal SafeFileHandle CreateReport(SafeFileHandle parent)
    {
        const uint readAttributes = 0x80, readData = 1, writeData = 2, synchronize = 0x100000;
        const uint openReparsePoint = 0x200000, synchronous = 0x20, fileOnly = 0x40;
        int status = OpenNative(parent, "weekly-report.md", readAttributes | readData | writeData | synchronize,
            FileShare.None, openReparsePoint | synchronous | fileOnly, out var handle,
            ignoreCase: true, create: true);
        handles.Add(handle);
        if (status != 0 || handle.IsInvalid) throw new NoteException(ReadFailure.Denied);
        return handle;
    }

    internal static string Identity(SafeFileHandle handle)
    {
        var info = Inspect(handle);
        return $"{info.Volume:X8}:{info.High:X8}{info.Low:X8}";
    }

    private static FileInfoNative Inspect(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out var info))
            throw new NoteException(ReadFailure.Unreadable);
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new NoteException(ReadFailure.Denied);
        return info;
    }

    internal static void CheckFile(SafeFileHandle handle)
    {
        if (Inspect(handle).Links != 1) throw new NoteException(ReadFailure.Denied);
    }

    internal static void CheckIdentity(SafeFileHandle selected, SafeFileHandle current)
    {
        var before = Inspect(selected);
        var now = Inspect(current);
        if (before.Volume != now.Volume || before.High != now.High || before.Low != now.Low)
            throw new NoteException(ReadFailure.Moved);
    }

    internal SafeFileHandle Detach(SafeFileHandle handle)
    {
        handles.Remove(handle);
        return handle;
    }

    public void Dispose()
    {
        foreach (var handle in handles) handle.Dispose();
    }

    private static unsafe int OpenNative(SafeFileHandle? parent, string name, uint access,
        FileShare share, uint options, out SafeFileHandle handle, bool ignoreCase = false, bool create = false)
    {
        fixed (char* buffer = name)
        {
            ushort length = checked((ushort)(name.Length * sizeof(char)));
            var text = new UnicodeString { Length = length, Capacity = length, Buffer = (nint)buffer };
            var attributes = new ObjectAttributes
            {
                Length = sizeof(ObjectAttributes), Parent = parent?.DangerousGetHandle() ?? 0,
                Name = (nint)(&text), Flags = ignoreCase ? 0x1040u : 0x1000u // OBJ_DONT_REPARSE | optional OBJ_CASE_INSENSITIVE
            };
            const uint fileCreate = 2;
            int status = create
                ? NtCreateFile(out handle, access, ref attributes, out _, 0, 0, share, fileCreate, options, 0, 0)
                : NtOpenFile(out handle, access, ref attributes, out _, share, options);
            GC.KeepAlive(parent);
            return status;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString { public ushort Length, Capacity; public nint Buffer; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes
    {
        public int Length;
        public nint Parent, Name;
        public uint Flags;
        public nint Security, Quality;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatus { public nint Status, Information; }
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfoNative
    {
        public FileAttributes Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        public uint Volume, SizeHigh, SizeLow, Links, High, Low;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtCreateFile(out SafeFileHandle handle, uint access,
        ref ObjectAttributes attributes, out IoStatus status, nint size, uint flags, FileShare share,
        uint disposition, uint options, nint extendedAttributes, uint length);
    [DllImport("ntdll.dll")]
    private static extern int NtOpenFile(out SafeFileHandle handle, uint access,
        ref ObjectAttributes attributes, out IoStatus status, FileShare share, uint options);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint QueryDosDeviceW(string drive, StringBuilder device, int capacity);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetVolumeInformationByHandleW(SafeFileHandle file, nint label, int size,
        out uint serial, out uint maxLength, out uint flags, StringBuilder fileSystem, int capacity);
    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInfoNative info);
}
