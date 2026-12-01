using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

public sealed class JsonWorkspaceSessionStore : IWorkspaceSessionStore
{
    private const int Version = 1;
    private const int MaxProfileBytes = 4 * 1024 * 1024;
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private static readonly UnicodeEncoding StrictUtf16 = new(false, false, true);
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 8
    };

    public Task<WorkspaceSession?> LoadAsync(string profileRoot, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = GetPath(profileRoot);
        FileStream stream;
        try
        {
            stream = OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()
                ? UnixWorkspaceRead.OpenOrdinaryDocument(path)
                : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        await using (stream.ConfigureAwait(false))
        {
            var length = stream.Length;
            if (length > MaxProfileBytes) throw TooLarge();
            var bytes = new byte[(int)length + 1];
            var count = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, cancellationToken).ConfigureAwait(false);
            if (count != length) throw new IOException("The workspace session changed while being read.");
            if (JsonSerializer.Deserialize<Envelope>(bytes.AsSpan(0, count), Options) is not { Version: Version, Session: { } session })
                throw new InvalidDataException("Unknown workspace session format.");
            Validate(session);
            return session;
        }
    }, cancellationToken);

    public Task<IWorkspaceSessionCheckpoint> PrepareAsync(string profileRoot, WorkspaceSession session,
        CancellationToken cancellationToken) => Task.Run<IWorkspaceSessionCheckpoint>(async () =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        Validate(session);
        var path = GetPath(profileRoot);
        var directory = Path.GetDirectoryName(path)!;
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
        else Directory.CreateDirectory(directory, PrivateFile | UnixFileMode.UserExecute);
        var prepared = new Checkpoint(Path.Combine(directory, $".session-{Guid.NewGuid():N}.tmp"), path);
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.Asynchronous
            };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = PrivateFile;
            await using (var stream = new FileStream(prepared.TempPath, options))
            {
                prepared.OwnsTemp = true;
                using var writer = new Utf8JsonWriter(stream);
                JsonSerializer.Serialize(writer, new Envelope(Version, session), Options);
                // BytesCommitted includes written buffers; BytesPending is the unwritten tail.
                if (writer.BytesCommitted + writer.BytesPending > MaxProfileBytes) throw TooLarge();
                await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return prepared;
        }
        catch
        {
            prepared.Dispose();
            throw;
        }
    }, cancellationToken);

    private static string GetPath(string root) => Path.Combine(Path.GetFullPath(root), "Workspace", "session.json");
    private static InvalidDataException TooLarge() => new("The workspace session is too large. Save some drafts as files before quitting.");

    private static void Validate(WorkspaceSession session)
    {
        if (session.Tabs is null || session.Tabs.Count > WorkspaceSession.MaxTabs ||
            session.ActiveTab < -1 || session.ActiveTab >= session.Tabs.Count ||
            session.Folder is not null && !IsPath(session.Folder))
            throw new InvalidDataException("Invalid workspace session.");

        var paths = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var draftCharacters = 0L;
        foreach (var tab in session.Tabs)
        {
            if (tab is null || string.IsNullOrWhiteSpace(tab.Title) || tab.Title.Length > 512 ||
                tab.Title.Any(char.IsControl) || tab.Caret < 0 ||
                (tab.Path is { } path && (!IsPath(path) || !paths.Add(Path.GetFullPath(path)))) ||
                (tab.Path is null && tab.Draft is null) ||
                (tab.RecoveredFromPath is { } recovered && (tab.Path is not null || !IsPath(recovered))) ||
                ((tab.Draft is not null && tab.Path is not null) != (tab.SavedTextHash is { Length: 64 })) ||
                (tab.SavedTextHash is { } hash && (hash.Length != 64 || !hash.All(Uri.IsHexDigit))))
                throw new InvalidDataException("Invalid workspace session tab.");
            if (tab.SavedTextHash is not null && (tab.Draft is null || tab.Path is null))
                throw new InvalidDataException("Invalid draft baseline.");
            if (tab.Draft is not { } draft) continue;
            draftCharacters += draft.Length;
            if (draft.Length > WorkspaceSession.MaxDocumentCharacters || draftCharacters > MaxProfileBytes / 6)
                throw TooLarge();
            StrictUtf16.GetByteCount(draft);
        }
    }

    private static bool IsPath(string path) => path.Length <= 4_096 && Path.IsPathFullyQualified(path) && !path.Contains('\0');
    private sealed record Envelope(int Version, WorkspaceSession Session);

    private sealed class Checkpoint(string tempPath, string targetPath) : IWorkspaceSessionCheckpoint
    {
        internal string TempPath { get; } = tempPath;
        internal bool OwnsTemp { private get; set; }

        public void Commit()
        {
            if (!OwnsTemp) return;
            File.Move(TempPath, targetPath, overwrite: true);
            OwnsTemp = false;
        }

        public void Dispose()
        {
            if (!OwnsTemp) return;
            try { File.Delete(TempPath); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            OwnsTemp = false;
        }
    }
}
