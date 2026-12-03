using System.Text.Json;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

public sealed class JsonEditorAppearanceStore : IEditorAppearanceStore
{
    private const int MaxFileBytes = 4096;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true, IgnoreReadOnlyProperties = true, MaxDepth = 8
    };

    public async Task<EditorAppearance> LoadAsync(string profileRoot, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await using var source = new FileStream(GetPath(profileRoot), FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, MaxFileBytes, useAsync: true);
            var buffer = new byte[MaxFileBytes + 1];
            var count = await source.ReadAtLeastAsync(buffer, buffer.Length, false, cancellationToken).ConfigureAwait(false);
            return count <= MaxFileBytes &&
                JsonSerializer.Deserialize<EditorAppearance>(buffer.AsSpan(0, count), JsonOptions) is { IsValid: true } appearance
                ? appearance : EditorAppearance.Default;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return EditorAppearance.Default;
        }
    }

    public async Task SaveAsync(string profileRoot, EditorAppearance appearance, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!appearance.IsValid) throw new ArgumentException("Invalid editor appearance.", nameof(appearance));

        var path = GetPath(profileRoot);
        var folder = Path.GetDirectoryName(path)!;
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.Asynchronous };
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(folder);
        else
        {
            const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            Directory.CreateDirectory(folder, owner | UnixFileMode.UserExecute);
            options.UnixCreateMode = owner;
        }

        var temporary = Path.Combine(folder, $".appearance-{Guid.NewGuid():N}.tmp");
        var created = false;
        try
        {
            await using (var destination = new FileStream(temporary, options))
            {
                created = true;
                await JsonSerializer.SerializeAsync(destination, appearance, JsonOptions, cancellationToken).ConfigureAwait(false);
                await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
            created = false;
        }
        finally
        {
            if (created)
            {
                try { File.Delete(temporary); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static string GetPath(string profileRoot) => Path.Combine(Path.GetFullPath(profileRoot), "Editor", "appearance.json");
}
