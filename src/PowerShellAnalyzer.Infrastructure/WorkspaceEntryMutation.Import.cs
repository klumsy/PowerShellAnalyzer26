using Microsoft.Win32.SafeHandles;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

internal static partial class WorkspaceEntryMutation
{
    internal static void Import(string sourcePath, bool isDirectory, string workspace, string[] destination,
        string name, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(sourcePath) || !Path.IsPathFullyQualified(workspace) ||
            !WorkspaceEntryName.CanImport(name) || IsTransferStagingName(name) || destination.Any(part => !IsComponent(part)))
            throw new ArgumentException("Import requires a local item and a portable name in the workspace.");

        sourcePath = NormalizeMacSystemPath(Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourcePath)));
        var sourceRoot = Path.GetPathRoot(sourcePath)!;
        var source = Path.GetRelativePath(sourceRoot, sourcePath).Split(Path.DirectorySeparatorChar);
        if (source.Any(part => !IsComponent(part) || IsTransferStagingName(part)))
            throw new IOException("The clipboard must identify an ordinary file or folder, not a volume root or staging item.");

        if (isDirectory)
        {
            CopyDirectoryFrom(sourceRoot, source[..^1], source[^1], workspace, destination, name, token);
            return;
        }

        workspace = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspace));
        var temporary = $".psa-copy-{Guid.NewGuid():N}.tmp";
        var budget = new FolderCopyBudget(token);
        if (OperatingSystem.IsWindows())
            ImportWindowsFile(sourceRoot, source, workspace, destination, name, temporary, budget);
        else
            ImportUnixFile(sourceRoot, source, workspace, destination, name, temporary, budget);
    }

    private static string NormalizeMacSystemPath(string path)
    {
        if (!OperatingSystem.IsMacOS()) return path;
        var first = path.IndexOf('/', 1);
        var prefix = first < 0 ? path : path[..first];
        // Darwin's standard /tmp and /var aliases may be returned by the file clipboard.
        // Accept only the built-in aliases, then traverse the physical path without following links.
        return prefix is "/tmp" or "/var" && Directory.ResolveLinkTarget(prefix, false)?.FullName == "/private" + prefix
            ? "/private" + path : path;
    }

    private static void ImportUnixFile(string sourceRoot, string[] source, string workspace, string[] destination,
        string name, string temporary, FolderCopyBudget budget)
    {
        var token = budget.Token;
        var flags = GetUnixDirectoryFlags();
        var readFlags = GetUnixCopyReadFlags();
        using var from = OpenUnixParent(sourceRoot, source[..^1], token);
        using var input = OpenCopyAt(from, source[^1], readFlags);
        if (UnixWorkspaceSearchAnchor.GetStat(input) is not { } sourceStat || (sourceStat.Mode & UnixTypeMask) != UnixRegularFile)
            throw new IOException(UnlinkedCopyEntry);

        using var workspaceAnchor = OpenUnixParent(workspace, [], token);
        using var to = DescendUnixParent(OpenCopyAt(workspaceAnchor, ".", flags), destination, flags, token);
        const int writeExclusiveUnlinked = 0x0001 | 0x0010 | 0x0020 | 0x0040 | 0x0200;
        const int ownerReadWrite = 0x180, executeBits = 0x49;
        using var stage = new SafeFileHandle(CreateAt(to, temporary, writeExclusiveUnlinked,
            ownerReadWrite | (sourceStat.Mode & executeBits)), true);
        if (UnixWorkspaceSearchAnchor.GetStat(stage) is not { } staged)
            throw new IOException("Could not create the import staging file.");
        var published = false;
        try
        {
            using (var reader = new FileStream(input, FileAccess.Read))
            using (var writer = new FileStream(stage, FileAccess.Write))
                budget.Copy(reader, writer);

            using var checkFrom = OpenUnixParent(sourceRoot, source[..^1], token);
            using var checkInput = OpenCopyAt(checkFrom, source[^1], readFlags);
            using var checkRoot = OpenUnixParent(workspace, [], token);
            using var checkTo = DescendUnixParent(OpenCopyAt(checkRoot, ".", flags), destination, flags, token);
            using var checkStage = OpenCopyAt(to, temporary, readFlags);
            if (UnixWorkspaceSearchAnchor.GetStat(checkInput)?.Identity != sourceStat.Identity ||
                UnixWorkspaceSearchAnchor.GetStat(checkRoot)?.Identity != UnixWorkspaceSearchAnchor.GetStat(workspaceAnchor)?.Identity ||
                UnixWorkspaceSearchAnchor.GetStat(checkTo)?.Identity != UnixWorkspaceSearchAnchor.GetStat(to)?.Identity ||
                UnixWorkspaceSearchAnchor.GetStat(checkStage)?.Identity != staged.Identity)
                throw new IOException("The source, destination, or staging file changed during import.");

            token.ThrowIfCancellationRequested();
            PublishUnixExclusive(to, temporary, name);
            published = true;
        }
        finally
        {
            if (!published) RemoveUnixCopy(to, new(temporary, staged.Identity, null), flags);
        }
    }

    private static void ImportWindowsFile(string sourceRoot, string[] source, string workspace, string[] destination,
        string name, string temporary, FolderCopyBudget budget)
    {
        var pins = new List<SafeFileHandle>();
        try
        {
            var from = PinWindowsCopyPath(sourceRoot, source[..^1], pins, budget.Token);
            var to = PinWindowsCopyPath(workspace, destination, pins, budget.Token);
            using var input = OpenWindowsCopy(Path.Combine(from, source[^1]), directory: false, WindowsCopyRead);
            using var stage = OpenWindowsCopy(Path.Combine(to, temporary), directory: false, WindowsCopyWrite | WindowsCopyDelete, create: true);
            using var reader = new FileStream(input, FileAccess.Read);
            using var writer = new FileStream(stage, FileAccess.Write);
            var published = false;
            try
            {
                budget.Copy(reader, writer);
                writer.Flush();
                budget.Token.ThrowIfCancellationRequested();
                PublishWindowsFolder(stage, Path.Combine(to, name));
                published = true;
            }
            finally
            {
                if (!published) MarkWindowsCopyForDeletion(stage);
            }
        }
        finally
        {
            foreach (var pin in pins) pin.Dispose();
        }
    }
}
