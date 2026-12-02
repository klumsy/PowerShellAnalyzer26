using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

internal static partial class WorkspaceEntryMutation
{
    private const string UnlinkedParent = "This operation requires an existing, unlinked workspace folder.";

    internal static void CreateDirectory(string root, string[] segments, string name, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(root) || !WorkspaceEntryName.IsPortable(name) || segments.Any(part => !IsComponent(part)))
        {
            throw new ArgumentException("New Folder needs a workspace path and a single portable folder name.");
        }

        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (OperatingSystem.IsWindows())
        {
            CreateOnWindows(root, segments, name, token);
            return;
        }

        using var parent = OpenUnixParent(root, segments, token);
        token.ThrowIfCancellationRequested();
        // Let the operating system apply the umask.
        var result = OperatingSystem.IsMacOS() ? MkdirAtMac(parent, name, 511) : MkdirAtLinux(parent, name, 511);
        if (result != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            throw CreateError(error == 17, error);
        }
    }

    internal static void Rename(string root, string[] segments, string oldName, string newName, bool isDirectory,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(root) || !IsComponent(oldName) || !WorkspaceEntryName.IsPortable(newName) ||
            segments.Any(part => !IsComponent(part)))
        {
            throw new ArgumentException("Rename requires an existing workspace entry and a single portable name.");
        }
        if (oldName == newName)
        {
            return;
        }
        if (string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("A case-only rename needs an intermediate name.");
        }

        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var parentPath = segments.Length == 0 ? root : Path.Combine(root, Path.Combine(segments));
        var from = Path.Combine(parentPath, oldName);
        if (OperatingSystem.IsWindows())
        {
            var drive = Path.GetPathRoot(parentPath)!;
            CheckWindowsParent(drive, Path.GetRelativePath(drive, parentPath).Split(Path.DirectorySeparatorChar)
                .Where(part => part != ".").ToArray(), token);
            RequireSource();
            token.ThrowIfCancellationRequested();
            // No replacement and no copy to another volume.
            if (!MoveFileEx(from, Path.Combine(parentPath, newName), 0))
            {
                var error = Marshal.GetLastPInvokeError();
                throw CreateError(error is 80 or 183, error);
            }
            return;
        }

        using var parent = OpenUnixParent(root, segments, token);
        RequireSource();
        token.ThrowIfCancellationRequested();
        PublishUnixExclusive(parent, oldName, newName);

        void RequireSource()
        {
            var attributes = File.GetAttributes(from) & (FileAttributes.Directory | FileAttributes.ReparsePoint);
            if (attributes != (isDirectory ? FileAttributes.Directory : 0))
            {
                throw new IOException("The item changed type, or is a link. Refresh Explorer and try again.");
            }
        }
    }

    internal static void Move(string root, string[] sourceParent, string[] destinationParent, string name, bool isDirectory,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(root) || !IsComponent(name) ||
            sourceParent.Any(part => !IsComponent(part)) || destinationParent.Any(part => !IsComponent(part)))
        {
            throw new ArgumentException("Move requires an existing workspace item and folders within its workspace.");
        }

        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        if (sourceParent.SequenceEqual(destinationParent, comparer) ||
            isDirectory && destinationParent.Length > sourceParent.Length &&
            sourceParent.SequenceEqual(destinationParent.Take(sourceParent.Length), comparer) &&
            comparer.Equals(name, destinationParent[sourceParent.Length]))
        {
            throw new IOException("Choose a different folder that is not inside the item being moved.");
        }

        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var fromParent = GetParentPath(sourceParent);
        var toParent = GetParentPath(destinationParent);
        var source = Path.Combine(fromParent, name);
        if (OperatingSystem.IsWindows())
        {
            CheckWindowsMoveParent(fromParent);
            CheckWindowsMoveParent(toParent);
            RequireSource();
            token.ThrowIfCancellationRequested();
            if (!MoveFileEx(source, Path.Combine(toParent, name), 0))
            {
                var error = Marshal.GetLastPInvokeError();
                throw CreateError(error is 80 or 183, error);
            }
            return;
        }

        var flags = GetUnixDirectoryFlags();
        using var anchor = OpenUnixParent(root, [], token);
        using var from = DescendUnixParent(new((IntPtr)OpenAt(anchor, ".", flags), ownsHandle: true), sourceParent, flags, token);
        using var to = DescendUnixParent(new((IntPtr)OpenAt(anchor, ".", flags), ownsHandle: true), destinationParent, flags, token);
        if (UnixWorkspaceSearchAnchor.GetStat(from) is { } fromStat && UnixWorkspaceSearchAnchor.GetStat(to) is { } toStat &&
            fromStat.Identity == toStat.Identity)
        {
            throw new IOException("Choose a different destination folder.");
        }
        RequireSource();
        token.ThrowIfCancellationRequested();
        PublishUnixExclusive(from, name, to, name);

        string GetParentPath(string[] segments) => segments.Length == 0 ? root : Path.Combine(root, Path.Combine(segments));

        void CheckWindowsMoveParent(string parentPath)
        {
            var drive = Path.GetPathRoot(parentPath)!;
            CheckWindowsParent(drive, Path.GetRelativePath(drive, parentPath).Split(Path.DirectorySeparatorChar)
                .Where(part => part != ".").ToArray(), token);
        }

        void RequireSource()
        {
            var type = File.GetAttributes(source) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device);
            if (type != (isDirectory ? FileAttributes.Directory : 0))
            {
                throw new IOException("The item changed type, or is a link. Refresh Explorer and try again.");
            }
        }
    }

    internal static void CopyFile(string root, string[] sourceParent, string[] destinationParent, string sourceName,
        string copyName, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(root) || !IsComponent(sourceName) || !WorkspaceEntryName.IsPortable(copyName) ||
            sourceParent.Any(part => !IsComponent(part)) || destinationParent.Any(part => !IsComponent(part)))
        {
            throw new ArgumentException("Copy requires an existing file, workspace folders, and a single portable name.");
        }
        if (sourceParent.SequenceEqual(destinationParent, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase :
            StringComparer.Ordinal) && string.Equals(sourceName, copyName, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("Choose a different name for the copy.");
        }

        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var temporaryName = $".psa-copy-{Guid.NewGuid():N}.tmp";
        if (OperatingSystem.IsWindows())
        {
            var drive = Path.GetPathRoot(root)!;
            var rootParts = Path.GetRelativePath(drive, root).Split(Path.DirectorySeparatorChar).Where(part => part != ".");
            var fromPath = CheckWindowsParent(drive, [.. rootParts, .. sourceParent], token);
            var toPath = CheckWindowsParent(drive, [.. rootParts, .. destinationParent], token);
            var source = Path.Combine(fromPath, sourceName);
            if ((File.GetAttributes(source) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
            {
                throw new IOException("Only ordinary, unlinked files can be duplicated.");
            }
            var staging = Path.Combine(toPath, temporaryName);
            var ownsStaging = false;
            try
            {
                using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    ownsStaging = true;
                    CopyBytes(input, output, token);
                }
                token.ThrowIfCancellationRequested();
                File.Move(staging, Path.Combine(toPath, copyName), overwrite: false);
                ownsStaging = false;
            }
            finally
            {
                if (ownsStaging)
                {
                    try { File.Delete(staging); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
            }
            return;
        }

        var flags = GetUnixDirectoryFlags();
        using var anchor = OpenUnixParent(root, [], token);
        using var from = DescendUnixParent(new((IntPtr)OpenAt(anchor, ".", flags), ownsHandle: true), sourceParent, flags, token);
        using var to = DescendUnixParent(new((IntPtr)OpenAt(anchor, ".", flags), ownsHandle: true), destinationParent, flags, token);
        var mac = OperatingSystem.IsMacOS();
        var noFollow = mac ? 0x100 : RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 0x8000 : 0x20000;
        var closeOnExec = mac ? 0x01000000 : 0x80000;
        var nonBlockingNoTty = mac ? 0x4 | 0x20000 : 0x800 | 0x100;
        using var inputHandle = new SafeFileHandle((IntPtr)OpenAt(from, sourceName, noFollow | closeOnExec | nonBlockingNoTty), true);
        if (!UnixWorkspaceSearchAnchor.IsRegularFile(inputHandle))
        {
            throw new IOException("Only existing, ordinary, unlinked files can be duplicated.");
        }
        using var inputFile = new FileStream(inputHandle, FileAccess.Read);
        // Stage and publish relative to the retained destination. A partial file never gets the requested name.
        // The runtime shim uses a fixed signature, unlike Darwin's variadic openat.
        const int writeExclusiveUnlinked = 0x0001 | 0x0010 | 0x0020 | 0x0040 | 0x0200;
        const int ownerReadWrite = (int)(UnixFileMode.UserRead | UnixFileMode.UserWrite);
        using var outputHandle = new SafeFileHandle(CreateAt(to, temporaryName, writeExclusiveUnlinked, ownerReadWrite), true);
        if (outputHandle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            throw CreateError(error == 17, error);
        }
        var published = false;
        try
        {
            using (var outputFile = new FileStream(outputHandle, FileAccess.Write))
            {
                CopyBytes(inputFile, outputFile, token);
            }
            token.ThrowIfCancellationRequested();
            PublishUnixExclusive(to, temporaryName, copyName);
            published = true;
        }
        finally
        {
            if (!published)
            {
                UnlinkAt(to, temporaryName, 0);
            }
        }
    }

    private static void CopyBytes(Stream input, Stream output, CancellationToken token)
    {
        var buffer = new byte[64 * 1024];
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var count = input.Read(buffer);
            if (count == 0)
            {
                return;
            }
            output.Write(buffer, 0, count);
        }
    }

    private static void PublishUnixExclusive(SafeFileHandle parent, string from, string to) =>
        PublishUnixExclusive(parent, from, parent, to);

    private static void PublishUnixExclusive(SafeFileHandle fromParent, string from, SafeFileHandle toParent, string to)
    {
        const uint macExclusiveNoLinks = 0x00000004 | 0x00000010;
        const uint linuxNoReplace = 1;
        var result = OperatingSystem.IsMacOS()
            ? RenameAtMac(fromParent, from, toParent, to, macExclusiveNoLinks)
            : RenameAtLinux(fromParent, from, toParent, to, linuxNoReplace);
        if (result != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            throw CreateError(error == 17, error);
        }
    }

    private static bool IsComponent(string part) => !string.IsNullOrEmpty(part) && part is not ("." or "..") &&
        part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && (!OperatingSystem.IsWindows() || part[^1] is not (' ' or '.'));

    private static SafeFileHandle OpenUnixParent(string root, string[] segments, CancellationToken token)
    {
        var flags = GetUnixDirectoryFlags();
        return DescendUnixParent(new((IntPtr)Open(root, flags), ownsHandle: true), segments, flags, token);
    }

    private static int GetUnixDirectoryFlags()
    {
        var flags = OperatingSystem.IsMacOS() ? 0x00100000 | 0x100 | 0x01000000 :
            OperatingSystem.IsLinux() ? RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.Arm64 => 0x4000 | 0x8000 | 0x80000,
                Architecture.X64 => 0x10000 | 0x20000 | 0x80000,
                _ => 0
            } : 0;
        if (flags == 0)
        {
            throw new PlatformNotSupportedException("Exclusive workspace file operations are unavailable on this platform.");
        }
        return flags;
    }

    private static SafeFileHandle DescendUnixParent(SafeFileHandle parent, string[] segments, int flags, CancellationToken token)
    {
        // O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC. Each component is resolved from the retained parent.
        try
        {
            foreach (var part in segments)
            {
                token.ThrowIfCancellationRequested();
                if (parent.IsInvalid)
                {
                    throw new IOException(UnlinkedParent);
                }
                var child = new SafeFileHandle((IntPtr)OpenAt(parent, part, flags), ownsHandle: true);
                parent.Dispose();
                parent = child;
            }
            if (parent.IsInvalid)
            {
                throw new IOException(UnlinkedParent);
            }
            return parent;
        }
        catch
        {
            parent.Dispose();
            throw;
        }
    }

    private static void CreateOnWindows(string parent, string[] segments, string name, CancellationToken token)
    {
        parent = CheckWindowsParent(parent, segments, token);

        // CreateDirectoryW is exclusive at the leaf, not atomic with the checks of its parents.
        token.ThrowIfCancellationRequested();
        if (!CreateDirectory(Path.Combine(parent, name), IntPtr.Zero))
        {
            var error = Marshal.GetLastPInvokeError();
            throw CreateError(error is 80 or 183, error);
        }
    }

    private static string CheckWindowsParent(string parent, string[] segments, CancellationToken token)
    {
        RequireUnlinkedDirectory(parent);
        foreach (var part in segments)
        {
            token.ThrowIfCancellationRequested();
            parent = Path.Combine(parent, part);
            RequireUnlinkedDirectory(parent);
        }
        return parent;

        static void RequireUnlinkedDirectory(string path)
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            {
                throw new IOException(UnlinkedParent);
            }
        }
    }

    private static IOException CreateError(bool exists, int error)
    {
        var inner = new Win32Exception(error);
        return new IOException(exists ? "A file or folder with that name already exists." : inner.Message, inner);
    }

    [DllImport("libc", EntryPoint = "open")]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "openat")]
    private static extern int OpenAt(SafeFileHandle parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int flags);

    [DllImport("System.Native", EntryPoint = "SystemNative_OpenAt", SetLastError = true)]
    private static extern IntPtr CreateAt(SafeFileHandle parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int flags, int mode);

    [DllImport("libc", EntryPoint = "unlinkat")]
    private static extern int UnlinkAt(SafeFileHandle parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int flags);

    [DllImport("libc", EntryPoint = "mkdirat", SetLastError = true)]
    private static extern int MkdirAtMac(SafeFileHandle parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, ushort mode);

    [DllImport("libc", EntryPoint = "mkdirat", SetLastError = true)]
    private static extern int MkdirAtLinux(SafeFileHandle parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, uint mode);

    [DllImport("libc", EntryPoint = "renameatx_np", SetLastError = true)]
    private static extern int RenameAtMac(SafeFileHandle fromParent, [MarshalAs(UnmanagedType.LPUTF8Str)] string from,
        SafeFileHandle toParent, [MarshalAs(UnmanagedType.LPUTF8Str)] string to, uint flags);

    [DllImport("libc", EntryPoint = "renameat2", SetLastError = true)]
    private static extern int RenameAtLinux(SafeFileHandle fromParent, [MarshalAs(UnmanagedType.LPUTF8Str)] string from,
        SafeFileHandle toParent, [MarshalAs(UnmanagedType.LPUTF8Str)] string to, uint flags);

    [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileEx(string from, string to, uint flags);

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectory(string path, IntPtr securityAttributes);
}
