using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

internal static class WorkspaceDirectoryCreation
{
    private const string UnlinkedParent = "New Folder requires an existing, unlinked workspace folder.";

    internal static void Create(string root, string[] segments, string name, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(root) || !WorkspaceEntryName.IsPortable(name) ||
            segments.Any(part => string.IsNullOrEmpty(part) || part is "." or ".." ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || (OperatingSystem.IsWindows() && part[^1] is ' ' or '.')))
        {
            throw new ArgumentException("New Folder needs a workspace path and a single portable folder name.");
        }

        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (OperatingSystem.IsWindows())
        {
            CreateOnWindows(root, segments, name, token);
            return;
        }

        var flags = OperatingSystem.IsMacOS() ? 0x00100000 | 0x100 | 0x01000000 :
            OperatingSystem.IsLinux() ? RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.Arm64 => 0x4000 | 0x8000 | 0x80000,
                Architecture.X64 => 0x10000 | 0x20000 | 0x80000,
                _ => 0
            } : 0;
        if (flags == 0)
        {
            throw new PlatformNotSupportedException("Exclusive folder creation is unavailable on this platform.");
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

            token.ThrowIfCancellationRequested();
            // Let the operating system apply the umask.
            var result = OperatingSystem.IsMacOS() ? MkdirAtMac(parent, name, 511) : MkdirAtLinux(parent, name, 511);
            if (result != 0)
            {
                var error = Marshal.GetLastPInvokeError();
                throw CreateError(error == 17, error);
            }
        }
        finally
        {
            parent.Dispose();
        }
    }

    private static void CreateOnWindows(string parent, string[] segments, string name, CancellationToken token)
    {
        RequireUnlinkedDirectory(parent);
        foreach (var part in segments)
        {
            token.ThrowIfCancellationRequested();
            parent = Path.Combine(parent, part);
            RequireUnlinkedDirectory(parent);
        }

        // CreateDirectoryW is exclusive at the leaf, not atomic with the checks of its parents.
        token.ThrowIfCancellationRequested();
        if (!CreateDirectory(Path.Combine(parent, name), IntPtr.Zero))
        {
            var error = Marshal.GetLastPInvokeError();
            throw CreateError(error is 80 or 183, error);
        }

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

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectory(string path, IntPtr securityAttributes);
}
