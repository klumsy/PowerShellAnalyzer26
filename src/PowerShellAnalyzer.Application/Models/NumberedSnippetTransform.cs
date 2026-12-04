using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PowerShellAnalyzer.Application.Models;

public sealed class NumberedSnippetTransform
{
    internal const int MaximumExpansion = 16384;
    internal const string ExpansionError = "A snippet transform exceeded the expansion limit or could not finish safely.";
    private const int MaximumReplacementOperations = 131072;

    private readonly Regex _regex;
    private readonly bool _global;
    private readonly Part[] _parts;

    private NumberedSnippetTransform(Regex regex, bool global, Part[] parts)
        => (_regex, _global, _parts) = (regex, global, parts);

    private readonly record struct Part(string Text, int Group = -1, string? Modifier = null);

    // The caller consumes the closing brace, as it does for other braced fields.
    internal static bool TryRead(string template, ref int index, out NumberedSnippetTransform? transform, out string? error)
    {
        transform = null;
        var pattern = new StringBuilder();
        index++;
        while (index < template.Length && template[index] != '/' && pattern.Length <= 256)
        {
            var ch = template[index++];
            if (ch == '\\' && index < template.Length)
            {
                if (template[index] != '/') pattern.Append(ch);
                ch = template[index++];
            }
            pattern.Append(ch);
        }
        if (pattern.Length > 256 || index == template.Length || template[index++] != '/')
        {
            error = "Use a slash-delimited snippet regex of at most 256 characters.";
            return false;
        }

        var formatStart = index;
        var literal = new StringBuilder();
        var parts = new List<Part>();
        while (index < template.Length && template[index] != '/' && index - formatStart <= 512)
        {
            var ch = template[index++];
            if (ch == '\\' && index < template.Length && template[index] is '\\' or '/' or '$' or '}')
                literal.Append(template[index++]);
            else if (ch == '}')
            {
                error = "Close the snippet replacement with a slash, or escape a literal closing brace.";
                return false;
            }
            else if (ch == '$' && index < template.Length && (template[index] == '{' || char.IsAsciiDigit(template[index])))
            {
                if (literal.Length != 0)
                {
                    parts.Add(new(literal.ToString()));
                    literal.Clear();
                }
                if (!TryReadGroup(template, ref index, out var group, out var modifier))
                {
                    error = "Use capture references like $1 or ${1}, optionally with /upcase, /downcase, or /capitalize. Conditional replacements are not supported.";
                    return false;
                }
                parts.Add(new("", group, modifier));
            }
            else literal.Append(ch);
        }
        if (index - formatStart > 512 || index == template.Length || template[index++] != '/')
        {
            error = "Close the snippet replacement with a slash and keep the format within 512 characters.";
            return false;
        }
        if (literal.Length != 0) parts.Add(new(literal.ToString()));

        var options = RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
        var flags = new HashSet<char>();
        while (index < template.Length && template[index] != '}')
        {
            var flag = template[index++];
            if (flag is not ('g' or 'i' or 'm' or 's') || !flags.Add(flag))
            {
                error = "Use only the snippet regex options g, i, m, and s, each at most once.";
                return false;
            }
            options |= flag switch
            {
                'i' => RegexOptions.IgnoreCase,
                'm' => RegexOptions.Multiline,
                's' => RegexOptions.Singleline,
                _ => RegexOptions.None
            };
        }
        try
        {
            transform = new(new Regex(pattern.ToString(), options, TimeSpan.FromMilliseconds(10)), flags.Contains('g'), parts.ToArray());
        }
        catch (ArgumentException)
        {
            error = "The snippet transform has an invalid regex.";
            return false;
        }
        catch (NotSupportedException)
        {
            error = "The snippet regex is too complex or uses unsupported syntax, such as lookarounds or pattern backreferences.";
            return false;
        }
        error = null;
        return true;
    }

    public bool TryApply(string input, out string text)
    {
        text = "";
        if (input.Length > MaximumExpansion) return false;
        try
        {
            var match = _regex.Match(input);
            if (!match.Success)
            {
                text = input;
                return true;
            }
            var output = new StringBuilder(input.Length);
            var offset = 0;
            var operations = 0;
            do
            {
                operations += 1 + _parts.Length;
                if (operations > MaximumReplacementOperations) return false;
                output.Append(input.AsSpan(offset, match.Index - offset));
                foreach (var part in _parts)
                {
                    var value = part.Group == -1 ? part.Text.AsSpan() : match.Groups[part.Group].ValueSpan;
                    if (value.Length > MaximumExpansion - output.Length) return false;
                    switch (part.Modifier)
                    {
                        case "upcase": output.Append(value.ToString().ToUpperInvariant()); break;
                        case "downcase": output.Append(value.ToString().ToLowerInvariant()); break;
                        case "capitalize" when value.Length > 0: output.Append(char.ToUpperInvariant(value[0])).Append(value[1..]); break;
                        default: output.Append(value); break;
                    }
                }
                offset = match.Index + match.Length;
                if (!_global) break;
                match = match.NextMatch();
            } while (match.Success);
            if (input.Length - offset > MaximumExpansion - output.Length) return false;
            output.Append(input.AsSpan(offset));
            text = output.ToString();
            return true;
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static bool TryReadGroup(string template, ref int index, out int group, out string? modifier)
    {
        group = -1;
        modifier = null;
        var braced = template[index] == '{';
        if (braced) index++;
        var start = index;
        while (index < template.Length && char.IsAsciiDigit(template[index]) && index - start < 4) index++;
        if (!int.TryParse(template.AsSpan(start, index - start), NumberStyles.None, CultureInfo.InvariantCulture, out group) || group > 999)
            return false;
        if (!braced) return true;
        if (template.AsSpan(index).StartsWith(":/", StringComparison.Ordinal))
        {
            index += 2;
            start = index;
            while (index < template.Length && char.IsAsciiLetter(template[index]) && index - start <= 10) index++;
            modifier = template[start..index];
            if (modifier is not ("upcase" or "downcase" or "capitalize")) return false;
        }
        return index < template.Length && template[index++] == '}';
    }
}
