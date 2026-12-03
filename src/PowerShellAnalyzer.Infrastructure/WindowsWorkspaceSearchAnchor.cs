using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

internal sealed class WindowsWorkspaceSearchAnchor(SafeFileHandle root, string logicalRoot, WindowsWorkspaceSearchAnchor.FileId rootId)
    : WorkspaceSearchAnchor
{
    private const uint ReadData = 1, ReadAttributes = 0x80, Synchronize = 0x100000;
    private const uint ShareRead = 1, ShareReadWrite = 3, ShareAll = 7, OpenExisting = 3;
    private const uint NtOpenExisting = 1, DirectoryOnly = 1, FileOnly = 0x40;
    private const uint SynchronousIo = 0x20, OpenReparsePoint = 0x00200000, BackupSemantics = 0x02000000;
    private const uint DontReparse = 0x1000;
    private const int DirectoryInfo = 14, RestartDirectoryInfo = 15, NoMoreFiles = 18;
    private const int DirectoryEntryHeader = 68;
    private const FileAttributes RejectedAttributes = FileAttributes.ReparsePoint | FileAttributes.Device;
    private readonly object _gate = new();
    private bool _disposed;

    internal static WindowsWorkspaceSearchAnchor? Capture(string path, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows() ||
            RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64)) return null;
        token.ThrowIfCancellationRequested();
        var logical = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var drive = Path.GetPathRoot(logical);
        if (drive is not { Length: 3 } || drive[1] != ':') return null;
        SafeFileHandle? handle = null;
        try
        {
            var info = new DriveInfo(drive);
            if (info.DriveType != DriveType.Fixed || !info.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
                return null;
            handle = OpenRoot(logical);
            if (handle is null || Identity(handle, directory: true) is not { } id) return null;
            var anchor = new WindowsWorkspaceSearchAnchor(handle, logical, id);
            anchor.CheckCurrent(token);
            handle = null;
            return anchor;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        finally { handle?.Dispose(); }
    }

    internal override void CheckCurrent(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Volatile.Read(ref _disposed)) throw new IOException("The workspace search root was retired.");
        using var visible = OpenRoot(logicalRoot);
        if (Identity(visible, directory: true) != rootId)
            throw new IOException("The workspace path no longer identifies the opened folder. Reopen the workspace to search.");
    }

    internal override string? GetRelativePath(string path)
    {
        // A case-folded prefix could name a different sibling in a case-sensitive NTFS directory.
        return WorkspaceFileDiscovery.GetDescendantRelativePath(logicalRoot, path) is { } candidate &&
            string.Equals(Path.GetFullPath(path), GetCanonicalPath(candidate), StringComparison.Ordinal)
            ? candidate.Replace('\\', '/') : null;
    }

    internal override string GetCanonicalPath(string relative) => Path.Combine(logicalRoot, relative.Replace('/', '\\'));

    internal override WorkspaceFileSnapshot Scan(string folder, Func<string, bool> includeDirectory,
        Func<string, bool> includeFile, CancellationToken token, Func<string, bool, bool>? includePath)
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
                using var directory = OpenFromRoot(relative, directory: true, ReadData, ShareAll);
                if (Identity(directory, directory: true) is null)
                    throw new IOException("The selected folder is unavailable or passes through a reparse point.");
                foreach (var (name, attributes) in ReadDirectory(directory!, token))
                {
                    if (++entries > WorkspaceFileDiscovery.MaxEntries || files.Count == WorkspaceFileDiscovery.MaxFiles)
                        return new(files, true, skipped);
                    if ((attributes & RejectedAttributes) != 0) continue;
                    var child = $"{relative}/{name}";
                    var childRelative = child[(folder.Length + 1)..];
                    var isDirectory = (attributes & FileAttributes.Directory) != 0;
                    if (includePath?.Invoke(childRelative, isDirectory) == false) continue;
                    if (isDirectory && includeDirectory(name))
                    {
                        if (folders++ < WorkspaceFileDiscovery.MaxFolders) pending.Enqueue(child);
                        else capped = true;
                    }
                    else if (!isDirectory && includeFile(name))
                        files.Add(new(GetCanonicalPath(child), childRelative));
                }
            }
            catch (IOException) when (relative != folder) { skipped++; }
        }
        return new(files, capped, skipped);
    }

    internal override FileStream? OpenRead(string relative, CancellationToken token, out FileWitness witness,
        out IDisposable? retainedParent)
    {
        token.ThrowIfCancellationRequested();
        witness = default;
        retainedParent = null;
        var separator = relative.LastIndexOf('/');
        if (separator < 0) return null; // Folder search only reads descendants of a workspace folder.
        var parent = OpenFromRoot(relative[..separator], directory: true, 0, ShareReadWrite);
        SafeFileHandle? file = null;
        try
        {
            if (Identity(parent, directory: true) is not { } parentId) return null;
            file = OpenFromRoot(relative, directory: false, ReadData, ShareRead);
            if (Identity(file, directory: false) is not { } fileId || fileId.Volume != rootId.Volume) return null;
            witness = new(new WindowsFileIdentity(fileId, parentId), CaseInsensitive: false);
            if (!IsVisibleFile(relative, witness)) return null;
            var stream = new FileStream(file!, FileAccess.Read);
            retainedParent = parent;
            file = null;
            parent = null;
            return stream;
        }
        finally
        {
            file?.Dispose();
            parent?.Dispose();
        }
    }

    internal override bool IsVisibleFile(string relative, FileWitness witness)
    {
        var separator = relative.LastIndexOf('/');
        if (separator < 0 || witness.Identity is not WindowsFileIdentity expected) return false;
        using var parent = OpenFromRoot(relative[..separator], directory: true, 0, ShareAll);
        if (Identity(parent, directory: true) != expected.Parent) return false;
        using var file = OpenRelative(parent!, relative[(separator + 1)..], directory: false, 0, ShareAll);
        return Identity(file, directory: false) == expected.File;
    }

    private SafeFileHandle? OpenFromRoot(string relative, bool directory, uint access, uint share)
    {
        lock (_gate)
        {
            if (_disposed) throw new IOException("The workspace search root was retired.");
            return OpenRelative(root, relative, directory, access, share);
        }
    }

    private static SafeFileHandle? OpenRoot(string path)
    {
        var drive = Path.GetPathRoot(path)!;
        var volume = OpenFile(@"\\?\" + drive, ReadData | ReadAttributes | Synchronize, ShareAll, IntPtr.Zero,
            OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
        try
        {
            if (Identity(volume, directory: true) is null) return null;
            if (path.Length > drive.Length)
                return OpenRelative(volume, path[drive.Length..].Replace('\\', '/'), directory: true, ReadData, ShareAll);
            var result = volume;
            volume = null!;
            return result;
        }
        finally { volume?.Dispose(); }
    }

    private static SafeFileHandle? OpenRelative(SafeFileHandle parent, string relative, bool directory, uint access, uint share)
    {
        if (relative.Length == 0 || relative.Length >= short.MaxValue || relative.Split('/').Any(part => !IsComponent(part)))
            return null;
        var text = Marshal.StringToHGlobalUni(relative.Replace('/', '\\'));
        var name = Marshal.AllocHGlobal(Marshal.SizeOf<NativeString>());
        try
        {
            var length = checked((ushort)(relative.Length * sizeof(char)));
            Marshal.StructureToPtr(new NativeString { Length = length, Capacity = (ushort)(length + sizeof(char)), Buffer = text }, name, false);
            var attributes = new ObjectAttributes { Length = Marshal.SizeOf<ObjectAttributes>(), Root = parent.DangerousGetHandle(),
                Name = name, Attributes = DontReparse };
            // Resolve from the retained directory object; never retry this open using an absolute path.
            var status = NtCreateFile(out var opened, access | ReadAttributes | Synchronize, ref attributes, out _,
                IntPtr.Zero, 0, share, NtOpenExisting, SynchronousIo | OpenReparsePoint | (directory ? DirectoryOnly : FileOnly), IntPtr.Zero, 0);
            GC.KeepAlive(parent);
            if (status >= 0 && !opened.IsInvalid) return opened;
            opened?.Dispose();
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(name);
            Marshal.FreeHGlobal(text);
        }
    }

    private static IEnumerable<(string Name, FileAttributes Attributes)> ReadDirectory(SafeFileHandle directory, CancellationToken token)
    {
        var buffer = new byte[32768];
        var info = RestartDirectoryInfo;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (!GetDirectoryInfo(directory, info, buffer, (uint)buffer.Length))
            {
                if (Marshal.GetLastPInvokeError() == NoMoreFiles) yield break;
                throw new IOException("Could not enumerate the selected folder.");
            }
            info = DirectoryInfo;
            for (var offset = 0; ;)
            {
                token.ThrowIfCancellationRequested();
                var entry = DecodeDirectoryEntry(buffer, offset);
                if (IsComponent(entry.Name)) yield return (entry.Name, entry.Attributes);
                if (entry.Next == 0) break;
                offset += entry.Next;
            }
        }
    }

    private static (string Name, FileAttributes Attributes, int Next) DecodeDirectoryEntry(byte[] buffer, int offset)
    {
        var entry = buffer.AsSpan(offset);
        var next = BinaryPrimitives.ReadInt32LittleEndian(entry);
        var attributes = (FileAttributes)BinaryPrimitives.ReadUInt32LittleEndian(entry[56..]);
        var length = BinaryPrimitives.ReadInt32LittleEndian(entry[60..]);
        if (length is <= 0 or > 510 || (length & 1) != 0 || length > entry.Length - DirectoryEntryHeader ||
            next != 0 && (next < DirectoryEntryHeader + length || next > entry.Length - DirectoryEntryHeader))
            throw new IOException("The selected folder returned an invalid entry.");
        return (new string(MemoryMarshal.Cast<byte, char>(entry.Slice(DirectoryEntryHeader, length))), attributes, next);
    }

    private static bool IsComponent(string name) => name is { Length: > 0 and <= 255 } and not ("." or "..") &&
        !name.EndsWith('.') && !name.EndsWith(' ') && name.AsSpan().IndexOfAny("/\\:\0") < 0;

    private static FileId? Identity(SafeFileHandle? handle, bool directory) =>
        handle is { IsInvalid: false } && GetFileType(handle) == 1 && GetFileInfo(handle, out var info) &&
        (info.Attributes & (RejectedAttributes | FileAttributes.Directory)) == (directory ? FileAttributes.Directory : 0)
            ? new(info.Volume, info.IndexHigh, info.IndexLow) : null;

    public override void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            Volatile.Write(ref _disposed, true);
            root.Dispose();
        }
    }

    internal readonly record struct FileId(uint Volume, uint High, uint Low);
    private sealed record WindowsFileIdentity(FileId File, FileId Parent) : WorkspaceSearchFileIdentity;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeString
    {
        public ushort Length, Capacity;
        public IntPtr Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes
    {
        public int Length;
        public IntPtr Root, Name;
        public uint Attributes;
        public IntPtr SecurityDescriptor, SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock
    {
        public IntPtr Status;
        public UIntPtr Information;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfo
    {
        public FileAttributes Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime, AccessTime, WriteTime;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtCreateFile(out SafeFileHandle handle, uint access, ref ObjectAttributes attributes,
        out IoStatusBlock status, IntPtr allocationSize, uint fileAttributes, uint share, uint disposition, uint options, IntPtr ea, uint eaLength);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle OpenFile(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetFileType(SafeFileHandle handle);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandle", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInfo(SafeFileHandle handle, out FileInfo info);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDirectoryInfo(SafeFileHandle handle, int informationClass, [Out] byte[] buffer, uint size);
}
