using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Desktop.Tests;

// A local NTFS directory junction does not require the symbolic-link privilege.
internal static class TestJunction
{
    internal static void Create(string path, string target)
    {
        const uint genericWrite = 0x40000000, openExisting = 3;
        const uint backupSemantics = 0x02000000, openReparsePoint = 0x00200000;
        const uint mountPointTag = 0xA0000003, setReparsePoint = 0x000900A4;
        Directory.CreateDirectory(path);
        using var handle = CreateFileW(path, genericWrite, FileShare.None, 0, openExisting,
            backupSemantics | openReparsePoint, 0);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());

        // REPARSE_DATA_BUFFER.MountPointReparseBuffer: offsets and lengths are bytes,
        // relative to the string buffer, excluding each UTF-16 terminator.
        var substitute = Encoding.Unicode.GetBytes(@"\??\" + target);
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write(mountPointTag);
        writer.Write(checked((ushort)(8 + substitute.Length + 4)));
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)substitute.Length);
        writer.Write((ushort)(substitute.Length + 2));
        writer.Write((ushort)0);
        writer.Write(substitute);
        writer.Write(0);
        if (!DeviceIoControl(handle, setReparsePoint, buffer.ToArray(), (int)buffer.Length, 0, 0, out _, 0))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
        nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input,
        int size, nint output, int capacity, out int returned, nint overlapped);
}
