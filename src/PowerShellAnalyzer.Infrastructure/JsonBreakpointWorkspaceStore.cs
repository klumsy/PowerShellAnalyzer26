using System.Buffers;
using System.Text.Json;
using System.Text.Json.Serialization;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

public sealed class JsonBreakpointWorkspaceStore : IBreakpointWorkspaceStore
{
    private const int LegacySchemaVersion = 1;
    private const int VerifiedSourceSchemaVersion = 2;
    private const int MaxFileBytes = 1024 * 1024;
    private const int MaxBreakpoints = 2048;
    private const int MaxJsonDepth = 8;
    private const UnixFileMode OwnerReadWrite = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        MaxDepth = MaxJsonDepth,
        Converters =
        {
            new JsonStringEnumConverter<BreakpointKind>(JsonNamingPolicy.CamelCase, allowIntegerValues: false),
            new JsonStringEnumConverter<VariableBreakpointAccess>(JsonNamingPolicy.CamelCase, allowIntegerValues: false),
            new JsonStringEnumConverter<BreakpointHitMode>(JsonNamingPolicy.CamelCase, allowIntegerValues: false)
        }
    };

    public Task<IReadOnlyList<SavedWorkspaceBreakpoint>> LoadAsync(
        string artifactRoot, CancellationToken cancellationToken = default) =>
        ReadAsync(GetPath(artifactRoot), cancellationToken);

    public async Task SaveAsync(
        string artifactRoot, IReadOnlyList<SavedWorkspaceBreakpoint> breakpoints,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(breakpoints);
        var path = GetPath(artifactRoot);
        var data = Serialize(breakpoints, cancellationToken);
        var directory = Path.GetDirectoryName(path)!;
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
        }
        else
        {
            Directory.CreateDirectory(directory, OwnerReadWrite | UnixFileMode.UserExecute);
        }

        // The temp is on the same filesystem, and only its creator is responsible for cleanup.
        var tempPath = Path.Combine(directory, $".breakpoints.{Guid.NewGuid():N}.tmp");
        var ownsTemp = false;
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Options = FileOptions.Asynchronous
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = OwnerReadWrite;
            }

            await using (var stream = new FileStream(tempPath, options))
            {
                ownsTemp = true;
                await stream.WriteAsync(data, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            // Refuse to replace data we cannot read, even if this caller skipped loading first.
            await ReadAsync(path, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(tempPath, path, overwrite: true);
            ownsTemp = false;
        }
        finally
        {
            if (ownsTemp)
            {
                TryDeleteTemp(tempPath);
            }
        }
    }

    private static string GetPath(string artifactRoot) =>
        Path.Combine(Path.GetFullPath(artifactRoot), "Debugger", "breakpoints.json");

    private static async Task<IReadOnlyList<SavedWorkspaceBreakpoint>> ReadAsync(
        string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        FileStream stream;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, bufferSize: 4096, useAsync: true);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return [];
        }

        await using (stream.ConfigureAwait(false))
        {
            var length = stream.Length;
            if (length > MaxFileBytes)
            {
                throw FileTooLarge();
            }

            // Read at most the observed length plus one, so a growing file cannot defeat the cap.
            var buffer = new byte[(int)length + 1];
            var count = await stream.ReadAtLeastAsync(buffer, buffer.Length, false,
                cancellationToken).ConfigureAwait(false);
            if (count != length)
            {
                if (count > MaxFileBytes)
                {
                    throw FileTooLarge();
                }

                throw new InvalidDataException("The breakpoint workspace file changed while being read.");
            }

            return Deserialize(buffer.AsMemory(0, count), cancellationToken);
        }
    }

    private static IReadOnlyList<SavedWorkspaceBreakpoint> Deserialize(
        ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        try
        {
            using var document = JsonDocument.Parse(data, new JsonDocumentOptions
            {
                MaxDepth = MaxJsonDepth,
                AllowDuplicateProperties = false
            });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("schemaVersion", out var version) ||
                version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out var schemaVersion))
            {
                throw new InvalidDataException("The breakpoint workspace file is missing a valid schema version.");
            }

            if (schemaVersion is not (LegacySchemaVersion or VerifiedSourceSchemaVersion))
            {
                throw new InvalidDataException($"Breakpoint workspace schema version {schemaVersion} is not supported.");
            }

            if (root.GetPropertyCount() != 2 ||
                !root.TryGetProperty("breakpoints", out var breakpoints) || breakpoints.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("The breakpoint workspace file must contain a breakpoint array.");
            }

            var result = new SavedWorkspaceBreakpoint[ValidateCount(breakpoints.GetArrayLength())];
            var index = 0;
            foreach (var element in breakpoints.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var breakpoint = element.Deserialize<SavedWorkspaceBreakpoint>(JsonOptions);
                ValidateBreakpoint(breakpoint, index);
                if (schemaVersion == LegacySchemaVersion && breakpoint!.Anchor is { VerifiedForPrivateLaunch: true })
                {
                    throw InvalidBreakpoint(index);
                }
                result[index++] = breakpoint!;
            }

            return Array.AsReadOnly(result);
        }
        catch (JsonException)
        {
            // Parser errors can include private property names or values supplied by the file.
            throw new InvalidDataException("The breakpoint workspace file contains invalid breakpoint JSON.");
        }
    }

    private static ReadOnlyMemory<byte> Serialize(
        IReadOnlyList<SavedWorkspaceBreakpoint> breakpoints, CancellationToken cancellationToken)
    {
        var count = ValidateCount(breakpoints.Count);
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer);
        writer.WriteStartObject();
        // Profiles with no private-source proof remain readable by the legacy app.
        writer.WriteNumber("schemaVersion", breakpoints.Any(item => item?.Anchor is { VerifiedForPrivateLaunch: true })
            ? VerifiedSourceSchemaVersion : LegacySchemaVersion);
        writer.WriteStartArray("breakpoints");
        for (var index = 0; index < count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var breakpoint = breakpoints[index];
            ValidateBreakpoint(breakpoint, index);
            JsonSerializer.Serialize(writer, breakpoint, JsonOptions);
            if (writer.BytesCommitted + writer.BytesPending > MaxFileBytes)
            {
                throw FileTooLarge();
            }
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.Flush();
        return buffer.WrittenCount <= MaxFileBytes ? buffer.WrittenMemory : throw FileTooLarge();
    }

    private static int ValidateCount(int count) => count <= MaxBreakpoints ? count
        : throw new InvalidDataException($"The breakpoint workspace cannot contain more than {MaxBreakpoints} breakpoints.");

    private static InvalidDataException FileTooLarge() =>
        new($"The breakpoint workspace file exceeds the {MaxFileBytes}-byte limit.");

    internal static void ValidateBreakpoint(SavedWorkspaceBreakpoint? breakpoint, int index)
    {
        if (breakpoint is null || !IsIdentifier(breakpoint.RunspaceName, 256) ||
            (breakpoint.SourcePath is not null && !IsIdentifier(breakpoint.SourcePath, 4096)) ||
            (breakpoint.Access is { } access && !Enum.IsDefined(access)))
        {
            throw InvalidBreakpoint(index);
        }

        var validRules = (breakpoint.Condition is null || (breakpoint.Tracepoint is null &&
                !string.IsNullOrWhiteSpace(breakpoint.Condition) && IsText(breakpoint.Condition, 8192))) &&
            (breakpoint.HitFilter is null || (breakpoint.Tracepoint is null && breakpoint.HitFilter.IsValid));
        var valid = breakpoint.Kind switch
        {
            BreakpointKind.Line => breakpoint.SourcePath is not null && breakpoint.Line >= 1 && breakpoint.Column >= 0 &&
                breakpoint.Target is null && breakpoint.Access is null &&
                validRules && IsTracepoint(breakpoint.Tracepoint) && IsAnchor(breakpoint.Anchor) &&
                (breakpoint.Anchor?.VerifiedForPrivateLaunch != true ||
                    breakpoint.Column == 0 && Path.IsPathFullyQualified(breakpoint.SourcePath)),
            BreakpointKind.Command or BreakpointKind.Variable => breakpoint.Line == 0 && breakpoint.Column == 0 &&
                IsIdentifier(breakpoint.Target, 1024) && validRules && breakpoint.Tracepoint is null && breakpoint.Anchor is null &&
                (breakpoint.Kind == BreakpointKind.Variable || breakpoint.Access is null),
            _ => false
        };
        if (!valid)
        {
            throw InvalidBreakpoint(index);
        }
    }

    private static InvalidDataException InvalidBreakpoint(int index) =>
        new($"Breakpoint workspace entry {index + 1} contains invalid breakpoint metadata.");

    private static bool IsIdentifier(string? value, int maxLength) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maxLength && !value.Any(char.IsControl);

    private static bool IsText(string? value, int maxLength) =>
        value is not null && value.Length <= maxLength && !value.Contains('\0');

    private static bool IsTracepoint(TracepointInfo? tracepoint) =>
        tracepoint is null || (IsText(tracepoint.Message, 512) && tracepoint.Variables is { Count: <= 16 } &&
            tracepoint.Variables.All(name => IsIdentifier(name, 128)) &&
            (!tracepoint.UseCapturePlaceholders || TracepointMessageTemplate.TryCreate(tracepoint.Message, tracepoint.Variables.Count, out _, out _)));

    private static bool IsAnchor(SavedBreakpointAnchor? anchor) =>
        anchor is null || (IsHash(anchor.StatementHash) && IsHash(anchor.SourceHash) &&
            (anchor.PreviousLineHash is null || IsHash(anchor.PreviousLineHash)) &&
            (anchor.NextLineHash is null || IsHash(anchor.NextLineHash)));

    private static bool IsHash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    private static void TryDeleteTemp(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Cleanup must not hide the original write error or cancellation.
        }
    }
}
