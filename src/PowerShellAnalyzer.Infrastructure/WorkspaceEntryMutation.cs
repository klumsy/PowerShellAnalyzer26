using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

internal static class WorkspaceEntryMutation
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
        const uint macExclusiveNoLinks = 0x00000004 | 0x00000010;
        const uint linuxNoReplace = 1;
        var result = OperatingSystem.IsMacOS()
            ? RenameAtMac(parent, oldName, parent, newName, macExclusiveNoLinks)
            : RenameAtLinux(parent, oldName, parent, newName, linuxNoReplace);
        if (result != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            throw CreateError(error == 17, error);
        }

        void RequireSource()
        {
            var attributes = File.GetAttributes(from) & (FileAttributes.Directory | FileAttributes.ReparsePoint);
            if (attributes != (isDirectory ? FileAttributes.Directory : 0))
            {
                throw new IOException("The item changed type, or is a link. Refresh Explorer and try again.");
            }
        }
    }

    private static bool IsComponent(string part) => !string.IsNullOrEmpty(part) && part is not ("." or "..") &&
        part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && (!OperatingSystem.IsWindows() || part[^1] is not (' ' or '.'));

    private static SafeFileHandle OpenUnixParent(string root, string[] segments, CancellationToken token)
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

        // O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC. Each component is resolved from the retained parent.
        var parent = new SafeFileHandle((IntPtr)Open(root, flags), ownsHandle: true);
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
