using System.Text.Json;
using PowerShellAnalyzer.Application.Abstractions;

namespace PowerShellAnalyzer.Infrastructure;

public sealed class JsonEditorAliasPreferenceStore : IEditorAliasPreferenceStore
{
    private const int MaxFileBytes = 64;
    private const UnixFileMode OwnerReadWrite = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    public async Task<bool> LoadAsync(string profileRoot, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await using var stream = new FileStream(GetPath(profileRoot), FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, bufferSize: MaxFileBytes + 1, useAsync: true);
            var buffer = new byte[MaxFileBytes + 1];
            var count = await stream.ReadAtLeastAsync(buffer, buffer.Length, false,
                cancellationToken).ConfigureAwait(false);
            return count <= MaxFileBytes && JsonSerializer.Deserialize<bool>(buffer.AsSpan(0, count));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    public async Task SaveAsync(string profileRoot, bool autoExpandAliases, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = GetPath(profileRoot);
        var directory = Path.GetDirectoryName(path)!;
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Options = FileOptions.Asynchronous
        };
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
        }
        else
        {
            Directory.CreateDirectory(directory, OwnerReadWrite | UnixFileMode.UserExecute);
            options.UnixCreateMode = OwnerReadWrite;
        }

        // A dedicated one-value file never requires rewriting other profile settings.
        var tempPath = Path.Combine(directory, $".auto-expand-aliases.{Guid.NewGuid():N}.tmp");
        var ownsTemp = false;
        try
        {
            await using (var stream = new FileStream(tempPath, options))
            {
                ownsTemp = true;
                await JsonSerializer.SerializeAsync(stream, autoExpandAliases, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(tempPath, path, overwrite: true);
            ownsTemp = false;
        }
        finally
        {
            if (ownsTemp)
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // Preserve the original write failure.
                }
            }
        }
    }

    private static string GetPath(string profileRoot) =>
        Path.Combine(Path.GetFullPath(profileRoot), "Editor", "auto-expand-aliases.json");
}
