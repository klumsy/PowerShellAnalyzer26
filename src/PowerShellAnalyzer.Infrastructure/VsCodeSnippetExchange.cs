using System.Text.Json;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

public sealed class VsCodeSnippetExchange : ISnippetExchange
{
    private const int MaxBytes = 8 * 1024 * 1024;
    private const int MaxReviewRows = 256;

    public Task<IReadOnlyList<SnippetExchangeEntry>> ReadAsync(string path, CancellationToken token) =>
        Task.Run<IReadOnlyList<SnippetExchangeEntry>>(async () =>
        {
            await using var stream = OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()
                ? UnixWorkspaceRead.OpenOrdinaryDocument(path)
                : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var length = stream.Length;
            if (length is <= 0 or > MaxBytes) throw new InvalidDataException("Choose a snippet file up to 8 MiB.");
            var bytes = new byte[(int)length + 1];
            if (await stream.ReadAtLeastAsync(bytes, bytes.Length, false, token).ConfigureAwait(false) != length)
                throw new InvalidDataException("The snippet file changed while it was being read.");

            try
            {
                var start = bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0;
                using var json = JsonDocument.Parse(bytes.AsMemory(start, (int)length - start), new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true,
                    AllowDuplicateProperties = false,
                    MaxDepth = 8
                });
                if (json.RootElement.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("A VS Code snippet file must contain a named object for each snippet.");
                var rows = json.RootElement.EnumerateObject().Take(MaxReviewRows + 1).ToArray();
                if (rows.Length is 0 or > MaxReviewRows)
                    throw new InvalidDataException("Choose a file with 1 to 256 snippets.");
                var duplicates = rows.GroupBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
                    .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
                return rows.Select(row =>
                {
                    token.ThrowIfCancellationRequested();
                    return duplicates.Contains(row.Name)
                        ? new SnippetExchangeEntry(DisplayName(row.Name), null, "Duplicate name in this file.")
                        : ReadEntry(row);
                }).ToArray();
            }
            catch (JsonException)
            {
                throw new InvalidDataException("The snippet file is not valid VS Code JSON or JSONC.");
            }
        }, token);

    public Task WriteNewAsync(string path, IReadOnlyList<SnippetDefinition> snippets, CancellationToken token) =>
        Task.Run(async () =>
        {
            if (snippets.Count is 0 or > UserSnippetSnapshot.MaximumEntries)
                throw new InvalidDataException("There are no personal snippets to export.");
            var destination = Path.GetFullPath(path);
            var staging = Path.Combine(Path.GetDirectoryName(destination)!, $".psa-snippets-{Guid.NewGuid():N}.tmp");
            var fileOptions = new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.Asynchronous
            };
            if (!OperatingSystem.IsWindows()) fileOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            var ownsStage = false;
            try
            {
                await using (var stream = new FileStream(staging, fileOptions))
                {
                    ownsStage = true;
                    using var output = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
                    output.WriteStartObject();
                    var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var snippet in snippets)
                    {
                        token.ThrowIfCancellationRequested();
                        var body = NumberedSnippetTemplate.ToPortableBody(snippet);
                        if (UserSnippetValidation.GetError(snippet) is not null || !names.Add(snippet.Name) ||
                            !NumberedSnippetTemplate.TryParse(body, out _, out _))
                            throw new InvalidDataException($"Could not export '{snippet.Name}' in portable snippet format.");
                        output.WriteStartObject(snippet.Name);
                        output.WriteString("scope", "powershell");
                        output.WritePropertyName("prefix");
                        if (snippet.Prefixes is { Count: > 0 } prefixes)
                        {
                            output.WriteStartArray();
                            foreach (var prefix in prefixes) output.WriteStringValue(prefix);
                            output.WriteEndArray();
                        }
                        else output.WriteStringValue(snippet.Name);
                        output.WriteString("body", body);
                        if (snippet.Description.Length > 0) output.WriteString("description", snippet.Description);
                        output.WriteEndObject();
                    }
                    output.WriteEndObject();
                    await output.FlushAsync(token).ConfigureAwait(false);
                    if (stream.Length > MaxBytes) throw new InvalidDataException("The snippet export exceeds 8 MiB.");
                    await stream.FlushAsync(token).ConfigureAwait(false);
                }
                token.ThrowIfCancellationRequested();
                File.Move(staging, destination, overwrite: false);
                ownsStage = false;
            }
            finally
            {
                if (ownsStage)
                {
                    try { File.Delete(staging); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
            }
        }, token);

    private static SnippetExchangeEntry ReadEntry(JsonProperty row)
    {
        if (row.Value.ValueKind != JsonValueKind.Object) return Reject("Expected a snippet object.");
        var fields = row.Value;
        string description = "";
        if (fields.TryGetProperty("description", out var detail))
        {
            if (detail.ValueKind != JsonValueKind.String) return Reject("Description must be text.");
            description = detail.GetString()!;
        }
        if (fields.TryGetProperty("scope", out var scope))
        {
            if (scope.ValueKind != JsonValueKind.String) return Reject("Language scope must be text.");
            if (scope.GetString() is { Length: > 0 } languages &&
                !languages.Split(',').Any(language => language.Trim().Equals("powershell", StringComparison.OrdinalIgnoreCase)))
                return Reject("Not scoped to PowerShell.");
        }
        if (fields.TryGetProperty("isFileTemplate", out var fileTemplate) && fileTemplate.ValueKind != JsonValueKind.False)
            return Reject("File-replacement templates are not imported as insertion snippets.");
        if (!fields.TryGetProperty("body", out var body) || ReadStrings(body, 16384) is not { Length: > 0 } lines)
            return Reject("Body must be a string or an array of lines.");
        string[]? prefixes = null;
        if (fields.TryGetProperty("prefix", out var prefix) && (prefixes = ReadStrings(prefix, 8)) is null)
            return Reject("Prefix must be text or an array of up to eight strings.");
        var definition = new SnippetDefinition(row.Name, description, string.Join('\n', lines), UsesTabStops: true, Prefixes: prefixes);
        if (UserSnippetValidation.GetError(definition) is { } error) return Reject(error);
        if (!NumberedSnippetTemplate.TryParse(definition.ScriptText, out var layout, out error) || layout is null)
            return Reject(error ?? "Invalid numbered fields.");
        return new SnippetExchangeEntry(row.Name, definition, null, layout.Text,
            layout.Fields.Select(field => field.Number).Distinct().Count());

        SnippetExchangeEntry Reject(string issue) => new(DisplayName(row.Name), null, issue);
    }

    private static string[]? ReadStrings(JsonElement value, int limit) => value.ValueKind switch
    {
        JsonValueKind.String => [value.GetString()!],
        JsonValueKind.Array when value.GetArrayLength() <= limit &&
            value.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String) =>
            value.EnumerateArray().Select(item => item.GetString()!).ToArray(),
        _ => null
    };

    private static string DisplayName(string name) =>
        string.IsNullOrWhiteSpace(name) ? "(Unnamed snippet)" : new string(name.Take(65).Select(ch => char.IsControl(ch) ? ' ' : ch).ToArray());
}
