using System.Globalization;
using System.Text;

namespace PowerShellAnalyzer.Application.Models;

public sealed record NumberedSnippetLayout(string Text, IReadOnlyList<NumberedSnippetField> Fields, int FinalOffset, int FieldsBeforeFinal);
public readonly record struct NumberedSnippetField(int Number, int Offset, string Text);

public static class NumberedSnippetTemplate
{
    public const int MaximumTemplateLength = 65536;

    public static bool TryParse(string template, out NumberedSnippetLayout? layout, out string? error)
    {
        layout = null;
        error = null;
        if (template.Length > MaximumTemplateLength || template.Contains('\0'))
        {
            error = "Enter a template of at most 65,536 characters.";
            return false;
        }

        var tokens = new List<(string Text, int? Number)>();
        var defaults = new Dictionary<int, string>();
        var literal = new StringBuilder();
        for (var i = 0; i < template.Length;)
        {
            var ch = template[i++];
            if (ch == '\\' && i < template.Length && IsEscapable(template[i]))
            {
                literal.Append(template[i++]);
                continue;
            }
            if (ch != '$' || i == template.Length || !(template[i] is '{' or '_' || char.IsAsciiLetterOrDigit(template[i])))
            {
                literal.Append(ch);
                continue;
            }
            var hasBraces = template[i] == '{';
            if (hasBraces) i++;
            var start = i;
            while (i < template.Length && char.IsAsciiDigit(template[i])) i++;
            if (i == start)
            {
                error = "Editor variables are not supported. Escape a literal PowerShell dollar sign with a backslash.";
                return false;
            }
            if (!int.TryParse(template.AsSpan(start, i - start), NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number > 999)
            {
                error = "Use tab-stop numbers from 0 to 999.";
                return false;
            }
            if (hasBraces)
            {
                if (number != 0 && i < template.Length && template[i] == ':')
                {
                    i++;
                    var value = new StringBuilder();
                    while (i < template.Length && template[i] != '}')
                    {
                        var next = template[i++];
                        if (next == '\\' && i < template.Length && IsEscapable(template[i]))
                            next = template[i++];
                        else if (next == '$' && i < template.Length && (template[i] is '{' or '_' || char.IsAsciiLetterOrDigit(template[i])))
                        {
                            error = "Nested fields and editor variables in defaults are not supported.";
                            return false;
                        }
                        value.Append(next);
                    }
                    var defaultText = value.ToString();
                    if (defaults.TryGetValue(number, out var previous) && previous != defaultText)
                    {
                        error = $"Tab stop {number} has conflicting defaults.";
                        return false;
                    }
                    defaults[number] = defaultText;
                }
                if (i == template.Length || template[i++] != '}')
                {
                    error = "Use a numbered field, a literal default, or $0. Choice lists and transforms are not supported.";
                    return false;
                }
            }
            if (literal.Length > 0)
            {
                tokens.Add((literal.ToString(), null));
                literal.Clear();
            }
            tokens.Add(("", number));
            if (tokens.Count > 130)
            {
                error = "Use at most 64 field occurrences and one final cursor stop.";
                return false;
            }
        }
        if (literal.Length > 0) tokens.Add((literal.ToString(), null));

        var expanded = new StringBuilder();
        var fields = new List<NumberedSnippetField>();
        var numbers = new HashSet<int>();
        int? finish = null;
        var fieldsBeforeFinal = 0;
        foreach (var token in tokens)
        {
            if (token.Number is not { } number) expanded.Append(token.Text);
            else if (number == 0)
            {
                if (finish is not null)
                {
                    error = "Use only one $0 final cursor position.";
                    return false;
                }
                finish = expanded.Length;
                fieldsBeforeFinal = fields.Count;
            }
            else
            {
                if (fields.Count == 64 || (numbers.Add(number) && numbers.Count > 12))
                {
                    error = "Use at most 12 distinct fields and 64 occurrences.";
                    return false;
                }
                if (fields.LastOrDefault() is { Number: > 0 } previous && previous.Offset + previous.Text.Length == expanded.Length)
                {
                    error = "Separate adjacent editable fields with literal text.";
                    return false;
                }
                var value = defaults.GetValueOrDefault(number, "");
                fields.Add(new(number, expanded.Length, value));
                expanded.Append(value);
            }
            if (expanded.Length > 16384)
            {
                error = "The expanded template exceeds 16,384 characters.";
                return false;
            }
        }

        var text = expanded.ToString();
        if (fields.Count == 0 && string.IsNullOrWhiteSpace(text))
        {
            error = "Add PowerShell text or an editable field.";
            return false;
        }
        layout = new(text, fields, finish ?? text.Length, finish is null ? fields.Count : fieldsBeforeFinal);
        return true;
    }

    public static string ToPortableBody(SnippetDefinition snippet)
    {
        if (snippet.UsesTabStops) return snippet.ScriptText;
        var occurrences = SnippetFieldLayout.Resolve(snippet);
        var fields = new Dictionary<string, int>(StringComparer.Ordinal);
        var template = new StringBuilder();
        var offset = 0;
        foreach (var occurrence in occurrences)
        {
            AppendLiteral(snippet.ScriptText.AsSpan(offset, occurrence.Offset - offset));
            var first = fields.TryAdd(occurrence.Value, fields.Count + 1);
            template.Append('$').Append('{').Append(fields[occurrence.Value].ToString(CultureInfo.InvariantCulture));
            if (first)
            {
                template.Append(':');
                AppendLiteral(occurrence.Value);
            }
            template.Append('}');
            offset = occurrence.Offset + occurrence.Value.Length;
        }
        AppendLiteral(snippet.ScriptText.AsSpan(offset));
        return template.ToString();

        void AppendLiteral(ReadOnlySpan<char> value)
        {
            foreach (var ch in value)
            {
                if (IsEscapable(ch)) template.Append('\\');
                template.Append(ch);
            }
        }
    }

    private static bool IsEscapable(char ch) => ch is '\\' or '$' or '}';
}
