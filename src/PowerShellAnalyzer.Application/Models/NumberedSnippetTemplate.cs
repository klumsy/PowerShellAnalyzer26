using System.Globalization;
using System.Text;

namespace PowerShellAnalyzer.Application.Models;

public sealed record NumberedSnippetLayout(string Text, IReadOnlyList<NumberedSnippetField> Fields, int FinalOffset, int FieldsBeforeFinal);
public readonly record struct NumberedSnippetField(int Number, int Offset, string Text, IReadOnlyList<string>? Choices = null,
    NumberedSnippetTransform? Transform = null);
public sealed record NumberedSnippetContext(string SelectedText, string SelectionIndent, string DocumentName, string? FilePath);

public static class NumberedSnippetTemplate
{
    public const int MaximumTemplateLength = 65536;
    private const int MaximumExpansion = NumberedSnippetTransform.MaximumExpansion;
    private const string ExpansionError = "The expanded template exceeds 16,384 characters.";

    public static bool TryParse(string template, out NumberedSnippetLayout? layout, out string? error)
        => TryParse(template, null, out layout, out error);

    public static bool TryParse(string template, NumberedSnippetContext? context, out NumberedSnippetLayout? layout, out string? error)
    {
        layout = null;
        error = null;
        if (template.Length > MaximumTemplateLength || template.Contains('\0'))
        {
            error = "Enter a template of at most 65,536 characters.";
            return false;
        }

        var tokens = new List<(string Text, int? Number, NumberedSnippetTransform? Transform)>();
        var editableNumbers = new HashSet<int>();
        var defaults = new Dictionary<int, string>();
        var choiceLists = new Dictionary<int, string[]>();
        var literal = new StringBuilder();
        for (var i = 0; i < template.Length;)
        {
            if (literal.Length > MaximumExpansion)
            {
                error = ExpansionError;
                return false;
            }
            var offset = i;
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
                if (!TryReadVariable(template, ref i, hasBraces, context, offset, out var value, out error)) return false;
                literal.Append(value);
                continue;
            }
            if (!int.TryParse(template.AsSpan(start, i - start), NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number > 999)
            {
                error = "Use tab-stop numbers from 0 to 999.";
                return false;
            }
            NumberedSnippetTransform? transform = null;
            if (hasBraces)
            {
                if (number != 0 && i < template.Length && template[i] == ':')
                {
                    i++;
                    if (!TryReadDefault(template, ref i, context, offset, allowVariables: true, out var value, out error)) return false;
                    if (choiceLists.ContainsKey(number) || defaults.TryGetValue(number, out var previous) && previous != value)
                    {
                        error = $"Tab stop {number} has conflicting defaults.";
                        return false;
                    }
                    defaults[number] = value;
                }
                else if (number != 0 && i < template.Length && template[i] == '|')
                {
                    i++;
                    if (!TryReadChoices(template, ref i, out var choices))
                    {
                        error = "Use up to 24 single-line choices, each up to 256 characters, and close the list with |}.";
                        return false;
                    }
                    if (defaults.ContainsKey(number) || choiceLists.TryGetValue(number, out var previous) && !choices.SequenceEqual(previous))
                    {
                        error = $"Tab stop {number} has conflicting defaults or choices.";
                        return false;
                    }
                    choiceLists[number] = choices;
                }
                else if (number != 0 && i < template.Length && template[i] == '/')
                {
                    if (!NumberedSnippetTransform.TryRead(template, ref i, out transform, out error)) return false;
                }
                if (i == template.Length || template[i++] != '}')
                {
                    error = "Use a numbered field, default, choice list, transform, or $0.";
                    return false;
                }
            }
            if (literal.Length > 0)
            {
                tokens.Add((literal.ToString(), null, null));
                literal.Clear();
            }
            tokens.Add(("", number, transform));
            if (transform is null && number != 0) editableNumbers.Add(number);
            if (tokens.Count > 130)
            {
                error = "Use at most 64 field occurrences and one final cursor stop.";
                return false;
            }
        }
        if (literal.Length > 0) tokens.Add((literal.ToString(), null, null));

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
                if (!editableNumbers.Contains(number))
                {
                    error = $"A transform of tab stop {number} needs a separate editable occurrence.";
                    return false;
                }
                var choices = choiceLists.GetValueOrDefault(number);
                var value = choices is not null ? choices[0] : defaults.GetValueOrDefault(number, "");
                if (token.Transform is { } transform && !transform.TryApply(value, out value))
                {
                    error = NumberedSnippetTransform.ExpansionError;
                    return false;
                }
                fields.Add(new(number, expanded.Length, value, token.Transform is null ? choices : null, token.Transform));
                expanded.Append(value);
            }
            if (expanded.Length > MaximumExpansion)
            {
                error = ExpansionError;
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

    private static bool TryReadVariable(string template, ref int index, bool braced, NumberedSnippetContext? context,
        int indentOffset, out string value, out string? error)
    {
        var start = index;
        while (index < template.Length && (template[index] == '_' || char.IsAsciiLetterOrDigit(template[index]))) index++;
        var name = template[start..index];
        var resolved = name switch
        {
            "TM_SELECTED_TEXT" or "SELECTION" => context is null ? "<selection>" : FormatSelection(context, template, indentOffset),
            "TM_FILENAME" => context?.DocumentName ?? "<filename>",
            "TM_FILENAME_BASE" => context is null ? "<filename base>" : Path.GetFileNameWithoutExtension(context.DocumentName),
            "TM_DIRECTORY" => context is null ? "<directory>" : Path.GetDirectoryName(context.FilePath) ?? "",
            "TM_FILEPATH" => context is null ? "<file path>" : context.FilePath ?? "",
            _ => ""
        };
        value = resolved ?? "";
        if (resolved is null || value.Length > MaximumExpansion || value.Contains('\0'))
        {
            error = "The resolved editor selection or path is not valid snippet text or exceeds 16,384 characters.";
            return false;
        }
        if (name is not ("TM_SELECTED_TEXT" or "SELECTION" or "TM_FILENAME" or "TM_FILENAME_BASE" or "TM_DIRECTORY" or "TM_FILEPATH"))
        {
            error = "Editor variables are limited to the selection and document path. Escape a literal PowerShell dollar sign with a backslash.";
            return false;
        }

        if (braced)
        {
            if (index < template.Length && template[index] == ':')
            {
                index++;
                if (!TryReadDefault(template, ref index, context, indentOffset, allowVariables: false, out var fallback, out error)) return false;
                if (value.Length == 0) value = fallback;
            }
            else if (index < template.Length && template[index] == '/')
            {
                if (!NumberedSnippetTransform.TryRead(template, ref index, out var transform, out error)) return false;
                if (!transform!.TryApply(value, out value))
                {
                    error = NumberedSnippetTransform.ExpansionError;
                    return false;
                }
            }
            if (index == template.Length || template[index++] != '}')
            {
                error = "Use a closing brace, a literal variable fallback, or a transform.";
                return false;
            }
        }
        error = null;
        return true;
    }

    private static bool TryReadDefault(string template, ref int index, NumberedSnippetContext? context, int indentOffset,
        bool allowVariables, out string text, out string? error)
    {
        var value = new StringBuilder();
        while (index < template.Length && template[index] != '}')
        {
            if (value.Length > MaximumExpansion)
            {
                text = "";
                error = ExpansionError;
                return false;
            }
            var ch = template[index++];
            if (ch == '\\' && index < template.Length && IsEscapable(template[index]))
                value.Append(template[index++]);
            else if (ch == '$' && index < template.Length && (template[index] is '{' or '_' || char.IsAsciiLetterOrDigit(template[index])))
            {
                var braced = template[index] == '{';
                if (braced) index++;
                if (!allowVariables || index == template.Length || char.IsAsciiDigit(template[index]))
                {
                    text = "";
                    error = "Nested fields are not supported. Use only editor variables or literal text in field defaults.";
                    return false;
                }
                if (!TryReadVariable(template, ref index, braced, context, indentOffset, out var expanded, out error))
                {
                    text = "";
                    return false;
                }
                value.Append(expanded);
            }
            else value.Append(ch);
        }
        text = value.ToString();
        error = null;
        return true;
    }

    private static bool TryReadChoices(string template, ref int index, out string[] choices)
    {
        choices = [];
        var values = new List<string>();
        var value = new StringBuilder();
        while (index < template.Length)
        {
            var ch = template[index++];
            if (ch == '|' && index < template.Length && template[index] == '}')
            {
                values.Add(value.ToString());
                choices = values.ToArray();
                return true;
            }
            if (ch == ',')
            {
                values.Add(value.ToString());
                if (values.Count == 24) return false;
                value.Clear();
                continue;
            }
            if (char.IsControl(ch) || ch == '|' || value.Length == 256) return false;
            if (ch == '\\' && index < template.Length && template[index] is '\\' or ',' or '|') ch = template[index++];
            value.Append(ch);
        }
        return false;
    }

    private static string? FormatSelection(NumberedSnippetContext context, string template, int offset)
    {
        var selection = context.SelectedText;
        if (selection.Length > MaximumExpansion) return null;
        if (!selection.Contains('\n')) return selection;
        var lineStart = template.AsSpan(0, offset).LastIndexOfAny('\r', '\n') + 1;
        var prefix = template.AsSpan(lineStart, offset - lineStart);
        if (prefix.IndexOfAnyExcept(' ', '\t') >= 0) return selection;

        var lines = selection.Split('\n');
        var result = new StringBuilder(selection.Length).Append(lines[0]);
        foreach (var line in lines.Skip(1))
        {
            var content = line.AsSpan();
            if (content.StartsWith(context.SelectionIndent, StringComparison.Ordinal)) content = content[context.SelectionIndent.Length..];
            var includePrefix = content.Length > 0 && !content.SequenceEqual("\r");
            if (result.Length + 1 + content.Length + (includePrefix ? prefix.Length : 0) > MaximumExpansion) return null;
            result.Append('\n');
            if (includePrefix) result.Append(prefix);
            result.Append(content);
        }
        return result.ToString();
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
