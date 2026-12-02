using System.Text.Json;
using System.Text.Json.Serialization;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

public sealed class JsonUserSnippetStore : IUserSnippetStore
{
    private const int ByteLimit = 4 * 1024 * 1024;
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true, MaxDepth = 8, WriteIndented = true
    };

    public Task<UserSnippetSnapshot> ReadAsync(string profileRoot, CancellationToken cancellationToken = default) =>
        Task.Run(() => ReadCoreAsync(GetPath(profileRoot), cancellationToken), cancellationToken);

    public Task<UserSnippetSnapshot> WriteAsync(string profileRoot, Guid expectedRevision, IReadOnlyList<UserSnippet> entries,
        CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        Validate(entries);
        var path = GetPath(profileRoot);
        var directory = Path.GetDirectoryName(path)!;
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
        else Directory.CreateDirectory(directory, PrivateFile | UnixFileMode.UserExecute);

        // One writer per local profile. Recheck the revision while holding the lock.
        await using var writer = new FileStream(Path.Combine(directory, "user-snippets.lock"), CreateOptions(FileMode.OpenOrCreate));
        if ((await ReadCoreAsync(path, cancellationToken).ConfigureAwait(false)).Revision != expectedRevision)
            throw new InvalidOperationException("The snippet library changed in another window. Refresh it before editing again.");

        var next = new StoredSnippets(1, Guid.NewGuid(), entries.ToArray());
        var bytes = JsonSerializer.SerializeToUtf8Bytes(next, Options);
        if (bytes.Length > ByteLimit) throw new InvalidDataException("The snippet library is too large.");

        var temporary = Path.Combine(directory, $".snippets-{Guid.NewGuid():N}.tmp");
        var created = false;
        try
        {
            await using (var stream = new FileStream(temporary, CreateOptions(FileMode.CreateNew)))
            {
                created = true;
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
            created = false;
            return new UserSnippetSnapshot(next.Revision, next.Entries);
        }
        finally
        {
            if (created)
            {
                try { File.Delete(temporary); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }, cancellationToken);

    private static async Task<UserSnippetSnapshot> ReadCoreAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            await using var stream = OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()
                ? UnixWorkspaceRead.OpenOrdinaryDocument(path)
                : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var length = stream.Length;
            if (length is <= 0 or > ByteLimit) throw new InvalidDataException("Invalid snippet library size.");
            var bytes = new byte[(int)length + 1];
            var count = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, token).ConfigureAwait(false);
            if (count != length) throw new IOException("The snippet library changed while it was being read.");
            if (JsonSerializer.Deserialize<StoredSnippets>(bytes.AsSpan(0, count), Options) is not
                { Version: 1, Revision: var revision, Entries: { } entries } || revision == Guid.Empty)
                throw new InvalidDataException("Unknown snippet library format.");
            Validate(entries);
            return new(revision, entries);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return UserSnippetSnapshot.Empty;
        }
        catch (JsonException error) { throw new InvalidDataException("The personal snippet library is not valid JSON.", error); }
    }

    private static void Validate(IReadOnlyList<UserSnippet> entries)
    {
        if (entries.Count > UserSnippetSnapshot.MaximumEntries) throw new InvalidDataException("The snippet library is full.");
        var ids = new HashSet<Guid>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (entry is null || entry.Id == Guid.Empty || !ids.Add(entry.Id)) throw new InvalidDataException("Invalid snippet ID.");
            if (UserSnippetValidation.GetError(entry.Definition) is { } error) throw new InvalidDataException(error);
            if (!names.Add(entry.Definition.Name)) throw new InvalidDataException("Duplicate personal snippet name.");
        }
    }

    private static FileStreamOptions CreateOptions(FileMode mode)
    {
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.Asynchronous };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = PrivateFile;
        return options;
    }

    private static string GetPath(string profileRoot) => Path.Combine(Path.GetFullPath(profileRoot), "Editor", "user-snippets.json");
    private sealed record StoredSnippets(int Version, Guid Revision, UserSnippet[] Entries);
}
