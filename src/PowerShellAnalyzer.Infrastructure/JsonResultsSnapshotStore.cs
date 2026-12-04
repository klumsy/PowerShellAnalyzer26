using System.Text.Json;
using System.Text.Json.Serialization;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

public sealed class JsonResultsSnapshotStore : IResultsSnapshotStore
{
    private const string Format = "PowerShellAnalyzer.Results";
    private const int Version = 2;
    private const int MaxBytes = 8 * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        MaxDepth = 40,
        Converters = { new JsonStringEnumConverter<ResultSnapshotKind>(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    public Task<ResultSnapshot> ReadAsync(string path, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        var local = FullyQualifiedPath(path);
        await using var stream = OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()
            ? UnixWorkspaceRead.OpenOrdinaryDocument(local)
            : new FileStream(local, FileMode.Open, FileAccess.Read, FileShare.Read);
        var length = stream.Length;
        if (length is <= 0 or > MaxBytes)
            throw new InvalidDataException("The snapshot is empty or exceeds the 8 MB limit.");
        var bytes = new byte[(int)length + 1];
        var count = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, cancellationToken).ConfigureAwait(false);
        if (count != length)
            throw new IOException("The snapshot changed while it was being read.");
        var envelope = JsonSerializer.Deserialize<Envelope>(bytes.AsSpan(0, count), Options);
        if (envelope is not { Format: Format, Version: 1 or Version, Snapshot: { } snapshot })
            throw new InvalidDataException("Unknown results snapshot format or version.");
        Validate(snapshot, envelope.Version, cancellationToken);
        return snapshot;
    }, cancellationToken);

    public Task WriteNewAsync(string path, ResultSnapshot snapshot, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        Validate(snapshot, Version, cancellationToken);
        var destination = FullyQualifiedPath(path);
        var contents = JsonSerializer.SerializeToUtf8Bytes(new Envelope(Format, Version, snapshot), Options);
        if (contents.Length > MaxBytes)
            throw new InvalidDataException("The snapshot exceeds the 8 MB limit.");

        var temp = Path.Combine(Path.GetDirectoryName(destination)!, $".results-{Guid.NewGuid():N}.tmp");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.Asynchronous };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var ownsTemp = false;
        try
        {
            await using (var stream = new FileStream(temp, options))
            {
                ownsTemp = true;
                await stream.WriteAsync(contents, cancellationToken).ConfigureAwait(false);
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

    private static string FullyQualifiedPath(string path) =>
        Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : throw new IOException("Choose a local file path.");

    private static void Validate(ResultSnapshot snapshot, int version, CancellationToken token)
    {
        int nodes = 0, textLength = 0;
        if (snapshot.CapturedAt == default || snapshot.Roots is not { Count: > 0 and <= ResultSnapshot.MaxRoots } ||
            snapshot.OutputCount < snapshot.Roots.Count || snapshot.OutputCount > snapshot.Roots.Count && !snapshot.HasOmissions)
            throw new InvalidDataException("Invalid results snapshot header.");
        foreach (var root in snapshot.Roots)
            ReadNode(root, 0, hasKey: false);

        void ReadNode(ResultSnapshotNode node, int depth, bool hasKey)
        {
            token.ThrowIfCancellationRequested();
            if (node is null || ++nodes > ResultSnapshot.MaxNodes || depth > ResultSnapshot.MaxDepth ||
                !Enum.IsDefined(node.Kind) || node.Children is null || (node.KeyTypeName is not null) != hasKey)
                throw new InvalidDataException("Invalid or oversized results tree.");
            var isBranch = node.Kind is ResultSnapshotKind.Dictionary or ResultSnapshotKind.Sequence or ResultSnapshotKind.Record;
            if (node.ChildrenComplete is not null &&
                (version == 1 || !isBranch || node.ChildrenComplete == false && !snapshot.HasOmissions))
                throw new InvalidDataException("Invalid child coverage in results tree.");
            if (!isBranch && node.Children.Count > 0 || !snapshot.HasOmissions && node.Kind is
                ResultSnapshotKind.Cycle or ResultSnapshotKind.Deferred or ResultSnapshotKind.Opaque or
                ResultSnapshotKind.Redacted or ResultSnapshotKind.Truncated)
                throw new InvalidDataException("Invalid node in results tree.");
            CheckText(node.Name);
            CheckText(node.TypeName);
            CheckText(node.Text);
            if (node.KeyTypeName is not null)
                CheckText(node.KeyTypeName);
            foreach (var child in node.Children)
                ReadNode(child, depth + 1, hasKey: node.Kind == ResultSnapshotKind.Dictionary);
        }

        void CheckText(string? text)
        {
            if (text is null || text.Length > ResultSnapshot.MaxTextLength ||
                (textLength += text.Length) > ResultSnapshot.MaxTotalText)
                throw new InvalidDataException("Invalid or oversized results text.");
        }
    }

    private sealed record Envelope(string Format, int Version, ResultSnapshot Snapshot);
}
