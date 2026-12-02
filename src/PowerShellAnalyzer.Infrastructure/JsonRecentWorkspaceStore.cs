using System.Text.Json;
using System.Text.Json.Serialization;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

public sealed class JsonRecentWorkspaceStore : IRecentWorkspaceStore
{
    private const int ByteLimit = 1024 * 1024;
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 4
    };

    public async Task<IReadOnlyList<RecentWorkspacePath>> LoadAsync(string profileRoot, CancellationToken token = default)
    {
        try
        {
            await using var stream = new FileStream(FilePath(profileRoot), FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 4096, useAsync: true);
            if (stream.Length is <= 0 or > ByteLimit) throw new InvalidDataException("Invalid recent workspace history size.");
            var buffer = new byte[(int)stream.Length + 1];
            var count = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, token).ConfigureAwait(false);
            if (count != buffer.Length - 1) throw new IOException("Recent workspace history changed while being read.");
            return JsonSerializer.Deserialize<Envelope>(buffer.AsSpan(0, count), Options) is { Version: 1, Rows: { } rows }
                ? Validate(rows) : throw new InvalidDataException("Unsupported recent workspace history format.");
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return [];
        }
    }

    public async Task SaveAsync(string profileRoot, IReadOnlyList<RecentWorkspacePath> rows, CancellationToken token = default)
    {
        var path = FilePath(profileRoot);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Envelope(1, Validate(rows)), Options);
        if (bytes.Length > ByteLimit) throw new InvalidDataException("Recent workspace history is too large.");
        var root = Path.GetDirectoryName(path)!;
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(root);
        else Directory.CreateDirectory(root, PrivateFile | UnixFileMode.UserExecute);
        var temporary = path + $".{Guid.NewGuid():N}.tmp";
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.Asynchronous };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = PrivateFile;
        var ownsTemporary = false;
        try
        {
            await using (var stream = new FileStream(temporary, options))
            {
                ownsTemporary = true;
                await stream.WriteAsync(bytes, token).ConfigureAwait(false);
                await stream.FlushAsync(token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
            ownsTemporary = false;
        }
        finally
        {
            if (ownsTemporary)
            {
                try { File.Delete(temporary); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static RecentWorkspacePath[] Validate(IReadOnlyList<RecentWorkspacePath> rows)
    {
        if (rows.Count > RecentWorkspacePath.FileLimit + RecentWorkspacePath.FolderLimit)
            throw new InvalidDataException("Too many recent workspace paths.");
        var files = new HashSet<string>(RecentWorkspacePath.PathComparer);
        var folders = new HashSet<string>(RecentWorkspacePath.PathComparer);
        var result = new RecentWorkspacePath[rows.Count];
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row is null || RecentWorkspacePath.Normalize(row.Path) is not { } path ||
                !(row.IsFolder ? folders : files).Add(path)) throw new InvalidDataException("Invalid or duplicate recent workspace path.");
            result[i] = new(path, row.IsFolder);
        }
        if (files.Count > RecentWorkspacePath.FileLimit || folders.Count > RecentWorkspacePath.FolderLimit)
            throw new InvalidDataException("Too many paths in a recent workspace category.");
        return result;
    }

    private static string FilePath(string profileRoot) => Path.Combine(Path.GetFullPath(profileRoot), "recent-workspace.json");

    private sealed record Envelope(int Version, RecentWorkspacePath[] Rows);
}
