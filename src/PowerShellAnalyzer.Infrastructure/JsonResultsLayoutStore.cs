using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

public sealed class JsonResultsLayoutStore : IResultsLayoutStore
{
    private const string Format = "PowerShellAnalyzer.ResultsLayout";
    private const int KeyOrderVersion = 1;
    private const int AggregateOrderVersion = 2;
    private const int FilterVersion = 3;
    private const int ByteLimit = 128 * 1024;
    private static readonly UnicodeEncoding StrictUtf16 = new(false, false, true);
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        WriteIndented = true,
        MaxDepth = 8
    };

    public Task<ResultsLayout> ReadAsync(string path, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        var local = LocalPath(path);
        await using var stream = OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()
            ? UnixWorkspaceRead.OpenOrdinaryDocument(local)
            : new FileStream(local, FileMode.Open, FileAccess.Read, FileShare.Read);
        var length = stream.Length;
        if (length is <= 0 or > ByteLimit) throw new InvalidDataException("The layout is empty or exceeds 128 KB.");
        var bytes = new byte[(int)length + 1];
        var count = await stream.ReadAtLeastAsync(bytes.AsMemory(), bytes.Length, false, cancellationToken).ConfigureAwait(false);
        if (count != length) throw new IOException("The results layout changed while it was being read.");
        if (JsonSerializer.Deserialize<Envelope>(bytes.AsSpan(0, count), Options) is not { Format: Format, Layout: { } layout } file ||
            file.Version != VersionOf(layout))
            throw new InvalidDataException("Unknown results layout format or version.");
        Validate(layout);
        return layout;
    }, cancellationToken);

    public Task WriteNewAsync(string path, ResultsLayout layout, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        Validate(layout);
        var destination = LocalPath(path);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Envelope(Format, VersionOf(layout), layout), Options);
        if (bytes.Length > ByteLimit) throw new InvalidDataException("The results layout exceeds 128 KB.");

        var temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".results-layout-{Guid.NewGuid():N}.tmp");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.Asynchronous };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var ownsTemporary = false;
        try
        {
            await using (var stream = new FileStream(temporary, options))
            {
                ownsTemporary = true;
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: false);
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
    }, cancellationToken);

    private static string LocalPath(string path) =>
        Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : throw new IOException("Choose a local layout file.");

    private static int VersionOf(ResultsLayout layout) => layout.Filter is not null ? FilterVersion :
        layout.GroupOrder is null ? KeyOrderVersion : AggregateOrderVersion;

    private static void Validate(ResultsLayout layout)
    {
        if (layout.Columns is not { Count: > 0 and <= ResultsLayout.ColumnLimit } ||
            layout.GroupBy is not { Count: <= ResultsLayout.GroupLimit } ||
            layout.SortBy is not { Count: > 0 and <= ResultsLayout.ColumnLimit })
            throw new InvalidDataException("Invalid results layout size.");
        var columns = new HashSet<string>(StringComparer.Ordinal);
        foreach (var column in layout.Columns)
        {
            if (column is null || !IsColumnKey(column.Key) || !columns.Add(column.Key) ||
                column.Width is { } width && (!double.IsFinite(width) || width <= 0 || width > ResultsLayout.WidthLimit))
                throw new InvalidDataException("The layout contains an invalid column name, duplicate column, or invalid width.");
        }
        if (!layout.Columns.Any(column => column.Shown))
            throw new InvalidDataException("A layout must show at least one column.");
        if (layout.GroupBy.Any(key => key is null || key == ResultTableColumn.OutputClassKey ||
                !columns.Contains(key == ResultTableColumn.GroupByOutputClass ? ResultTableColumn.OutputClassKey : key)) ||
            layout.GroupBy.Distinct(StringComparer.Ordinal).Count() != layout.GroupBy.Count ||
            layout.SortBy.Any(key => key.Column is null || !columns.Contains(key.Column)) ||
            layout.SortBy.Select(key => key.Column).Distinct(StringComparer.Ordinal).Count() != layout.SortBy.Count)
            throw new InvalidDataException("A grouping or sort rule does not name a unique column in this layout.");
        if (layout.GroupOrder is { } order && (layout.GroupBy.Count == 0 || !Enum.IsDefined(order.Kind) ||
            (order.UsesMeasure ? order.Column is null || !columns.Contains(order.Column) : order.Column is not null)))
            throw new InvalidDataException("The group order needs a valid grouping, mode, and measure column.");
        if (layout.Filter is { } filter) ValidateFilter(filter);
    }

    internal static void ValidateFilter(ResultsLayoutFilter filter)
    {
        if (filter.Query is not { Length: <= ResultsLayoutFilter.QueryLimit } ||
            filter.Rules is not { Count: <= ResultsLayout.ColumnLimit } ||
            filter.Query.Trim().Length == 0 && filter.Rules.Count == 0)
            throw new InvalidDataException("Invalid filter in the results layout.");
        CheckText(filter.Query);
        var columns = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in filter.Rules)
        {
            if (rule is null || !IsColumnKey(rule.Column) || !columns.Add(rule.Column) ||
                rule.Keep is not null && (rule.Exclude is not null || rule.Range is not null) ||
                rule.Keep is null && rule.Range is null && rule.Exclude is not { Count: > 0 } ||
                rule.Range is not null && rule.Range.Decode() is null)
                throw new InvalidDataException("The layout has an invalid or duplicate filter column rule.");
            CheckValues(rule.Keep);
            CheckValues(rule.Exclude);
        }
    }

    private static void CheckValues(IReadOnlyList<ResultsLayoutFilterValue>? choices)
    {
        if (choices is null) return;
        if (choices.Count > ResultsLayoutFilter.ChoiceLimit)
            throw new InvalidDataException("The layout has too many exact filter values.");
        var values = new HashSet<(bool Missing, ResultGroupingKey Key)>();
        foreach (var choice in choices)
        {
            if (choice?.Decode() is not { } identity || !values.Add(identity))
                throw new InvalidDataException("The layout has an invalid or duplicate exact filter value.");
            if (choice.Data is { } data) CheckText(data);
        }
    }

    private static void CheckText(string text)
    {
        if (text.Contains('\0')) throw new InvalidDataException("Filter text contains a NUL character.");
        try { _ = StrictUtf16.GetByteCount(text); }
        catch (EncoderFallbackException error) { throw new InvalidDataException("Filter text contains invalid UTF-16.", error); }
    }

    private static bool IsColumnKey(string? key)
    {
        if (key is not { Length: > 0 and <= ResultsLayout.NameLimit } ||
            key is ResultTableColumn.NoGrouping or ResultTableColumn.GroupByOutputClass) return false;
        var name = key.AsSpan(key[0] == '\0' ? 1 : 0);
        if (name.IsEmpty || name.IsWhiteSpace()) return false;
        foreach (var ch in name)
            if (char.IsControl(ch) || char.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.Format) return false;
        try { return StrictUtf16.GetByteCount(name) > 0; }
        catch (EncoderFallbackException) { return false; }
    }

    private sealed record Envelope(string Format, int Version, ResultsLayout Layout);
}
