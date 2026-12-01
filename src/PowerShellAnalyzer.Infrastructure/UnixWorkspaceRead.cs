using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PowerShellAnalyzer.Infrastructure;

internal static class UnixWorkspaceRead
{
    internal static FileStream OpenOrdinaryDocument(string path)
    {
        // The saved document may legitimately be a link, but the opened target must not be a FIFO or device.
        var flags = OperatingSystem.IsMacOS() ? 0x4 | 0x20000 | 0x1000000 : 0x800 | 0x100 | 0x80000;
        SafeFileHandle? handle = new((IntPtr)OpenNative(path, flags), ownsHandle: true);
        try
        {
            if (handle.IsInvalid)
            {
                var error = Marshal.GetLastPInvokeError();
                throw error switch
                {
                    2 or 20 => new FileNotFoundException("The file is missing.", path), // ENOENT, ENOTDIR
                    _ => new IOException(new Win32Exception(error).Message)
                };
            }
            if (!UnixWorkspaceSearchAnchor.IsRegularFile(handle))
            {
                throw new IOException("Only ordinary files can be compared.");
            }
            var stream = new FileStream(handle, FileAccess.Read);
            handle = null;
            return stream;
        }
        finally
        {
            handle?.Dispose();
        }
    }

    internal static FileStream? Open(string root, string path, CancellationToken cancellationToken)
    {
        var relative = Path.GetRelativePath(root, path);
        var segments = relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (Path.IsPathRooted(relative) || segments.Length == 0 || segments.Any(segment => segment is "." or ".."))
        {
            return null;
        }

        var (flags, directory) = OperatingSystem.IsMacOS()
            ? (0x4 | 0x100 | 0x20000 | 0x1000000, 0x100000)
            : RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                ? (0x800 | 0x8000 | 0x100 | 0x80000, 0x4000)
                : (0x800 | 0x20000 | 0x100 | 0x80000, 0x10000);

        // Nonblocking opens let us reject a replaced FIFO before reading. Separate directory descriptors
        // keep a concurrent symlink swap anywhere beneath the selected root from redirecting the read.
        cancellationToken.ThrowIfCancellationRequested();
        var parent = new SafeFileHandle((IntPtr)OpenNative(Path.TrimEndingDirectorySeparator(root), flags | directory), ownsHandle: true);
        try
        {
            for (var index = 0; index < segments.Length - 1; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (parent.IsInvalid) return null;
                var child = new SafeFileHandle((IntPtr)OpenRelative(parent, segments[index], flags | directory), ownsHandle: true);
                parent.Dispose();
                parent = child;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (parent.IsInvalid) return null;
            SafeFileHandle? handle = new((IntPtr)OpenRelative(parent, segments[^1], flags), ownsHandle: true);
            try
            {
                if (!handle.IsInvalid && Seek(handle, 0, SeekOrigin.Current) >= 0)
                {
                    var stream = new FileStream(handle, FileAccess.Read);
                    handle = null; // FileStream now owns the descriptor.
                    return stream;
                }
                return null;
            }
            finally
            {
                handle?.Dispose();
            }
        }
        finally
        {
            parent.Dispose();
        }
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int OpenNative([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "openat")]
    private static extern int OpenRelative(SafeFileHandle parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "lseek")]
    private static extern long Seek(SafeFileHandle file, long offset, SeekOrigin origin);
}
