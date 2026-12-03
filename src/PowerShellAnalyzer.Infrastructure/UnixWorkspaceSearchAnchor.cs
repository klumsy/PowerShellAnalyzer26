using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

// The native backends are enabled only for verified ABIs. No path-based scoped fallback.
internal sealed class UnixWorkspaceSearchAnchor(
    SafeFileHandle root, string logicalRoot, string canonicalRoot, UnixWorkspaceSearchAnchor.FileId id) : IDisposable
{
    private const int ReadFlags = 0x4 | 0x01000000; // O_NONBLOCK | O_CLOEXEC
    private const int NoFollow = 0x100;
    private const int DirectoryFlag = 0x00100000;
    private const int NoSymlinksInPath = 0x20000000;
    private const int PathMax = 1024;
    private const int TypeMask = 0xf000;
    private const int RegularFile = 0x8000;
    private const int CaseSensitive = 11; // _PC_CASE_SENSITIVE
    internal const byte DirectoryEntry = 4;
    internal const byte RegularEntry = 8;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly object _gate = new();
    private bool _disposed;

    internal static UnixWorkspaceSearchAnchor? Capture(string path, CancellationToken token)
    {
        if (!LinuxWorkspaceSearchNative.IsSupported &&
            !(OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64)) return null;
        token.ThrowIfCancellationRequested();
        var logical = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var handle = OpenPath(logical, DirectoryFlag);
        try
        {
            if (GetStat(handle) is not { } stat || (stat.Mode & TypeMask) != 0x4000) return null;
            var resolved = new byte[OperatingSystem.IsLinux() ? LinuxWorkspaceSearchNative.PathMax : PathMax];
            if (RealPath(logical, resolved) == IntPtr.Zero) return null;
            var length = Array.IndexOf(resolved, (byte)0);
            if (length <= 0) return null;
            var canonical = Utf8.GetString(resolved, 0, length);
            var anchor = new UnixWorkspaceSearchAnchor(handle, logical, canonical, stat.Identity);
            anchor.CheckCurrent(token);
            if (OperatingSystem.IsLinux())
            {
                // Probe the exact scoped resolution flags before offering the feature (including seccomp).
                using var scoped = anchor.OpenDirectory(string.Empty, token);
                if (GetStat(scoped)?.Identity != stat.Identity) return null;
            }
            handle = null!;
            return anchor;
        }
        catch (Exception error) when (error is IOException or DecoderFallbackException)
        {
            return null;
        }
        finally
        {
            handle?.Dispose();
        }
    }

    internal void CheckCurrent(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Volatile.Read(ref _disposed)) throw new IOException("The workspace search root was retired.");
        using var logical = OpenPath(logicalRoot, DirectoryFlag);
        using var canonical = OpenPath(canonicalRoot, DirectoryFlag | NoSymlinksInPath);
        if (GetStat(logical)?.Identity != id || GetStat(canonical)?.Identity != id)
        {
            throw new IOException("The workspace path no longer identifies the opened folder. Reopen the workspace to search.");
        }
    }

    internal string? GetRelativePath(string path) =>
        WorkspaceFileDiscovery.GetDescendantRelativePath(logicalRoot, path) ??
        WorkspaceFileDiscovery.GetDescendantRelativePath(canonicalRoot, path);

    internal string GetCanonicalPath(string relative) => Path.Combine(canonicalRoot, relative);

    internal FileStream? OpenRead(string relative, CancellationToken token, out FileWitness witness, out SafeFileHandle? retainedParent)
    {
        witness = default;
        retainedParent = null;
        var parent = OpenDirectory(Path.GetDirectoryName(relative) ?? string.Empty, token);
        try
        {
            if (GetStat(parent) is not { } directory) return null;
            var file = OperatingSystem.IsLinux()
                ? OpenLinuxRelative(relative, LinuxWorkspaceSearchNative.OpenRegular, token)
                : OpenAt(parent, Path.GetFileName(relative), flags: 0);
            try
            {
                if (GetStat(file) is not { } attributes || (attributes.Mode & TypeMask) != RegularFile) return null;
                witness = new(new(attributes.Identity, directory.Identity),
                    OperatingSystem.IsMacOS() && FPathConf(parent, CaseSensitive) == 0);
                var stream = new FileStream(file, FileAccess.Read);
                retainedParent = parent;
                parent = null!;
                file = null!;
                return stream;
            }
            finally
            {
                file?.Dispose();
            }
        }
        finally
        {
            parent?.Dispose();
        }
    }

    internal FileWitness? ProbeFile(string relative, CancellationToken token)
    {
        using var stream = OpenRead(relative, token, out var witness, out var retainedParent);
        using var parent = retainedParent;
        return stream is not null && IsVisibleFile(relative, witness) ? witness : null;
    }

    internal bool IsVisibleFile(string relative, FileWitness witness)
    {
        // The bytes came from the relative open. Only publish a path that still identifies that file.
        var path = GetCanonicalPath(relative);
        using var parent = OpenPath(Path.GetDirectoryName(path)!, DirectoryFlag | NoSymlinksInPath);
        if (GetStat(parent)?.Identity != witness.Identity.Parent) return false;
        using var visible = OpenPath(path, NoSymlinksInPath);
        return GetStat(visible)?.Identity == witness.Identity.File;
    }

    internal WorkspaceFileSnapshot Scan(string folder, Func<string, bool> includeDirectory, Func<string, bool> includeFile,
        CancellationToken token, Func<string, bool, bool>? includePath = null)
    {
        var files = new List<WorkspaceFileMatch>();
        var pending = new Queue<string>();
        pending.Enqueue(folder);
        var folders = 1;
        var entries = 0;
        var skipped = 0;
        var capped = false;
        while (pending.TryDequeue(out var relative))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                foreach (var (name, kind) in ReadDirectory(relative, token))
                {
                    if (++entries > WorkspaceFileDiscovery.MaxEntries || files.Count == WorkspaceFileDiscovery.MaxFiles)
                        return new(files, true, skipped);
                    var child = Path.Combine(relative, name);
                    if (includePath?.Invoke(child[(folder.Length + 1)..], kind == DirectoryEntry) == false)
                        continue;
                    if (kind == DirectoryEntry && includeDirectory(name))
                    {
                        if (folders < WorkspaceFileDiscovery.MaxFolders)
                        {
                            pending.Enqueue(child);
                            folders++;
                        }
                        else capped = true;
                    }
                    else if (kind == RegularEntry && includeFile(name))
                    {
                        files.Add(new(Path.Combine(logicalRoot, child), child[(folder.Length + 1)..]));
                    }
                }
            }
            catch (IOException) when (relative != folder)
            {
                skipped++;
            }
        }
        return new(files, capped, skipped);
    }

    private IEnumerable<(string Name, byte Kind)> ReadDirectory(string relative, CancellationToken token)
    {
        using var fd = OpenDirectory(relative, token);
        foreach (var (name, hint) in EnumerateOpenedDirectory(fd, token))
        {
            var kind = hint;
            if (OperatingSystem.IsLinux() && kind == 0)
            {
                using var metadata = OpenLinuxRelative(Path.Combine(relative, name), LinuxWorkspaceSearchNative.OpenMetadata, token);
                kind = (GetStat(metadata)?.Mode & TypeMask) switch
                {
                    0x4000 => DirectoryEntry,
                    RegularFile => RegularEntry,
                    _ => 0
                };
            }
            yield return (name, kind);
        }
    }

    internal static IEnumerable<(string Name, byte Kind)> EnumerateOpenedDirectory(SafeFileHandle fd, CancellationToken token,
        bool strict = false)
    {
        if (fd.IsInvalid) throw new IOException("The selected folder is unavailable or passes through a link.");
        var dir = FdOpenDir(fd);
        if (dir == IntPtr.Zero) throw new IOException("Could not enumerate the selected folder.");
        fd.SetHandleAsInvalid(); // closedir now owns this descriptor.
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var entry = ReadDir(dir);
                if (entry == IntPtr.Zero)
                {
                    if (Marshal.GetLastPInvokeError() != 0) throw new IOException("Could not enumerate the selected folder.");
                    yield break;
                }
                var linux = OperatingSystem.IsLinux();
                // Both layouts have reclen at 16. Linux dirent64 uses a NUL-terminated name.
                var nameOffset = linux ? 19 : 21;
                var room = (ushort)Marshal.ReadInt16(entry, 16) - nameOffset;
                if (room <= 0 || room > (linux ? LinuxWorkspaceSearchNative.PathMax : PathMax))
                {
                    if (strict) throw new IOException("A directory entry could not be read.");
                    continue;
                }
                var length = linux ? LinuxNameLength(entry, room) : (ushort)Marshal.ReadInt16(entry, 18);
                if (length <= 0 || length >= room)
                {
                    if (strict) throw new IOException("A directory entry has an invalid name.");
                    continue;
                }
                var bytes = new byte[length];
                Marshal.Copy(IntPtr.Add(entry, nameOffset), bytes, 0, length);
                string name;
                try { name = Utf8.GetString(bytes); }
                catch (DecoderFallbackException) when (!strict) { continue; }
                if (name is "." or ".." || name.Contains('/') || name.Contains('\0')) continue;
                yield return (name, Marshal.ReadByte(entry, linux ? 18 : 20));
            }
        }
        finally
        {
            CloseDir(dir);
        }
    }

    private SafeFileHandle OpenDirectory(string relative, CancellationToken token)
    {
        if (OperatingSystem.IsLinux())
            return OpenLinuxRelative(relative.Length == 0 ? "." : relative, LinuxWorkspaceSearchNative.OpenDirectory, token);

        SafeFileHandle handle;
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            handle = _disposed ? new SafeFileHandle(new IntPtr(-1), true) : OpenAt(root, ".", DirectoryFlag);
        }

        try
        {
            foreach (var segment in relative.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                token.ThrowIfCancellationRequested();
                if (handle.IsInvalid) break;
                var next = OpenAt(handle, segment, DirectoryFlag);
                handle.Dispose();
                handle = next;
            }
            var result = handle;
            handle = null!;
            return result;
        }
        finally
        {
            handle?.Dispose();
        }
    }

    private SafeFileHandle OpenLinuxRelative(string relative, Func<int, string, SafeFileHandle> open, CancellationToken token)
    {
        var retained = false;
        try
        {
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                if (_disposed) return new SafeFileHandle(new IntPtr(-1), true);
                root.DangerousAddRef(ref retained);
            }
            // The UI can retire the workspace without waiting on a native path lookup.
            return open(root.DangerousGetHandle().ToInt32(), relative);
        }
        finally
        {
            if (retained) root.DangerousRelease();
        }
    }

    private static int LinuxNameLength(IntPtr entry, int room)
    {
        for (var length = 0; length < room; length++)
        {
            if (Marshal.ReadByte(entry, 19 + length) == 0) return length;
        }
        return -1;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            Volatile.Write(ref _disposed, true);
            root.Dispose();
        }
    }

    // Darwin rejects O_NOFOLLOW and O_NOFOLLOW_ANY together.
    private static SafeFileHandle OpenPath(string path, int flags) =>
        OperatingSystem.IsLinux()
            ? LinuxWorkspaceSearchNative.OpenAbsolute(path, (flags & DirectoryFlag) != 0, (flags & NoSymlinksInPath) != 0)
            : new((IntPtr)NativeOpen(path, ReadFlags | flags | ((flags & NoSymlinksInPath) == 0 ? NoFollow : 0)), ownsHandle: true);
    private static SafeFileHandle OpenAt(SafeFileHandle parent, string name, int flags) =>
        new((IntPtr)NativeOpenAt(parent, name, ReadFlags | NoFollow | flags), ownsHandle: true);
    internal static FileStat? GetStat(SafeFileHandle handle) =>
        handle.IsInvalid ? null : OperatingSystem.IsLinux()
            ? LinuxWorkspaceSearchNative.ReadStat(handle)
            : FStat(handle, out var stat) == 0 ? new FileStat(new(unchecked((uint)stat.Device), stat.Inode), stat.Mode) : null;

    internal static bool IsRegularFile(SafeFileHandle handle) => GetStat(handle) is { } stat && (stat.Mode & TypeMask) == RegularFile;

    internal readonly record struct FileId(ulong Device, ulong Inode);
    internal readonly record struct FileStat(FileId Identity, ushort Mode);
    internal sealed record UnixFileIdentity(FileId File, FileId Parent) : WorkspaceSearchFileIdentity;
    internal readonly record struct FileWitness(UnixFileIdentity Identity, bool CaseInsensitive);

    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct DarwinStat
    {
        [FieldOffset(0)] public int Device;
        [FieldOffset(4)] public ushort Mode;
        [FieldOffset(8)] public ulong Inode;
    }

    [DllImport("libc", EntryPoint = "realpath")]
    private static extern IntPtr RealPath([MarshalAs(UnmanagedType.LPUTF8Str)] string path, [Out] byte[] result);
    [DllImport("libc", EntryPoint = "open")]
    private static extern int NativeOpen([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
    [DllImport("libc", EntryPoint = "openat")]
    private static extern int NativeOpenAt(SafeFileHandle parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int flags);
    [DllImport("libc", EntryPoint = "fstat")]
    private static extern int FStat(SafeFileHandle fd, out DarwinStat stat);
    [DllImport("libc", EntryPoint = "fpathconf")]
    private static extern long FPathConf(SafeFileHandle fd, int name);
    [DllImport("libc", EntryPoint = "fdopendir")]
    private static extern IntPtr FdOpenDir(SafeFileHandle fd);
    [DllImport("libc", EntryPoint = "readdir", SetLastError = true)]
    private static extern IntPtr ReadDir(IntPtr directory);
    [DllImport("libc", EntryPoint = "closedir")]
    private static extern int CloseDir(IntPtr directory);
}
