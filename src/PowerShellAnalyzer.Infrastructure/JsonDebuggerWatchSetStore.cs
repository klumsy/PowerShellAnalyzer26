using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

public sealed class JsonDebuggerWatchSetStore : IDebuggerWatchSetStore
{
    private const int Version = 1;
    private const int MaxBytes = 512 * 1024;
    private static readonly UnicodeEncoding StrictUtf16 = new(false, false, true);
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        WriteIndented = true,
        MaxDepth = 5
    };

    public Task<IReadOnlyList<DebuggerWatchSetEntry>> ReadAsync(string path, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<DebuggerWatchSetEntry>>(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var stream = OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()
                ? UnixWorkspaceRead.OpenOrdinaryDocument(path)
                : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var length = stream.Length;
            if (length > MaxBytes) throw new InvalidDataException("The watch set file is too large.");
            var bytes = new byte[(int)length + 1];
            var count = await stream.ReadAtLeastAsync(bytes.AsMemory(), bytes.Length, false, cancellationToken).ConfigureAwait(false);
            if (count != length) throw new IOException("The watch set changed while it was being read.");
            if (JsonSerializer.Deserialize<Envelope>(bytes.AsSpan(0, count), Options) is not { Version: Version, Entries: { } entries })
                throw new InvalidDataException("Unknown debugger watch set format.");
            Validate(entries);
            return Array.AsReadOnly(entries);
        }, cancellationToken);

    public Task WriteNewAsync(string path, IReadOnlyList<DebuggerWatchSetEntry> entries, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            Validate(entries);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new Envelope(Version, entries.ToArray()), Options);
            if (bytes.Length > MaxBytes) throw new InvalidDataException("The watch set is too large.");

            var destination = Path.GetFullPath(path);
            var temp = Path.Combine(Path.GetDirectoryName(destination)!, $".watch-set-{Guid.NewGuid():N}.tmp");
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.Asynchronous };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            var ownsTemp = false;
            try
            {
                await using (var stream = new FileStream(temp, options))
                {
                    ownsTemp = true;
                    await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                    await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
                cancellationToken.ThrowIfCancellationRequested();
                // The picker is not authority to replace a file or follow a destination link.
                File.Move(temp, destination, overwrite: false);
                ownsTemp = false;
            }
            finally
            {
                if (ownsTemp)
                {
                    try { File.Delete(temp); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
            }
        }, cancellationToken);

    private static void Validate(IReadOnlyList<DebuggerWatchSetEntry> entries)
    {
        if (entries.Count is 0 or > DebuggerWatchSet.MaxEntries)
            throw new InvalidDataException($"A watch set must contain 1 to {DebuggerWatchSet.MaxEntries} expressions.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry?.Expression is not { } expression || string.IsNullOrWhiteSpace(expression) ||
                expression.Length > OwnedDebuggerWatchValue.ExpressionLimit || expression != expression.Trim() ||
                expression.Any(ch => char.IsControl(ch) && ch is not ('\r' or '\n' or '\t')) || !names.Add(expression))
                throw new InvalidDataException("The watch set contains an invalid or duplicate expression.");
            StrictUtf16.GetByteCount(expression);
        }
    }

    private sealed record Envelope(int Version, DebuggerWatchSetEntry[] Entries);
}
