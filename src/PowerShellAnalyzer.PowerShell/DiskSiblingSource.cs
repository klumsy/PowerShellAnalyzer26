using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PowerShellAnalyzer.PowerShell;

// Bounded source snapshots require absolute, canonical local paths.
internal static class DiskSiblingSource
{
    internal const int MaximumBytes = 128 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    internal sealed record Snapshot(string Text, Stamp Version);
    internal readonly record struct Stamp(ulong Device, ulong File, ulong Length,
        long Modified, long ModifiedFraction, long Changed, long ChangedFraction);

    internal static string? NormalizeLocalPath(string path)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path) ||
                OperatingSystem.IsWindows() && (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':'))
            {
                return null;
            }

            var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            // Normalizing away link/../script.ps1 would change the file we're proving.
            return string.Equals(fullPath, Path.TrimEndingDirectorySeparator(path), comparison) ? fullPath : null;
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    public static Snapshot? Read(string path, CancellationToken cancellationToken, bool allowBomUnicode = false)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var handle = OpenWithoutFollowingLinks(path, cancellationToken);
            if (handle is null || GetStamp(handle) is not { Length: <= MaximumBytes } before)
            {
                return null;
            }

            // Read one extra byte to detect a growing file without reading past the cap.
            var buffer = new byte[(int)before.Length + 1];
            var length = 0;
            while (length < buffer.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = RandomAccess.Read(handle, buffer.AsSpan(length, Math.Min(8192, buffer.Length - length)), length);
                if (read == 0)
                {
                    break;
                }
                length += read;
            }

            if ((ulong)length != before.Length || GetStamp(handle) != before)
            {
                return null;
            }

            var bytes = buffer.AsSpan(0, length);
            var text = Decode(bytes, allowBomUnicode);
            return text.Contains('\0') ? null : new(text, before);
        }
        catch (Exception error) when (IsUnavailable(error))
        {
            return null;
        }
    }

    private static string Decode(ReadOnlySpan<byte> bytes, bool allowBomUnicode)
    {
        if (bytes.StartsWith(Encoding.UTF8.Preamble)) return StrictUtf8.GetString(bytes[Encoding.UTF8.Preamble.Length..]);
        if (allowBomUnicode)
        {
            // Data readers may honor Unicode BOMs; script proofs keep their existing UTF-8 contract.
            switch (bytes)
            {
                case [0xFF, 0xFE, 0, 0, ..]: return new UTF32Encoding(false, false, true).GetString(bytes[4..]);
                case [0, 0, 0xFE, 0xFF, ..]: return new UTF32Encoding(true, false, true).GetString(bytes[4..]);
                case [0xFF, 0xFE, ..]: return new UnicodeEncoding(false, false, true).GetString(bytes[2..]);
                case [0xFE, 0xFF, ..]: return new UnicodeEncoding(true, false, true).GetString(bytes[2..]);
            }
        }
        return StrictUtf8.GetString(bytes);
    }

    public static bool IsCurrent(string path, Stamp version, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var handle = OpenWithoutFollowingLinks(path, cancellationToken);
            return handle is not null && GetStamp(handle) == version;
        }
        catch (Exception error) when (IsUnavailable(error))
        {
            return false;
        }
    }

    public static bool IsOrdinaryFile(string path, CancellationToken cancellationToken) => ReadFileStamp(path, cancellationToken) is not null;

    internal static Stamp? ReadFileStamp(string path, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var handle = OpenWithoutFollowingLinks(path, cancellationToken);
            return handle is null ? null : GetStamp(handle);
        }
        catch (Exception error) when (IsUnavailable(error))
        {
            return null;
        }
    }

    internal static Stamp? ReadDirectoryStamp(string path, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var handle = OpenWithoutFollowingLinks(path, cancellationToken, directory: true);
            return handle is null ? null : GetStamp(handle, directory: true);
        }
        catch (Exception error) when (IsUnavailable(error))
        {
            return null;
        }
    }

    private static bool IsUnavailable(Exception error) => error is IOException or UnauthorizedAccessException or ArgumentException or
        NotSupportedException or DllNotFoundException or EntryPointNotFoundException;

    private static SafeFileHandle? OpenWithoutFollowingLinks(string path, CancellationToken cancellationToken, bool directory = false)
    {
        if (OperatingSystem.IsMacOS())
        {
            // Darwin's O_NOFOLLOW_ANY checks the entire path in the kernel.
            const int noFollowAny = 0x20000000, closeOnExec = 0x01000000, nonBlocking = 4;
            return Own(MacOpen(path, noFollowAny | closeOnExec | nonBlocking));
        }
        if (OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64)
        {
            return OpenLinux(path, cancellationToken);
        }
        return OperatingSystem.IsWindows() ? OpenWindows(path, directory) : null;
    }

    private static SafeFileHandle? OpenLinux(string path, CancellationToken cancellationToken)
    {
        // The arm64 UAPI retains the ARM O_DIRECTORY/O_NOFOLLOW bits.
        var arm = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
        var directory = arm ? 0x4000 : 0x10000;
        var noFollow = arm ? 0x8000 : 0x20000;
        const int closeOnExec = 0x80000, nonBlocking = 0x800;
        var flags = noFollow | closeOnExec | nonBlocking;
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(part => part is "." or ".."))
        {
            return null;
        }

        // Resolve each component relative to the already opened parent, never
        // by reopening a checked directory path that could have become a link.
        const int currentDirectory = -100;
        var parent = Own(LinuxOpenAt(currentDirectory, "/", flags | directory));
        try
        {
            for (var index = 0; parent is not null && index < parts.Length - 1; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var next = Own(LinuxOpenChild(parent, parts[index], flags | directory));
                parent.Dispose();
                parent = next;
            }
            return parent is null ? null : Own(LinuxOpenChild(parent, parts[^1], flags));
        }
        finally
        {
            parent?.Dispose();
        }
    }

    private static SafeFileHandle? OpenWindows(string path, bool directory)
    {
        var root = Path.GetPathRoot(path);
        if (root is not { Length: 3 } || root[1] != ':')
        {
            return null;
        }

        // OBJ_DONT_REPARSE rejects reparse points in the whole NT path, not
        // just the final entry as FILE_OPEN_REPARSE_POINT would.
        const uint caseInsensitive = 0x40, dontReparse = 0x1000;
        const uint readData = 1, readAttributes = 0x80, synchronize = 0x100000, shareRead = 1;
        const uint synchronous = 0x20, nonDirectory = 0x40, directoryFile = 0x1;
        var nativePath = @"\??\" + path;
        if (nativePath.Length >= ushort.MaxValue / 2)
        {
            return null;
        }

        var buffer = Marshal.StringToHGlobalUni(nativePath);
        try
        {
            var unicode = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeString>());
            try
            {
                Marshal.StructureToPtr(new UnicodeString
                {
                    Length = (ushort)(nativePath.Length * 2),
                    MaximumLength = (ushort)((nativePath.Length + 1) * 2),
                    Buffer = buffer
                }, unicode, fDeleteOld: false);
                var attributes = new ObjectAttributes
                {
                    Length = (uint)Marshal.SizeOf<ObjectAttributes>(),
                    ObjectName = unicode,
                    Attributes = caseInsensitive | dontReparse
                };
                return WindowsOpen(out var handle, readData | readAttributes | synchronize, ref attributes,
                    out _, shareRead, synchronous | (directory ? directoryFile : nonDirectory)) >= 0
                    ? new SafeFileHandle(handle, ownsHandle: true) : null;
            }
            finally
            {
                Marshal.FreeHGlobal(unicode);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static SafeFileHandle? Own(int fd) => fd < 0 ? null : new(new IntPtr(fd), ownsHandle: true);

    private static Stamp? GetStamp(SafeFileHandle handle, bool directory = false)
    {
        if (OperatingSystem.IsMacOS())
        {
            const int typeMask = 0xf000, regular = 0x8000, directoryMode = 0x4000;
            var result = RuntimeInformation.ProcessArchitecture == Architecture.X64
                ? MacStatInode64(handle, out var info) : MacStat(handle, out info);
            return result == 0 && (info.Mode & typeMask) == (directory ? directoryMode : regular)
                ? new(info.Device, info.Inode, info.Length, info.Modified, info.ModifiedNanos, info.Changed, info.ChangedNanos)
                : null;
        }
        if (OperatingSystem.IsLinux())
        {
            const int emptyPath = 0x1000, requested = 0x3c1, typeMask = 0xf000, regular = 0x8000, directoryMode = 0x4000;
            if (LinuxStat(handle, "", emptyPath, requested, out var info) != 0 || (info.Mask & requested) != requested ||
                (info.Mode & typeMask) != (directory ? directoryMode : regular))
            {
                return null;
            }
            return new(((ulong)info.DeviceMajor << 32) | info.DeviceMinor, info.Inode, info.Length,
                info.Modified, info.ModifiedNanos, info.Changed, info.ChangedNanos);
        }

        const int fileBasicInfo = 0;
        const uint disk = 1;
        return WindowsFileType(handle) == disk && WindowsFileInfo(handle, out var file) &&
            (file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) ==
                (directory ? FileAttributes.Directory : 0) &&
            WindowsBasicInfo(handle, fileBasicInfo, out var basic, 40)
            ? new(file.Volume, ((ulong)file.IndexHigh << 32) | file.IndexLow,
                ((ulong)file.SizeHigh << 32) | file.SizeLow, basic.Modified, 0, basic.Changed, 0)
            : null;
    }

    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct DarwinStat
    {
        [FieldOffset(0)] public uint Device;
        [FieldOffset(4)] public ushort Mode;
        [FieldOffset(8)] public ulong Inode;
        [FieldOffset(48)] public long Modified;
        [FieldOffset(56)] public long ModifiedNanos;
        [FieldOffset(64)] public long Changed;
        [FieldOffset(72)] public long ChangedNanos;
        [FieldOffset(96)] public ulong Length;
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Statx
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(40)] public ulong Length;
        [FieldOffset(96)] public long Changed;
        [FieldOffset(104)] public uint ChangedNanos;
        [FieldOffset(112)] public long Modified;
        [FieldOffset(120)] public uint ModifiedNanos;
        [FieldOffset(136)] public uint DeviceMajor;
        [FieldOffset(140)] public uint DeviceMinor;
    }

    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private struct WinFileInfo
    {
        [FieldOffset(0)] public FileAttributes Attributes;
        [FieldOffset(28)] public uint Volume;
        [FieldOffset(32)] public uint SizeHigh;
        [FieldOffset(36)] public uint SizeLow;
        [FieldOffset(44)] public uint IndexHigh;
        [FieldOffset(48)] public uint IndexLow;
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct WinBasicInfo
    {
        [FieldOffset(16)] public long Modified;
        [FieldOffset(24)] public long Changed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes
    {
        public uint Length;
        public IntPtr RootDirectory;
        public IntPtr ObjectName;
        public uint Attributes;
        public IntPtr SecurityDescriptor;
        public IntPtr SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock
    {
        public IntPtr Status;
        public UIntPtr Information;
    }

    [DllImport("libSystem.B.dylib", EntryPoint = "open")]
    private static extern int MacOpen([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
    [DllImport("libSystem.B.dylib", EntryPoint = "fstat")]
    private static extern int MacStat(SafeFileHandle handle, out DarwinStat result);
    [DllImport("libSystem.B.dylib", EntryPoint = "fstat$INODE64")]
    private static extern int MacStatInode64(SafeFileHandle handle, out DarwinStat result);
    [DllImport("libc", EntryPoint = "openat")]
    private static extern int LinuxOpenAt(int parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
    [DllImport("libc", EntryPoint = "openat")]
    private static extern int LinuxOpenChild(SafeFileHandle parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
    [DllImport("libc", EntryPoint = "statx")]
    private static extern int LinuxStat(SafeFileHandle handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, out Statx result);
    [DllImport("ntdll.dll", EntryPoint = "NtOpenFile", ExactSpelling = true)]
    private static extern int WindowsOpen(out IntPtr handle, uint access, ref ObjectAttributes attributes,
        out IoStatusBlock status, uint share, uint options);
    [DllImport("kernel32.dll", EntryPoint = "GetFileType")]
    private static extern uint WindowsFileType(SafeFileHandle handle);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandle")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WindowsFileInfo(SafeFileHandle handle, out WinFileInfo result);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WindowsBasicInfo(SafeFileHandle handle, int information, out WinBasicInfo result, uint size);
}
