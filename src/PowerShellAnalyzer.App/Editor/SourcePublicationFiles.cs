using System.Text;

namespace PowerShellAnalyzer.App.Editor;

internal sealed class SourcePublicationFiles : IDisposable
{
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private readonly object _gate = new();
    private DirectoryInfo? _printDirectory;
    private bool _disposed;

    public async Task<string> WritePrintPreviewAsync(string html, CancellationToken token)
    {
        string path;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            token.ThrowIfCancellationRequested();
            _printDirectory ??= Directory.CreateTempSubdirectory("psa-print-");
            path = Path.Combine(_printDirectory.FullName, $"source-{Guid.NewGuid():N}.html");
        }
        await WriteNewAsync(path, html, token).ConfigureAwait(false);
        return path;
    }

    public static Task WriteNewAsync(string path, string content, CancellationToken token, bool emitUtf8Bom = false) =>
        WriteNewAsync(path, (writer, cancellationToken) => writer.WriteAsync(content.AsMemory(), cancellationToken), token, emitUtf8Bom);

    internal static async Task WriteNewAsync(string path, Func<StreamWriter, CancellationToken, Task> write, CancellationToken token,
        bool emitUtf8Bom = false)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.Asynchronous, Share = FileShare.Read
        };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = PrivateFile;
        token.ThrowIfCancellationRequested();
        var created = false;
        try
        {
            await using var stream = new FileStream(path, options);
            created = true;
            await using (var writer = new StreamWriter(stream, new UTF8Encoding(emitUtf8Bom)))
                await write(writer, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }
        catch
        {
            if (created) TryDelete(() => File.Delete(path));
            throw;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            if (_printDirectory is { } directory) TryDelete(() => directory.Delete(recursive: true));
        }
    }

    private static void TryDelete(Action delete)
    {
        try { delete(); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
