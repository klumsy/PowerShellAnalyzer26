using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

internal static partial class WorkspaceEntryMutation
{
    private const string UnlinkedCopyEntry = "Folder copy requires ordinary files and folders. Links and special entries are not copied.";
    private const int UnixDirectory = 0x4000;
    private const int UnixRegularFile = 0x8000;
    private const int UnixTypeMask = 0xf000;

    internal static bool IsTransferStagingName(string name) => name.Length == 46 &&
        name.StartsWith(".psa-copy-", StringComparison.Ordinal) && name.EndsWith(".tmp", StringComparison.Ordinal) &&
        Guid.TryParseExact(name.AsSpan(10, 32), "N", out _);

    internal static void CopyDirectory(string workspace, string[] sourceParent, string[] destinationParent,
        string sourceName, string copyName, CancellationToken token)
    {
        if (!WorkspaceEntryName.IsPortable(copyName)) throw new ArgumentException("Copy requires a single portable name.");
        CopyDirectoryFrom(workspace, sourceParent, sourceName, workspace, destinationParent, copyName, token);
    }

    private static void CopyDirectoryFrom(string sourceRoot, string[] sourceParent, string sourceName, string workspace,
        string[] destinationParent, string copyName, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(workspace) || !Path.IsPathFullyQualified(sourceRoot) ||
            !IsComponent(sourceName) || !IsComponent(copyName) ||
            sourceParent.Any(part => !IsComponent(part)) || destinationParent.Any(part => !IsComponent(part)))
            throw new ArgumentException("Copy requires an existing workspace folder and a single portable name.");

        string[] source = [.. sourceParent, sourceName];
        workspace = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspace));
        sourceRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceRoot));
        var sourcePath = NormalizeMacSystemPath(Path.Combine(sourceRoot, Path.Combine(source)));
        var destination = NormalizeMacSystemPath(Path.Combine(workspace, Path.Combine(destinationParent)));
        var relative = Path.GetRelativePath(sourcePath, destination);
        if (!Path.IsPathFullyQualified(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new IOException("A folder cannot be pasted into itself or one of its children.");

        var temporary = $".psa-copy-{Guid.NewGuid():N}.tmp";
        var budget = new FolderCopyBudget(token);
        if (OperatingSystem.IsWindows())
            CopyWindowsFolder(sourceRoot, source, workspace, destinationParent, temporary, copyName, budget);
        else
            CopyUnixFolder(sourceRoot, source, workspace, destinationParent, temporary, copyName, budget);
    }

    private static void CopyUnixFolder(string sourceRoot, string[] source, string workspace, string[] destination, string temporary,
        string name, FolderCopyBudget budget)
    {
        var token = budget.Token;
        var flags = GetUnixDirectoryFlags();
        using var root = OpenUnixParent(workspace, [], token);
        using var from = OpenSource(root);
        if (UnixWorkspaceSearchAnchor.GetStat(from) is not { } sourceStat) throw new IOException(UnlinkedCopyEntry);
        using var to = OpenDestination();
        var stage = CreateUnixFolder(to, temporary, flags);
        using var staging = stage.Handle;
        var journal = new List<UnixCopiedEntry>();
        var published = false;
        try
        {
            CopyTree(from, staging, journal, 0);
            token.ThrowIfCancellationRequested();
            VerifyWorkspaceLocations();
            using var current = OpenCopyAt(to, temporary, flags);
            if (UnixWorkspaceSearchAnchor.GetStat(current)?.Identity != stage.Identity) throw new IOException("The copy staging folder changed.");
            token.ThrowIfCancellationRequested();
            PublishUnixExclusive(to, temporary, name);
            published = true;
        }
        finally
        {
            if (!published) RemoveUnixCopy(to, new(temporary, stage.Identity, journal), flags);
        }

        void VerifyWorkspaceLocations()
        {
            using var currentRoot = OpenUnixParent(workspace, [], token);
            if (UnixWorkspaceSearchAnchor.GetStat(currentRoot)?.Identity != UnixWorkspaceSearchAnchor.GetStat(root)?.Identity)
                throw new IOException("The workspace moved while the folder was being copied.");
            using var currentSource = OpenSource(currentRoot);
            using var currentDestination = DescendUnixParent(OpenCopyAt(currentRoot, ".", flags), destination, flags, token);
            if (UnixWorkspaceSearchAnchor.GetStat(currentSource)?.Identity != sourceStat.Identity ||
                UnixWorkspaceSearchAnchor.GetStat(currentDestination)?.Identity != UnixWorkspaceSearchAnchor.GetStat(to)?.Identity)
                throw new IOException("The source or destination moved while the folder was being copied.");
        }

        SafeFileHandle OpenSource(SafeFileHandle workspaceAnchor) => sourceRoot == workspace
            ? DescendUnixParent(OpenCopyAt(workspaceAnchor, ".", flags), source, flags, token)
            : OpenUnixParent(sourceRoot, source, token);
        SafeFileHandle OpenDestination()
        {
            var parent = OpenCopyAt(root, ".", flags);
            try
            {
                RejectSourceDirectory(parent);
                foreach (var part in destination)
                {
                    token.ThrowIfCancellationRequested();
                    var child = OpenCopyAt(parent, part, flags);
                    parent.Dispose();
                    parent = child;
                    RejectSourceDirectory(parent);
                }
                return parent;
            }
            catch
            {
                parent.Dispose();
                throw;
            }
        }

        void RejectSourceDirectory(SafeFileHandle folder)
        {
            if (UnixWorkspaceSearchAnchor.GetStat(folder) is not { } stat) throw new IOException(UnlinkedParent);
            if (stat.Identity == sourceStat.Identity)
                throw new IOException("A folder cannot be pasted into itself or one of its children.");
        }

        void CopyTree(SafeFileHandle input, SafeFileHandle output, List<UnixCopiedEntry> created, int depth)
        {
            budget.CheckDepth(depth);
            using var enumeration = OpenCopyAt(input, ".", flags);
            foreach (var (child, hint) in UnixWorkspaceSearchAnchor.EnumerateOpenedDirectory(enumeration, token, strict: true))
            {
                budget.AddEntry();
                if (IsTransferStagingName(child)) throw new IOException("A copy is already staged inside the source folder.");
                var kind = hint;
                if (kind == 0 && OperatingSystem.IsLinux())
                {
                    const int pathOnly = 0x200000;
                    using var metadata = OpenCopyAt(input, child, pathOnly | GetUnixCopyReadFlags());
                    kind = (UnixWorkspaceSearchAnchor.GetStat(metadata)?.Mode & UnixTypeMask) switch
                    {
                        UnixDirectory => UnixWorkspaceSearchAnchor.DirectoryEntry,
                        UnixRegularFile => UnixWorkspaceSearchAnchor.RegularEntry,
                        _ => 0
                    };
                }
                if (kind == UnixWorkspaceSearchAnchor.DirectoryEntry)
                {
                    using var nestedInput = OpenCopyAt(input, child, flags);
                    if (nestedInput.IsInvalid) throw new IOException(UnlinkedCopyEntry);
                    var nested = CreateUnixFolder(output, child, flags);
                    using var nestedOutput = nested.Handle;
                    var nestedJournal = new List<UnixCopiedEntry>();
                    created.Add(new(child, nested.Identity, nestedJournal));
                    CopyTree(nestedInput, nestedOutput, nestedJournal, depth + 1);
                }
                else if (kind == UnixWorkspaceSearchAnchor.RegularEntry)
                {
                    using var sourceFile = OpenCopyAt(input, child, GetUnixCopyReadFlags());
                    if (UnixWorkspaceSearchAnchor.GetStat(sourceFile) is not { } stat || (stat.Mode & UnixTypeMask) != UnixRegularFile)
                        throw new IOException(UnlinkedCopyEntry);
                    const int writeExclusiveUnlinked = 0x0001 | 0x0010 | 0x0020 | 0x0040 | 0x0200;
                    const int ownerReadWrite = 0x180, executeBits = 0x49;
                    using var targetFile = new SafeFileHandle(CreateAt(output, child, writeExclusiveUnlinked,
                        ownerReadWrite | (stat.Mode & executeBits)), true);
                    if (UnixWorkspaceSearchAnchor.GetStat(targetFile) is not { } target)
                        throw CreateError(false, Marshal.GetLastPInvokeError());
                    created.Add(new(child, target.Identity, null));
                    using var read = new FileStream(sourceFile, FileAccess.Read);
                    using var write = new FileStream(targetFile, FileAccess.Write);
                    budget.Copy(read, write);
                }
                else throw new IOException(UnlinkedCopyEntry);
            }
        }
    }

    private static SafeFileHandle OpenCopyAt(SafeFileHandle parent, string name, int flags) =>
        new((IntPtr)OpenAt(parent, name, flags), ownsHandle: true);

    private static int GetUnixCopyReadFlags() => OperatingSystem.IsMacOS() ? 0x100 | 0x01000000 | 0x4 | 0x20000 :
        (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? 0x8000 : 0x20000) | 0x80000 | 0x800 | 0x100;

    private static (SafeFileHandle Handle, UnixWorkspaceSearchAnchor.FileId Identity) CreateUnixFolder(SafeFileHandle parent,
        string name, int flags)
    {
        const int ownerOnly = 0x1c0;
        var result = OperatingSystem.IsMacOS() ? MkdirAtMac(parent, name, ownerOnly) : MkdirAtLinux(parent, name, ownerOnly);
        if (result != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            throw CreateError(error == 17, error);
        }
        var folder = OpenCopyAt(parent, name, flags);
        if (UnixWorkspaceSearchAnchor.GetStat(folder) is { } stat && (stat.Mode & UnixTypeMask) == UnixDirectory)
            return (folder, stat.Identity);
        folder.Dispose();
        throw new IOException("Could not open the created staging folder.");
    }

    private static void RemoveUnixCopy(SafeFileHandle parent, UnixCopiedEntry entry, int directoryFlags)
    {
        using var current = OpenCopyAt(parent, entry.Name, entry.Children is null ? GetUnixCopyReadFlags() : directoryFlags);
        if (UnixWorkspaceSearchAnchor.GetStat(current)?.Identity != entry.Identity) return;
        if (entry.Children is { } children)
            foreach (var child in children) RemoveUnixCopy(current, child, directoryFlags);
        var removeDirectory = OperatingSystem.IsMacOS() ? 0x80 : 0x200;
        UnlinkAt(parent, entry.Name, entry.Children is null ? 0 : removeDirectory);
    }

    private sealed record UnixCopiedEntry(string Name, UnixWorkspaceSearchAnchor.FileId Identity, List<UnixCopiedEntry>? Children);

    private sealed class FolderCopyBudget(CancellationToken token)
    {
        private const int MaximumEntries = 50_000;
        private const int MaximumDepth = 64;
        private const long MaximumBytes = 8L * 1024 * 1024 * 1024;
        private readonly byte[] _buffer = new byte[64 * 1024];
        private int _entries;
        private long _bytes;

        internal CancellationToken Token { get; } = token;
        internal void CheckDepth(int depth)
        {
            Token.ThrowIfCancellationRequested();
            if (depth > MaximumDepth) throw new IOException("Folder copy is limited to 64 levels.");
        }
        internal void AddEntry()
        {
            Token.ThrowIfCancellationRequested();
            if (++_entries > MaximumEntries) throw new IOException("Folder copy is limited to 50,000 entries.");
        }
        internal void Copy(Stream input, Stream output)
        {
            while (true)
            {
                Token.ThrowIfCancellationRequested();
                var read = input.Read(_buffer);
                if (read == 0) return;
                if ((_bytes += read) > MaximumBytes) throw new IOException("Folder copy is limited to 8 GiB.");
                output.Write(_buffer.AsSpan(0, read));
            }
        }
    }
}
