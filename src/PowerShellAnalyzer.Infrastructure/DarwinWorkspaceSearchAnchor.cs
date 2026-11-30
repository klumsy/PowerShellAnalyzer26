using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

// The ABI below is deliberately limited to the macOS arm64 SDK. No path-based scoped fallback.
internal sealed class DarwinWorkspaceSearchAnchor(
    SafeFileHandle root, string logicalRoot, string canonicalRoot, DarwinWorkspaceSearchAnchor.FileId id) : IDisposable
{
    private const int ReadFlags = 0x4 | 0x01000000; // O_NONBLOCK | O_CLOEXEC
    private const int NoFollow = 0x100;
    private const int DirectoryFlag = 0x00100000;
    private const int NoSymlinksInPath = 0x20000000;
    private const int PathMax = 1024;
    private const int TypeMask = 0xf000;
    private const int RegularFile = 0x8000;
    private const int CaseSensitive = 11; // _PC_CASE_SENSITIVE
    private const byte DirectoryEntry = 4;
    private const byte RegularEntry = 8;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly object _gate = new();

    internal static DarwinWorkspaceSearchAnchor? Capture(string path, CancellationToken token)
    {
        if (!OperatingSystem.IsMacOS() || RuntimeInformation.ProcessArchitecture != Architecture.Arm64) return null;
        token.ThrowIfCancellationRequested();
        var logical = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var handle = OpenPath(logical, DirectoryFlag);
        try
        {
            if (GetStat(handle) is not { } stat) return null;
            var resolved = new byte[PathMax];
            if (RealPath(logical, resolved) == IntPtr.Zero) return null;
            var length = Array.IndexOf(resolved, (byte)0);
            if (length <= 0) return null;
            var canonical = Utf8.GetString(resolved, 0, length);
            var anchor = new DarwinWorkspaceSearchAnchor(handle, logical, canonical, stat.Identity);
            anchor.CheckCurrent(token);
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
        if (root.IsClosed) throw new IOException("The workspace search root was retired.");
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
            var file = OpenAt(parent, Path.GetFileName(relative), flags: 0);
            try
            {
                if (GetStat(file) is not { } attributes || (attributes.Mode & TypeMask) != RegularFile) return null;
                witness = new(new(attributes.Identity, directory.Identity), FPathConf(parent, CaseSensitive) == 0);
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
        CancellationToken token)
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
                // Darwin arm64 struct dirent: reclen at 16, namlen at 18, type at 20, name at 21.
                var length = (ushort)Marshal.ReadInt16(entry, 18);
                if (length == 0 || length >= PathMax || 21 + length >= (ushort)Marshal.ReadInt16(entry, 16))
                    continue;
                var bytes = new byte[length];
                Marshal.Copy(IntPtr.Add(entry, 21), bytes, 0, length);
                string name;
                try { name = Utf8.GetString(bytes); }
                catch (DecoderFallbackException) { continue; }
                if (name is not ("." or "..") && !name.Contains('/') && !name.Contains('\0'))
                    yield return (name, Marshal.ReadByte(entry, 20));
            }
        }
        finally
        {
            CloseDir(dir);
        }
    }

    private SafeFileHandle OpenDirectory(string relative, CancellationToken token)
    {
        SafeFileHandle handle;
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            handle = root.IsClosed ? new SafeFileHandle(new IntPtr(-1), true) : OpenAt(root, ".", DirectoryFlag);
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

    public void Dispose()
    {
        lock (_gate) root.Dispose();
    }

    // Darwin rejects O_NOFOLLOW and O_NOFOLLOW_ANY together.
    private static SafeFileHandle OpenPath(string path, int flags) =>
        new((IntPtr)NativeOpen(path, ReadFlags | flags | ((flags & NoSymlinksInPath) == 0 ? NoFollow : 0)), ownsHandle: true);
    private static SafeFileHandle OpenAt(SafeFileHandle parent, string name, int flags) =>
        new((IntPtr)NativeOpenAt(parent, name, ReadFlags | NoFollow | flags), ownsHandle: true);
    private static DarwinStat? GetStat(SafeFileHandle handle) =>
        !handle.IsInvalid && FStat(handle, out var stat) == 0 ? stat : null;

    internal readonly record struct FileId(int Device, ulong Inode);
    internal sealed record DarwinFileIdentity(FileId File, FileId Parent) : WorkspaceSearchFileIdentity;
    internal readonly record struct FileWitness(DarwinFileIdentity Identity, bool CaseInsensitive);

    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct DarwinStat
    {
        [FieldOffset(0)] public int Device;
        [FieldOffset(4)] public ushort Mode;
        [FieldOffset(8)] public ulong Inode;
        public readonly FileId Identity => new(Device, Inode);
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
