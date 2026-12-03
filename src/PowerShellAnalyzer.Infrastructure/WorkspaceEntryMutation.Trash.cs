using Microsoft.Win32.SafeHandles;
using PowerShellAnalyzer.Application.Abstractions;

namespace PowerShellAnalyzer.Infrastructure;

internal static partial class WorkspaceEntryMutation
{
    internal static WorkspaceTrashTicket InspectTrashEntry(string workspace, string[] segments, bool directory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(workspace) || segments.Length == 0 || segments.Any(part => !IsComponent(part)))
            throw new ArgumentException("Choose a file or folder inside the workspace, not the workspace root.");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspace));
        return WithTrashIdentity(root, segments, directory, token, (_, stamp) => new TrashTicket(root, segments, directory, stamp));
    }

    internal static void ValidateTrashEntry(WorkspaceTrashTicket ticket, CancellationToken token) =>
        WithValidatedTrashTicket(ticket, token, static _ => { });

    internal static void RecycleTrashEntry(WorkspaceTrashTicket ticket, CancellationToken token, Action<string> recycle) =>
        WithValidatedTrashTicket(ticket, token, recycle);

    private static void WithValidatedTrashTicket(WorkspaceTrashTicket ticket, CancellationToken token, Action<string> action)
    {
        if (ticket is not TrashTicket item) throw new ArgumentException("This item was not reviewed for Trash.");
        WithTrashIdentity(item.Root, item.Segments, item.IsDirectory, token, (path, current) =>
        {
            if (!Equals(current, item.Stamp)) throw new IOException("The item or its folder changed. Reopen the Trash review.");
            token.ThrowIfCancellationRequested();
            // A system recycle API must receive the original path so the OS can restore it there.
            action(path);
            return true;
        });
    }

    private static T WithTrashIdentity<T>(string root, string[] segments, bool directory, CancellationToken token,
        Func<string, TrashStamp, T> action)
    {
        const string invalid = "Only ordinary files and folders within the workspace can be recycled. Links and mount points are not supported.";
        var parents = segments[..^1];
        var name = segments[^1];
        var absolute = Path.Combine(root, Path.Combine(segments));
        token.ThrowIfCancellationRequested();

        if (OperatingSystem.IsWindows())
        {
            var drive = Path.GetPathRoot(root)!;
            if (drive.Length != 3 || drive[1] != ':') throw new IOException("Use a local drive with a Recycle Bin.");
            var pins = new List<SafeFileHandle>();
            try
            {
                var current = drive;
                pins.Add(OpenWindowsCopy(current, directory: true));
                foreach (var part in Path.GetRelativePath(drive, root).Split(Path.DirectorySeparatorChar).Where(part => part != ".")
                    .Concat(parents))
                {
                    token.ThrowIfCancellationRequested();
                    current = Path.Combine(current, part);
                    pins.Add(OpenWindowsCopy(current, directory: true));
                }
                var parent = GetWindowsCopyIdentity(pins[^1], directory: true);
                var stamp = ReadWindowsStamp(absolute, directory, parent);
                return action(absolute, stamp);
            }
            finally
            {
                foreach (var pin in pins) pin.Dispose();
            }
        }

        var flags = GetUnixDirectoryFlags();
        using var anchor = OpenUnixParent(root, [], token);
        using var parentDirectory = DescendUnixParent(OpenCopyAt(anchor, ".", flags), parents, flags, token);
        using var entry = OpenCopyAt(parentDirectory, name, directory ? flags : GetUnixCopyReadFlags());
        if (UnixWorkspaceSearchAnchor.GetStat(anchor) is not { } rootStat ||
            UnixWorkspaceSearchAnchor.GetStat(parentDirectory) is not { } parentStat ||
            UnixWorkspaceSearchAnchor.GetStat(entry) is not { } entryStat ||
            (entryStat.Mode & UnixTypeMask) != (directory ? UnixDirectory : UnixRegularFile) ||
            parentStat.Identity.Device != entryStat.Identity.Device)
            throw new IOException(invalid);

        // Verify the logical path still reaches this parent before handing it to the desktop trash API.
        using var currentRoot = OpenUnixParent(root, [], token);
        using var currentParent = DescendUnixParent(OpenCopyAt(currentRoot, ".", flags), parents, flags, token);
        using var currentEntry = OpenCopyAt(currentParent, name, directory ? flags : GetUnixCopyReadFlags());
        if (UnixWorkspaceSearchAnchor.GetStat(currentRoot)?.Identity != rootStat.Identity ||
            UnixWorkspaceSearchAnchor.GetStat(currentParent)?.Identity != parentStat.Identity ||
            UnixWorkspaceSearchAnchor.GetStat(currentEntry)?.Identity != entryStat.Identity)
            throw new IOException("The source path changed. Reopen the Trash review.");
        var unixStamp = new TrashStamp(parentStat.Identity, entryStat.Identity,
            File.GetCreationTimeUtc(entry), File.GetLastWriteTimeUtc(entry), directory ? 0 : RandomAccess.GetLength(entry));
        return action(absolute, unixStamp);
    }

    private static TrashStamp ReadWindowsStamp(string path, bool directory, WindowsCopyIdentity parent)
    {
        // Release this leaf handle before handing the original path to the Shell; retain all parent pins.
        using var opened = OpenWindowsCopy(path, directory);
        var identity = GetWindowsCopyIdentity(opened, directory);
        if (parent.Volume != identity.Volume) throw new IOException("A mount point cannot be sent to the Recycle Bin.");
        if (!ReadWindowsCopyInfo(opened, out var info)) throw new IOException("Could not read the item before recycling it.");
        return new(parent, identity, File.GetCreationTimeUtc(opened), File.GetLastWriteTimeUtc(opened),
            directory ? 0 : ((long)info.SizeHigh << 32) | info.SizeLow);
    }

    private sealed record TrashTicket(string Root, string[] Segments, bool IsDirectory, TrashStamp Stamp) : WorkspaceTrashTicket;
    private sealed record TrashStamp(object Parent, object Entry, DateTime Created, DateTime Modified, long Length);
}
