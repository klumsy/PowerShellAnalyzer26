using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PowerShellAnalyzer.Infrastructure;

internal static partial class WorkspaceEntryMutation
{
    private const uint WindowsCopyDelete = 0x10000, WindowsCopyRead = 0x80000000, WindowsCopyWrite = 0x40000000;
    private const uint WindowsReadAttributes = 0x80, WindowsShareRead = 1, WindowsShareWrite = 2;

    private static void CopyWindowsFolder(string sourceRoot, string[] source, string workspace, string[] destination, string temporary,
        string name, FolderCopyBudget budget)
    {
        var pins = new List<SafeFileHandle>();
        try
        {
            var from = PinWindowsCopyPath(sourceRoot, source, pins, budget.Token);
            var sourceIdentity = GetWindowsCopyIdentity(pins[^1], directory: true);
            var to = PinWindowsCopyPath(workspace, destination, pins, budget.Token, sourceIdentity);
            var tempPath = Path.Combine(to, temporary);
            CreateWindowsFolderExclusive(tempPath);
            using var stage = OpenWindowsCopy(tempPath, directory: true, WindowsCopyDelete);
            var stageIdentity = GetWindowsCopyIdentity(stage, directory: true);
            var journal = new List<WindowsCopiedEntry>();
            var published = false;
            try
            {
                CopyTree(from, tempPath, journal, 0);
                budget.Token.ThrowIfCancellationRequested();
                PublishWindowsFolder(stage, Path.Combine(to, name));
                published = true;
            }
            finally
            {
                if (!published && ReadWindowsCopyIdentity(stage, directory: true) == stageIdentity)
                    RemoveWindowsCopy(stage, tempPath, journal);
            }
        }
        finally
        {
            foreach (var pin in pins) pin.Dispose();
        }

        void CopyTree(string from, string to, List<WindowsCopiedEntry> entries, int depth)
        {
            budget.CheckDepth(depth);
            foreach (var child in Directory.EnumerateFileSystemEntries(from))
            {
                budget.AddEntry();
                var childName = Path.GetFileName(child);
                if (IsTransferStagingName(childName)) throw new IOException("A copy is already staged inside the source folder.");
                var output = Path.Combine(to, childName);
                var attributes = File.GetAttributes(child);
                if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0 || !IsComponent(childName))
                    throw new IOException(UnlinkedCopyEntry);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    using var input = OpenWindowsCopy(child, directory: true);
                    CreateWindowsFolderExclusive(output);
                    using var target = OpenWindowsCopy(output, directory: true);
                    var children = new List<WindowsCopiedEntry>();
                    entries.Add(new(childName, GetWindowsCopyIdentity(target, directory: true), children));
                    CopyTree(child, output, children, depth + 1);
                }
                else
                {
                    using var read = OpenWindowsCopy(child, directory: false, WindowsCopyRead);
                    using var write = OpenWindowsCopy(output, directory: false, WindowsCopyWrite, create: true);
                    entries.Add(new(childName, GetWindowsCopyIdentity(write, directory: false), null));
                    using var reader = new FileStream(read, FileAccess.Read);
                    using var writer = new FileStream(write, FileAccess.Write);
                    budget.Copy(reader, writer);
                }
            }
        }
    }

    private static string PinWindowsCopyPath(string root, string[] segments, List<SafeFileHandle> pins, CancellationToken token,
        WindowsCopyIdentity? forbidden = null)
    {
        var drive = Path.GetPathRoot(root)!;
        if (drive.Length != 3 || drive[1] != ':') throw new IOException("Copy requires a local drive.");
        var cursor = drive;
        Pin(cursor);
        var parts = Path.GetRelativePath(drive, root).Split(Path.DirectorySeparatorChar).Where(part => part != ".");
        foreach (var part in parts.Concat(segments))
        {
            cursor = Path.Combine(cursor, part);
            Pin(cursor);
        }
        return cursor;

        void Pin(string path)
        {
            token.ThrowIfCancellationRequested();
            var handle = OpenWindowsCopy(path, directory: true);
            pins.Add(handle);
            if (forbidden is { } id && GetWindowsCopyIdentity(handle, directory: true) == id)
                throw new IOException("A folder cannot be pasted into itself or one of its children.");
        }
    }

    private static void CreateWindowsFolderExclusive(string path)
    {
        if (!CreateDirectory(WindowsExtendedCopyPath(path), IntPtr.Zero))
        {
            var error = Marshal.GetLastPInvokeError();
            throw CreateError(error is 80 or 183, error);
        }
    }

    private static SafeFileHandle OpenWindowsCopy(string path, bool directory, uint access = 0, bool create = false)
    {
        const uint openExisting = 3, createNew = 1, noFollow = 0x00200000, backupSemantics = 0x02000000;
        // Omit share-delete so validated parent paths cannot be replaced during traversal.
        var share = create ? 0 : directory ? WindowsShareRead | WindowsShareWrite : WindowsShareRead;
        var handle = CreateWindowsCopyHandle(WindowsExtendedCopyPath(path), access | WindowsReadAttributes, share, IntPtr.Zero,
            create ? createNew : openExisting, noFollow | backupSemantics, IntPtr.Zero);
        if (ReadWindowsCopyIdentity(handle, directory) is not null) return handle;
        var error = Marshal.GetLastPInvokeError();
        var invalid = handle.IsInvalid;
        handle.Dispose();
        throw invalid ? CreateError(error is 80 or 183, error) : new IOException(UnlinkedCopyEntry);
    }

    private static string WindowsExtendedCopyPath(string path) => @"\\?\" + path;

    private static WindowsCopyIdentity GetWindowsCopyIdentity(SafeFileHandle opened, bool directory) =>
        ReadWindowsCopyIdentity(opened, directory) ?? throw new IOException(UnlinkedCopyEntry);

    private static WindowsCopyIdentity? ReadWindowsCopyIdentity(SafeFileHandle handle, bool directory)
    {
        if (handle.IsInvalid || WindowsCopyFileType(handle) != 1 || !ReadWindowsCopyInfo(handle, out var info) ||
            (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) !=
                (directory ? FileAttributes.Directory : 0)) return null;
        return new(info.Volume, info.IndexHigh, info.IndexLow);
    }

    private static void PublishWindowsFolder(SafeFileHandle folder, string destination)
    {
        // FILE_RENAME_INFO with ReplaceIfExists false. Rename the retained folder, not a path reopened after validation.
        var characters = WindowsExtendedCopyPath(destination).ToCharArray();
        var pointerOffset = IntPtr.Size;
        var nameOffset = pointerOffset + IntPtr.Size + sizeof(uint);
        var size = nameOffset + (characters.Length + 1) * sizeof(char);
        var info = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.WriteInt32(info, 0, 0);
            Marshal.WriteIntPtr(info, pointerOffset, IntPtr.Zero);
            Marshal.WriteInt32(info, nameOffset - sizeof(uint), characters.Length * sizeof(char));
            Marshal.Copy(characters, 0, IntPtr.Add(info, nameOffset), characters.Length);
            Marshal.WriteInt16(info, size - sizeof(char), 0);
            if (!SetWindowsCopyInfo(folder, 3, info, (uint)size))
            {
                var error = Marshal.GetLastPInvokeError();
                throw CreateError(error is 80 or 183 || Directory.Exists(destination) || File.Exists(destination), error);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(info);
        }
    }

    private static void RemoveWindowsCopy(SafeFileHandle folder, string path, List<WindowsCopiedEntry> entries)
    {
        foreach (var entry in entries)
        {
            try
            {
                var child = Path.Combine(path, entry.Name);
                using var handle = OpenWindowsCopy(child, entry.Children is not null, WindowsCopyDelete);
                if (ReadWindowsCopyIdentity(handle, entry.Children is not null) != entry.Identity) continue;
                if (entry.Children is { } children) RemoveWindowsCopy(handle, child, children);
                else MarkWindowsCopyForDeletion(handle);
            }
            catch (IOException) { }
        }
        MarkWindowsCopyForDeletion(folder);
    }

    private static void MarkWindowsCopyForDeletion(SafeFileHandle entry)
    {
        var info = Marshal.AllocHGlobal(1);
        try
        {
            Marshal.WriteByte(info, 1);
            SetWindowsCopyInfo(entry, 4, info, 1);
        }
        finally { Marshal.FreeHGlobal(info); }
    }

    private readonly record struct WindowsCopyIdentity(uint Volume, uint IndexHigh, uint IndexLow);
    private sealed record WindowsCopiedEntry(string Name, WindowsCopyIdentity Identity, List<WindowsCopiedEntry>? Children);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsCopyInfo
    {
        public FileAttributes Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime, AccessTime, WriteTime;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateWindowsCopyHandle(string path, uint access, uint share, IntPtr securityAttributes,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", EntryPoint = "GetFileType", ExactSpelling = true)]
    private static extern uint WindowsCopyFileType(SafeFileHandle handle);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandle", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadWindowsCopyInfo(SafeFileHandle handle, out WindowsCopyInfo info);

    [DllImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowsCopyInfo(SafeFileHandle handle, int informationClass, IntPtr information, uint size);
}
