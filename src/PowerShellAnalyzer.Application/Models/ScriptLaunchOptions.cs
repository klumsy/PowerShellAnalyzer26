using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace PowerShellAnalyzer.Application.Models;

public sealed class ScriptLaunchOptions
{
    private const int MaxInputLength = 32_768;
    private const int MaxArguments = 128;

    private ScriptLaunchOptions(string? workingDirectory, JsonElement namedArguments, JsonElement positionalArguments)
    {
        WorkingDirectory = workingDirectory;
        NamedArguments = namedArguments;
        PositionalArguments = positionalArguments;
    }

    public string? WorkingDirectory { get; }
    public JsonElement NamedArguments { get; }
    public JsonElement PositionalArguments { get; }

    public static bool TryParse(string? directory, string? named, string? positional,
        [NotNullWhen(true)] out ScriptLaunchOptions? options, [NotNullWhen(false)] out string? error)
    {
        options = null;
        error = null;
        directory = string.IsNullOrWhiteSpace(directory) ? null : directory;
        if (directory is not null && (directory.Length > 4096 || !Path.IsPathFullyQualified(directory)))
        {
            error = "Enter an absolute working directory, or leave it blank.";
            return false;
        }
        try
        {
            if (directory is not null)
                directory = Path.GetFullPath(directory);
        }
        catch (ArgumentException)
        {
            error = "The working directory path is invalid.";
            return false;
        }

        if (!TryReadJson(named, "Named parameters", "{}", JsonValueKind.Object, out var names, out error) ||
            !TryReadJson(positional, "Positional arguments", "[]", JsonValueKind.Array, out var arguments, out error))
            return false;

        try
        {
            var uniqueNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in names.EnumerateObject())
            {
                var name = entry.Name;
                if (name.Length is 0 or > 128 || !char.IsLetter(name[0]) ||
                    name.Any(ch => !char.IsLetterOrDigit(ch) && ch is not ('_' or '-')))
                {
                    error = "Use parameter names without a leading dash, such as Name or Verbose.";
                    return false;
                }
                if (!uniqueNames.Add(name))
                {
                    error = "Named parameters must be unique (case-insensitive).";
                    return false;
                }
            }

            var remaining = MaxArguments;
            if (!names.EnumerateObject().All(entry => IsArgument(entry.Value, ref remaining)) ||
                !arguments.EnumerateArray().All(value => IsArgument(value, ref remaining)))
            {
                error = $"Use up to {MaxArguments} values: strings, finite numbers, true/false, null, or arrays of those values.";
                return false;
            }
        }
        catch (InvalidOperationException)
        {
            error = "Parameter names and string arguments must contain valid Unicode.";
            return false;
        }
        options = new(directory, names, arguments);
        return true;
    }

    private static bool IsArgument(JsonElement value, ref int remaining)
    {
        if (--remaining < 0)
            return false;
        if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
                if (!IsArgument(item, ref remaining))
                    return false;
            return true;
        }
        return value.ValueKind switch
        {
            JsonValueKind.Object => false,
            JsonValueKind.Number => value.TryGetDouble(out var number) && double.IsFinite(number),
            JsonValueKind.String => value.GetString() is not null,
            _ => true
        };
    }

    private static bool TryReadJson(string? text, string label, string empty, JsonValueKind kind,
        out JsonElement element, [NotNullWhen(false)] out string? error)
    {
        element = default;
        error = null;
        if (text?.Length > MaxInputLength)
        {
            error = $"{label} must fit in {MaxInputLength} characters.";
            return false;
        }
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? empty : text,
                new JsonDocumentOptions { MaxDepth = 8 });
            if (document.RootElement.ValueKind == kind)
            {
                element = document.RootElement.Clone();
                return true;
            }
        }
        catch (JsonException) { }
        error = kind == JsonValueKind.Object
            ? """Named parameters must be a JSON object, for example {"Name":"demo","Verbose":true}."""
            : """Positional arguments must be a JSON array, for example ["first value",42].""";
        return false;
    }
}
