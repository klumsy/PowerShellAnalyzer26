using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

internal sealed class WorkspaceGitService : IWorkspaceGitService
{
    private const int MaximumStatusBytes = 2 * 1024 * 1024;
    private const int MaximumBlobBytes = 512 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public async Task<WorkspaceGitStatus> ReadStatusAsync(string workspace, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            if (FindGit(workspace) is not { } git) return Error("Git is not available on PATH.");
            var prefixResult = await RunAsync(git, workspace, ["rev-parse", "--show-prefix"], 4096, deadline.Token).ConfigureAwait(false);
            if (prefixResult.Code != 0) return Error("Git could not open this workspace as a working tree.");
            var prefix = DecodeGitLine(prefixResult.Bytes);
            if (prefix.Length > 0 && (!prefix.EndsWith('/') || !IsRelativePath(prefix[..^1])))
                return Error("Git returned an unsupported workspace path.");

            var head = await ReadHeadAsync(git, workspace, deadline.Token).ConfigureAwait(false);
            if (head is not null && !IsObjectId(head)) return Error("Git returned an unsupported commit identity.");
            var result = await RunAsync(git, workspace,
                ["status", "--porcelain=v1", "-z", "--untracked-files=all", "--ignore-submodules=all", "--renames", "--", "."],
                MaximumStatusBytes, deadline.Token).ConfigureAwait(false);
            if (result.Code != 0) return Error("Git could not read the workspace status.");
            if (head != await ReadHeadAsync(git, workspace, deadline.Token).ConfigureAwait(false))
                return Error("Git HEAD changed during the read. Refresh Git again.");
            return ParsePorcelain(Utf8.GetString(result.Bytes), prefix) is { } entries
                ? new(workspace, prefix, head, entries) : Error("Git status is unsupported or exceeds the preview limit.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return Error("Git status timed out."); }
        catch (InvalidDataException error) { return Error(error.Message); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException)
        {
            return Error("Git status is unavailable for this workspace.");
        }

        WorkspaceGitStatus Error(string message) => new(workspace, "", null, [], message);
    }

    public async Task<WorkspaceDocumentText?> ReadBaselineAsync(WorkspaceGitStatus status, string relativePath, CancellationToken cancellationToken)
    {
        if (status is not { Error: null, Head: { } head } || !IsObjectId(head) || !IsRelativePath(relativePath)) return null;
        var entry = status.Entries.FirstOrDefault(candidate => candidate.Path == relativePath);
        var original = entry?.OriginalPath ?? relativePath;
        if (!IsRelativePath(original) || status.RepositoryPrefix.Length > 0 &&
            (!status.RepositoryPrefix.EndsWith('/') || !IsRelativePath(status.RepositoryPrefix[..^1]))) return null;
        var repositoryPath = status.RepositoryPrefix + original;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            if (FindGit(status.WorkspacePath) is not { } git) return null;
            var tree = await RunAsync(git, status.WorkspacePath, ["ls-tree", "-z", "--full-tree", head, "--", repositoryPath],
                8192, deadline.Token).ConfigureAwait(false);
            if (tree.Code != 0) return null;
            if (tree.Bytes.Length == 0 && entry is not null && (entry.IsUntracked || entry.IndexStatus == 'A'))
                return new(string.Empty, null);

            var lines = Utf8.GetString(tree.Bytes).Split('\0');
            if (lines is not [var record, ""] || record.IndexOf('\t') is not (>= 0 and var split) ||
                record[(split + 1)..] != repositoryPath || record[..split].Split(' ') is not ["100644" or "100755", "blob", var id] ||
                !IsObjectId(id)) return null;

            // Read the raw committed blob, not Git's configured filters or text conversions.
            var blob = await RunAsync(git, status.WorkspacePath, ["cat-file", "blob", id], MaximumBlobBytes, deadline.Token).ConfigureAwait(false);
            if (blob.Code != 0) return null;
            var text = WorkspaceDocumentCodec.Decode(blob.Bytes);
            return text.Text.Contains('\0') ? null : text;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return null; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception or ArgumentException)
        {
            return null;
        }
    }

    internal static IReadOnlyList<WorkspaceGitEntry>? ParsePorcelain(string text, string prefix)
    {
        if (text.Length == 0) return [];
        var fields = text.Split('\0');
        if (fields[^1] != "") return null;
        var entries = new List<WorkspaceGitEntry>();
        for (var i = 0; i < fields.Length - 1; i++)
        {
            var field = fields[i];
            if (field.Length < 4 || field[2] != ' ' || field.AsSpan(0, 2).IndexOfAnyExcept(" MADRCUT?") >= 0) return null;
            var path = ToWorkspacePath(field[3..], prefix);
            string? original = null;
            if (field[0] is 'R' or 'C' || field[1] is 'R' or 'C')
            {
                if (++i >= fields.Length - 1 || fields[i].Length == 0) return null;
                original = ToWorkspacePath(fields[i], prefix);
            }
            if (path is not null) entries.Add(new(path, field[0], field[1], original));
            if (entries.Count > 10_000) return null;
        }
        return entries.AsReadOnly();
    }

    private static string? ToWorkspacePath(string path, string prefix) => path.StartsWith(prefix, StringComparison.Ordinal) &&
        IsRelativePath(path[prefix.Length..]) ? path[prefix.Length..] : null;

    private static bool IsRelativePath(string path) => path.Length is > 0 and <= 4096 &&
        (!OperatingSystem.IsWindows() || !path.Contains('\\') && !path.Contains(':')) &&
        !path.Contains('\0') && path.Split('/').All(part => part is not ("" or "." or "..") &&
            !part.Equals(".git", StringComparison.OrdinalIgnoreCase));

    private static bool IsObjectId(string id) => id.Length is 40 or 64 && id.All(char.IsAsciiHexDigit);

    private static string DecodeGitLine(byte[] bytes) => Utf8.GetString(bytes).TrimEnd('\r', '\n');

    private static async Task<string?> ReadHeadAsync(string git, string workspace, CancellationToken token)
    {
        var head = await RunAsync(git, workspace, ["rev-parse", "--verify", "HEAD^{commit}"], 256, token).ConfigureAwait(false);
        return head.Code == 0 ? DecodeGitLine(head.Bytes) : null;
    }

    private static string? FindGit(string workspace)
    {
        if (!Path.IsPathFullyQualified(workspace)) return null;
        var prefix = Path.TrimEndingDirectorySeparator(workspace) + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var directory = entry.Trim('"');
            if (!Path.IsPathFullyQualified(directory)) continue;
            var candidate = Path.GetFullPath(Path.Combine(directory, OperatingSystem.IsWindows() ? "git.exe" : "git"));
            if (!candidate.StartsWith(prefix, comparison) && File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static async Task<(int Code, byte[] Bytes)> RunAsync(string git, string workspace, string[] arguments,
        int limit, CancellationToken token)
    {
        var start = new ProcessStartInfo(git)
        {
            WorkingDirectory = workspace, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_ALLOW_PROTOCOL"] = "";
        start.Environment["GIT_NO_LAZY_FETCH"] = "1";
        foreach (var argument in new[] { "--no-optional-locks", "--no-pager", "--literal-pathspecs", "-c", "core.fsmonitor=false" }.Concat(arguments))
            start.ArgumentList.Add(argument);

        token.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new IOException("Could not start Git.");
        var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
        try
        {
            var stream = process.StandardOutput.BaseStream;
            using var output = new MemoryStream();
            var buffer = new byte[8192];
            while (await stream.ReadAsync(buffer, token).ConfigureAwait(false) is > 0 and var count)
            {
                if (count > limit - output.Length) throw new InvalidDataException("Git output exceeds the workspace preview limit.");
                output.Write(buffer, 0, count);
            }
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            await errors.ConfigureAwait(false);
            return (process.ExitCode, output.ToArray());
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { }
            }
            try { await errors.ConfigureAwait(false); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (IOException) { }
        }
    }
}
