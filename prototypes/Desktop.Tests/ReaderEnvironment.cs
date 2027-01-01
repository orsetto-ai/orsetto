using System.Runtime.InteropServices;
using System.Text;
using Xunit;

namespace Desktop.Tests;

// xUnit 2 determines skips at discovery. Inspect the fixture location independently:
// a regression in ReportGrant must fail a supported test, never turn it into a skip.
internal static class ReaderEnvironment
{
    internal static readonly (string? Reason, DraftState Failure) Location = Inspect();

    private static (string?, DraftState) Inspect()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10))
            return ("The scoped reader requires Windows 10 or later.", DraftState.Unsupported);

        var folder = new DirectoryInfo(Environment.CurrentDirectory);
        var root = folder.Root.FullName;
        if (root.Length != 3 || root[1] != ':')
            return ("The fixture needs a local drive letter.", DraftState.Unsupported);

        var device = new StringBuilder(1024);
        if (QueryDosDeviceW(root[..2], device, device.Capacity) == 0 ||
            !device.ToString().StartsWith(@"\Device\HarddiskVolume", StringComparison.Ordinal) ||
            new DriveInfo(root).DriveFormat != "NTFS")
            return ("The fixture needs a local NTFS volume.", DraftState.Unsupported);

        for (var current = folder; current is not null; current = current.Parent)
            if ((current.Attributes & FileAttributes.ReparsePoint) != 0)
                return ("The fixture path contains a reparse point.", DraftState.Denied);

        return (null, DraftState.Ready);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint QueryDosDeviceW(string drive, StringBuilder device, int capacity);
}

internal sealed class NtfsFactAttribute : FactAttribute
{
    public NtfsFactAttribute() => Skip = ReaderEnvironment.Location.Reason;
}

internal sealed class NtfsTheoryAttribute : TheoryAttribute
{
    public NtfsTheoryAttribute() => Skip = ReaderEnvironment.Location.Reason;
}

internal sealed class UnsupportedReaderFactAttribute : FactAttribute
{
    public UnsupportedReaderFactAttribute()
    {
        if (ReaderEnvironment.Location.Reason is null)
            Skip = "Requires a non-Windows host or unsupported fixture storage.";
    }
}
