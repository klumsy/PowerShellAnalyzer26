using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

public sealed class JsonSavedCommandHistoryStore : ISavedCommandHistoryStore
{
    private const int ByteLimit = 320 * 1024;
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private static readonly UnicodeEncoding StrictUtf16 = new(false, false, true);
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 6
    };

    public Task<SavedCommandHistory> LoadAsync(string profileRoot, CancellationToken token = default) => Task.Run(async () =>
    {
        token.ThrowIfCancellationRequested();
        var path = FilePath(profileRoot);
        try
        {
            await using var stream = OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()
                ? UnixWorkspaceRead.OpenOrdinaryDocument(path)
                : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, useAsync: true);
            var length = stream.Length;
            if (length is <= 0 or > ByteLimit) throw new InvalidDataException("Invalid saved command file size.");
            var buffer = new byte[(int)length + 1];
            var count = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, token).ConfigureAwait(false);
            if (count != length) throw new IOException("The saved command file changed while being read.");
            return JsonSerializer.Deserialize<Envelope>(buffer.AsSpan(0, count), Options) is { Version: 1, History: { } history }
                ? Validate(history) : throw new InvalidDataException("Unsupported saved command file format.");
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return SavedCommandHistory.Disabled;
        }
    }, token);

    public Task SaveAsync(string profileRoot, SavedCommandHistory history, CancellationToken token = default) => Task.Run(async () =>
    {
        token.ThrowIfCancellationRequested();
        var path = FilePath(profileRoot);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Envelope(1, Validate(history)), Options);
        if (bytes.Length > ByteLimit) throw new InvalidDataException("The saved command file is too large.");
        var folder = Path.GetDirectoryName(path)!;
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(folder);
        else Directory.CreateDirectory(folder, PrivateFile | UnixFileMode.UserExecute);
        // The caller owns the workspace profile and serializes writes. Remove abandoned unpublished copies.
        foreach (var file in Directory.EnumerateFiles(folder, ".command-history-*.tmp").Take(128))
        {
            token.ThrowIfCancellationRequested();
            var name = Path.GetFileName(file);
            if (name.Length == 53 && Guid.TryParseExact(name.AsSpan(17, 32), "N", out _)) File.Delete(file);
        }
        var temporary = Path.Combine(folder, $".command-history-{Guid.NewGuid():N}.tmp");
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
    }, token);

    private static SavedCommandHistory Validate(SavedCommandHistory history)
    {
        if (history.Commands is not { Count: <= SavedCommandHistory.MaximumCommands } || !history.Enabled && history.Commands.Count != 0)
            throw new InvalidDataException("Invalid saved command history.");
        var characters = 0;
        foreach (var command in history.Commands)
        {
            if (command is null || !SavedReplCommand.CanSaveText(command.Text) || !SavedReplCommand.IsValidLabel(command.Runspace) ||
                (characters += command.Text.Length) > SavedCommandHistory.MaximumTotalCharacters)
                throw new InvalidDataException("Invalid saved command entry.");
            StrictUtf16.GetByteCount(command.Text);
            StrictUtf16.GetByteCount(command.Runspace);
        }
        return history;
    }

    private static string FilePath(string root) => Path.Combine(Path.GetFullPath(root), "command-history.json");
    private sealed record Envelope(int Version, SavedCommandHistory History);
}
