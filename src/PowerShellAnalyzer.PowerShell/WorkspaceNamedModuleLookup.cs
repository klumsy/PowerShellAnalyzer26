using System.Text.RegularExpressions;

namespace PowerShellAnalyzer.PowerShell;

internal static class WorkspaceNamedModuleLookup
{
    private const int MaximumRoots = 32;
    private const int MaximumRootEntries = 4096;
    private const int MaximumModuleEntries = 256;
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? Names : StringComparer.Ordinal;
    private static readonly Regex NamePattern = new(@"\A[A-Za-z0-9_][A-Za-z0-9_.-]{0,127}\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly string[] ModuleExtensions = [".psd1", ".psm1", ".dll", ".exe", ".cdxml", ".xaml"];

    internal static bool IsName(string value) => NamePattern.IsMatch(value) && !value.Contains("..", StringComparison.Ordinal) &&
        !value.EndsWith('.') && !ModuleExtensions.Contains(Path.GetExtension(value), Names) &&
        !value.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase);

    internal static string? ReadModulePath() => Environment.GetEnvironmentVariable("PSModulePath");

    internal sealed record Candidate(string Path, Version? DirectoryVersion);
    internal sealed record Selection(string Workspace, WorkspaceModuleExports.Requirement Requirement, Candidate Candidate)
    {
        internal bool IsCurrent(string paths, CancellationToken token) => Find(Workspace, paths, Requirement, token) == Candidate;
    }

    internal static Candidate? Find(string workspace, string paths, WorkspaceModuleExports.Requirement requirement,
        CancellationToken token)
    {
        if (paths.Length > 32768 || !IsName(requirement.Path)) return null;
        var split = paths.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (split.Length > MaximumRoots) return null;
        string? folder = null;
        try
        {
            foreach (var entry in split.Distinct(Paths))
            {
                token.ThrowIfCancellationRequested();
                if (DiskSiblingSource.NormalizeLocalPath(entry) is not { } root || entry.AsSpan().IndexOfAny('?', '*', '[') >= 0)
                    return null;
                if (DiskSiblingSource.ReadDirectoryStamp(root, token) is null)
                {
                    if (IsMissing(root)) continue;
                    return null;
                }

                foreach (var candidate in Enumerate(root, MaximumRootEntries, token))
                {
                    if (!Names.Equals(Path.GetFileName(candidate), requirement.Path)) continue;
                    if (folder is not null || !WorkspaceModuleExports.IsInside(workspace, candidate) ||
                        DiskSiblingSource.ReadDirectoryStamp(candidate, token) is null) return null;
                    folder = candidate;
                }
            }
            if (folder is null) return null;
            var name = Path.GetFileName(folder);
            var entries = Enumerate(folder, MaximumModuleEntries, token);
            var folders = new Dictionary<Version, string>();
            foreach (var path in entries)
            {
                var leaf = Path.GetFileName(path);
                if (!Version.TryParse(leaf, out var version) || !requirement.MatchesVersion(version)) continue;
                if (leaf != version.ToString() || !folders.TryAdd(version, path)) return null;
            }
            if (folders.Count > 0)
            {
                // A version directory is authoritative only if the re-read manifest declares its same version.
                var version = folders.Keys.Max()!;
                return FindFile(Enumerate(folders[version], MaximumModuleEntries, token), name, ".psd1", token) is { } manifest
                    ? new(manifest, version) : null;
            }

            var data = FindFile(entries, name, ".psd1", token);
            if (data is not null) return new(data, null);
            if (ModuleExtensions.Skip(2).Any(extension => entries.Any(path => Names.Equals(Path.GetFileName(path), name + extension))))
                return null;
            return FindFile(entries, name, ".psm1", token) is { } script ? new(script, null) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static bool IsMissing(string path)
    {
        try { _ = File.GetAttributes(path); return false; }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return true; }
    }

    private static string[] Enumerate(string path, int limit, CancellationToken token)
    {
        var before = DiskSiblingSource.ReadDirectoryStamp(path, token) ?? throw new IOException();
        var entries = new List<string>();
        foreach (var item in Directory.EnumerateFileSystemEntries(path))
        {
            token.ThrowIfCancellationRequested();
            if (entries.Count == limit) throw new IOException();
            entries.Add(item);
        }
        if (DiskSiblingSource.ReadDirectoryStamp(path, token) != before) throw new IOException();
        return entries.ToArray();
    }

    private static string? FindFile(string[] entries, string name, string extension, CancellationToken token)
    {
        var expected = name + extension;
        var matches = entries.Where(path => Names.Equals(Path.GetFileName(path), expected)).Take(2).ToArray();
        if (matches.Length == 0) return null;
        if (matches is not [var path] || !Paths.Equals(Path.GetFileName(path), expected) ||
            !DiskSiblingSource.IsOrdinaryFile(path, token)) throw new IOException();
        return path;
    }
}
