using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PowerShellAnalyzer.Infrastructure;

// Linux arm64 UAPI. Every descendant open goes through openat2; unsupported kernels and
// filtered syscalls must not fall back to open/openat or an absolute read.
internal static class LinuxWorkspaceSearchNative
{
    internal const int PathMax = 4096;
    private const int CurrentDirectory = -100;
    private const int OpenAt2Number = 437, StatxNumber = 291;
    private const ulong CloseOnExec = 0x80000, PathOnly = 0x200000;
    private const ulong Directory = 0x4000, NoFollow = 0x8000, NonBlocking = 0x800, NoControllingTty = 0x100;
    private const ulong NoMountCrossing = 0x01, NoSymlinks = 0x04, Beneath = 0x08;
    private const ulong Scoped = Beneath | NoSymlinks | NoMountCrossing;
    private const int EmptyPath = 0x1000;
    private const uint TypeAndInode = 0x101;
    private const ushort TypeMask = 0xf000, RegularFile = 0x8000;

    internal static SafeFileHandle OpenAbsolute(string path, bool directory, bool noLinks) =>
        Open(CurrentDirectory, path, PathOnly | (directory ? Directory : 0) | (noLinks ? 0 : NoFollow),
            noLinks ? NoSymlinks : 0);

    internal static SafeFileHandle OpenDirectory(int root, string path) => Open(root, path, Directory, Scoped);

    internal static SafeFileHandle OpenMetadata(int root, string path) => Open(root, path, PathOnly, Scoped);

    internal static SafeFileHandle OpenRegular(int root, string path)
    {
        using var metadata = OpenMetadata(root, path);
        if (ReadStat(metadata) is not { } expected || (expected.Mode & TypeMask) != RegularFile)
            return new SafeFileHandle(new IntPtr(-1), ownsHandle: true);

        var file = Open(root, path, NonBlocking | NoControllingTty, Scoped);
        if (ReadStat(file) is { } actual && (actual.Mode & TypeMask) == RegularFile && actual.Identity == expected.Identity)
            return file;

        file.Dispose();
        return new SafeFileHandle(new IntPtr(-1), ownsHandle: true);
    }

    internal static UnixWorkspaceSearchAnchor.FileStat? ReadStat(SafeFileHandle fd)
    {
        if (fd.IsInvalid || Statx(StatxNumber, fd, "", EmptyPath, TypeAndInode, out var stat) != 0 ||
            (stat.Mask & TypeAndInode) != TypeAndInode) return null;
        return new(new(((ulong)stat.DeviceMajor << 32) | stat.DeviceMinor, stat.Inode), stat.Mode);
    }

    private static SafeFileHandle Open(int root, string path, ulong flags, ulong resolve)
    {
        var how = new OpenHow { Flags = flags | CloseOnExec, Resolve = resolve };
        return new(OpenAt2(OpenAt2Number, root, path, in how, 24), ownsHandle: true);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OpenHow
    {
        public ulong Flags, Mode, Resolve;
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct StatxResult
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(136)] public uint DeviceMajor;
        [FieldOffset(140)] public uint DeviceMinor;
    }

    [DllImport("libc", EntryPoint = "syscall")]
    private static extern IntPtr OpenAt2(nint syscall, int root, [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        in OpenHow how, nuint size);

    [DllImport("libc", EntryPoint = "syscall")]
    private static extern nint Statx(nint syscall, SafeFileHandle fd, [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        int flags, uint mask, out StatxResult stat);
}
