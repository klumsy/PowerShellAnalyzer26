using System.Text.Json;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

public sealed class JsonBreakpointSetStore : IBreakpointSetStore
{
    private const string Format = "psa-breakpoint-set";
    private const int MaxBytes = 512 * 1024;
    private static readonly JsonSerializerOptions Options = new(JsonBreakpointWorkspaceStore.JsonOptions) { WriteIndented = true };

    public Task<IReadOnlyList<PortableBreakpointEntry>> ReadAsync(string path, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<PortableBreakpointEntry>>(async () =>
        {
            await using var stream = OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()
                ? UnixWorkspaceRead.OpenOrdinaryDocument(path)
                : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var length = stream.Length;
            if (length > MaxBytes) throw new InvalidDataException("The breakpoint set is too large.");
            var bytes = new byte[(int)length + 1];
            if (await stream.ReadAtLeastAsync(bytes.AsMemory(), bytes.Length, false, cancellationToken).ConfigureAwait(false) != length)
                throw new InvalidDataException("The breakpoint set changed while being read.");
            try
            {
                using var json = JsonDocument.Parse(bytes.AsMemory(0, (int)length), new JsonDocumentOptions
                {
                    MaxDepth = Options.MaxDepth, AllowDuplicateProperties = false
                });
                if (json.RootElement.Deserialize<Envelope>(Options) is not { Format: Format, Version: 1, Entries: { } entries })
                    throw new InvalidDataException("Unsupported breakpoint set format.");
                Validate(entries);
                return Array.AsReadOnly(entries);
            }
            catch (JsonException)
            {
                throw new InvalidDataException("The breakpoint set contains invalid JSON.");
            }
        }, cancellationToken);

    public Task WriteNewAsync(string path, IReadOnlyList<PortableBreakpointEntry> entries, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            Validate(entries);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new Envelope(Format, 1, entries.ToArray()), Options);
            if (bytes.Length > MaxBytes) throw new InvalidDataException("The breakpoint set is too large.");
            var destination = Path.GetFullPath(path);
            var temp = Path.Combine(Path.GetDirectoryName(destination)!, $".breakpoint-set-{Guid.NewGuid():N}.tmp");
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

    private static void Validate(IReadOnlyList<PortableBreakpointEntry> entries)
    {
        if (entries.Count is 0 or > PortableBreakpointEntry.MaximumEntries)
            throw new InvalidDataException($"A breakpoint set must contain 1 to {PortableBreakpointEntry.MaximumEntries} entries.");
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry is null || (entry.RelativePath is { } path
                ? !PortableBreakpointEntry.IsPortablePath(path) || entry.SourceHash is not { Length: 64 } hash || !hash.All(char.IsAsciiHexDigit)
                : entry.SourceHash is not null))
                throw new InvalidDataException($"Breakpoint set entry {i + 1} has an invalid workspace path or source fingerprint.");
            JsonBreakpointWorkspaceStore.ValidateBreakpoint(entry.ToWorkspaceDefinition("portable", entry.RelativePath), i);
        }
    }

    private sealed record Envelope(string Format, int Version, PortableBreakpointEntry[] Entries);
}
