using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

public sealed class JsonDebuggerWatchWorkspaceStore : IDebuggerWatchWorkspaceStore
{
    private const int Version = 1;
    private const int MaxBytes = 2 * 1024 * 1024;
    private const UnixFileMode Owner = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private static readonly UnicodeEncoding StrictUtf16 = new(false, false, true);
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 8
    };

    public Task<DebuggerWatchWorkspace?> LoadAsync(string profileRoot, CancellationToken token) => Task.Run(async () =>
    {
        token.ThrowIfCancellationRequested();
        var path = Resolve(profileRoot);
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
            if (length > MaxBytes) throw TooLarge();
            var bytes = new byte[(int)length + 1];
            var count = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, token).ConfigureAwait(false);
            if (count != length) throw new IOException("Saved watch definitions changed while being read.");
            if (JsonSerializer.Deserialize<Envelope>(bytes.AsSpan(0, count), Options) is not { Version: Version, Workspace: { } workspace })
                throw new InvalidDataException("Unknown watch workspace format.");
            Validate(workspace);
            return workspace;
        }
    }, token);

    public Task SaveAsync(string profileRoot, DebuggerWatchWorkspace workspace, CancellationToken token) => Task.Run(async () =>
    {
        token.ThrowIfCancellationRequested();
        Validate(workspace);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Envelope(Version, workspace), Options);
        if (bytes.Length > MaxBytes) throw TooLarge();

        var path = Resolve(profileRoot);
        var directory = Path.GetDirectoryName(path)!;
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
        else Directory.CreateDirectory(directory, Owner | UnixFileMode.UserExecute);
        var temporary = Path.Combine(directory, $".watch-expressions-{Guid.NewGuid():N}.tmp");
        var mode = new FileStreamOptions { Access = FileAccess.Write, Mode = FileMode.CreateNew, Options = FileOptions.Asynchronous };
        if (!OperatingSystem.IsWindows()) mode.UnixCreateMode = Owner;
        var created = false;
        try
        {
            await using (var output = new FileStream(temporary, mode))
            {
                created = true;
                await output.WriteAsync(bytes, token).ConfigureAwait(false);
                await output.FlushAsync(token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
            created = false;
        }
        finally
        {
            if (created) TryDeleteTemporary(temporary);
        }
    }, token);

    public Task ForgetAsync(string profileRoot, CancellationToken token) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        var path = Resolve(profileRoot);
        DeleteUnpublishedSnapshots(Path.GetDirectoryName(path)!);
        try { File.Delete(path); }
        catch (DirectoryNotFoundException) { }
    }, token);

    private static string Resolve(string root) => Path.Combine(Path.GetFullPath(root), "Workspace", "watch-expressions.json");
    private static InvalidDataException TooLarge() => new("Saved watch definitions exceed the local profile limit.");

    private static void Validate(DebuggerWatchWorkspace workspace)
    {
        if (workspace.Contexts is null || workspace.Contexts.Count > DebuggerWatchWorkspace.MaxContexts) throw TooLarge();
        var slots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var scripts = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var totalCharacters = 0;
        foreach (var context in workspace.Contexts)
        {
            if (context is null || context.Key is not { Length: > 0 and <= 4096 } key || key.Any(char.IsControl) ||
                context.Watches is null || context.Watches.Count == 0 || !(context.PrivateScript
                    ? Path.IsPathFullyQualified(key) && Path.GetExtension(key).Equals(".ps1", StringComparison.OrdinalIgnoreCase) &&
                        scripts.Add(Path.GetFullPath(key))
                    : key.StartsWith("runspace", StringComparison.Ordinal) && int.TryParse(key.AsSpan(8), out var slot) &&
                        slot > 0 && key == $"runspace{slot}" && slots.Add(key)))
                throw new InvalidDataException("Invalid saved watch context.");
            if (context.Watches.Count > (context.PrivateScript ? DebuggerWatchSet.MaxEntries : DebuggerWatchWorkspace.MaxRunspaceWatches))
                throw TooLarge();

            var expressions = new HashSet<string>(StringComparer.Ordinal);
            var pins = new HashSet<int>();
            foreach (var watch in context.Watches)
            {
                if (watch?.Expression is not { Length: > 0 and <= OwnedDebuggerWatchValue.ExpressionLimit } expression ||
                    expression.Trim() != expression || expression.Any(ch => char.IsControl(ch) && ch is not ('\t' or '\r' or '\n')) ||
                    !expressions.Add(expression) || watch.PinOrder is { } pin && (pin < 0 || pin >= context.Watches.Count || !pins.Add(pin)))
                    throw new InvalidDataException("Invalid saved watch expression or pin order.");
                StrictUtf16.GetByteCount(expression);
                totalCharacters += expression.Length;
                if (totalCharacters > DebuggerWatchWorkspace.MaxExpressionCharacters) throw TooLarge();
            }
        }
    }

    private static void DeleteUnpublishedSnapshots(string folder)
    {
        if (!Directory.Exists(folder)) return;
        const string prefix = ".watch-expressions-";
        foreach (var file in Directory.EnumerateFiles(folder, $"{prefix}*.tmp"))
        {
            var name = Path.GetFileName(file);
            if (name.Length == prefix.Length + 36 && Guid.TryParseExact(name.AsSpan(prefix.Length, 32), "N", out _))
                File.Delete(file);
        }
    }

    private static void TryDeleteTemporary(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private sealed record Envelope(int Version, DebuggerWatchWorkspace Workspace);
}
