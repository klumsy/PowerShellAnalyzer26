using System.Text.RegularExpressions;

namespace PowerShellAnalyzer.PowerShell;

internal static class EditorCompletionGuard
{
    private static readonly Regex DeclarationKeyword = new(
        @"(?:^|[^\p{L}\p{Nd}_-])(?:function|filter|workflow)(?:$|[^\p{L}\p{Nd}_-])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private const string TypeName = @"[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)*";
    private static readonly Regex OrdinaryGeneric = new(
        @"\[" + TypeName + @"\[[ \t]*" + TypeName + @"(?:[ \t]*,[ \t]*" + TypeName + @")+[ \t]*\]\]",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal enum Route { Native, NativeWithoutExtraParsing, Draft, Decline }

    public static Route Classify(string source)
    {
        if (!DeclarationKeyword.IsMatch(source))
        {
            return Route.Native;
        }

        var code = TryMaskInertText(source);
        var possibleDraft = code is null || DeclarationKeyword.IsMatch(code);
        var mayDiscover = CommandSignatureContext.MayDiscoverFromKeyword(source) ||
            CommandSignatureContext.MayProbeAssembly(source) && (code is null || !HasOnlyPlainGenericCommas(source, code));

        if (possibleDraft)
        {
            return mayDiscover ? Route.Decline : Route.Draft;
        }

        // An explicit native request is unchanged, but don't introduce a trigger
        // or comment-help parse for source the old guard would have declined.
        return mayDiscover ? Route.NativeWithoutExtraParsing : Route.Native;
    }

    internal static string? TryMaskInertText(string source, bool allowLiteralHereStrings = false, bool allowRecordSlotLiterals = false)
    {
        // This is a proof for a subset, not a PowerShell lexer. In particular,
        // smart quotes and non-ASCII whitespace can change token boundaries.
        if (source.Any(static ch => ch is not (>= ' ' and <= '~' or '\t' or '\r' or '\n')))
        {
            return null;
        }

        char[]? code = null;
        for (var index = 0; index < source.Length; index++)
        {
            var rest = source.AsSpan(index);
            if (source[index] == '`' || rest.StartsWith("${", StringComparison.Ordinal) ||
                rest.StartsWith("--%", StringComparison.Ordinal))
            {
                return null;
            }

            var start = index;
            var blockComment = rest.StartsWith("<#", StringComparison.Ordinal);
            if (blockComment || source[index] == '#')
            {
                // PowerShell reparses #requires as a command, not as inert text.
                if (!AfterWhitespace(source, index) || rest.StartsWith("#requires", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                if (blockComment)
                {
                    var contents = rest[2..];
                    var end = contents.IndexOf("#>", StringComparison.Ordinal);
                    if (end < 0 || contents[..end].Contains("<#", StringComparison.Ordinal))
                    {
                        return null;
                    }
                    index += end + 3;
                }
                else
                {
                    while (index + 1 < source.Length && source[index + 1] is not ('\r' or '\n'))
                    {
                        index++;
                    }
                }
            }
            else if (allowLiteralHereStrings && rest.StartsWith("@'", StringComparison.Ordinal))
            {
                if (!StartsLiteral(source, index) || !TryReadLiteralHereString(source, ref index))
                    return null;
            }
            else if (source[index] is '\'' or '"')
            {
                // Expandable strings with any possible interpolation are left
                // entirely to the original guard, including nested code.
                var ordinary = allowLiteralHereStrings ? StartsLiteral(source, index) : AfterWhitespace(source, index);
                if (!ordinary && (!allowRecordSlotLiterals || !StartsRecordSlot(source, index)) || !TryReadQuoted(source, ref index))
                {
                    return null;
                }
                // Do not mask special-position tokens. They stay visible to the assembly/discovery
                // checks; advancing past a simple quoted token just lets us mask earlier JSON/CSV.
                if (!ordinary)
                {
                    if (source.AsSpan(start, index - start + 1).IndexOfAny("[](),#\u0060$") >= 0) return null;
                    continue;
                }
            }
            else
            {
                continue;
            }

            code ??= source.ToCharArray();
            code.AsSpan(start, index - start + 1).Fill(' ');
        }

        return code is null ? source : new string(code);
    }

    private static bool AfterWhitespace(string source, int index) =>
        index == 0 || source[index - 1] is ' ' or '\t' or '\r' or '\n';

    private static bool StartsLiteral(string source, int index) =>
        AfterWhitespace(source, index) || source[index - 1] == '(';

    private static bool StartsRecordSlot(string source, int index)
    {
        if (index > 1 && source[index - 1] is '[' or '.') return true;
        if (index < 4 || source[index - 1] != ':') return false;
        var option = index - 2;
        while (option >= 0 && char.IsAsciiLetter(source[option])) option--;
        if (option < 0 || source[option] != '-' || !AfterWhitespace(source, option)) return false;
        var name = source.AsSpan(option + 1, index - option - 2);
        return name.Equals("ov", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("OutVariable", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("MemberName", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryReadLiteralHereString(string source, ref int index)
    {
        var line = index + 2;
        while (line < source.Length && source[line] is ' ' or '\t') line++;
        if (line == source.Length || source[line] is not ('\r' or '\n')) return false;
        for (var end = line + 1; end + 1 < source.Length; end++)
        {
            if (source[end - 1] is not ('\r' or '\n')) continue;
            var first = end;
            while (first < source.Length && source[first] is ' ' or '\t') first++;
            if (source.AsSpan(first).StartsWith("'@", StringComparison.Ordinal))
            {
                // The parser can recover after an indented terminator. Do not
                // mask any code that follows it while looking for another one.
                if (first != end) return false;
                index = end + 1;
                return true;
            }
        }
        return false;
    }

    private static bool TryReadQuoted(string source, ref int index)
    {
        var quote = source[index++];
        for (; index < source.Length; index++)
        {
            if (quote == '"' && source[index] is '$' or '`')
            {
                return false;
            }
            if (source[index] != quote)
            {
                continue;
            }
            if (index + 1 == source.Length || source[index + 1] != quote)
            {
                return true;
            }
            index++;
        }
        return false;
    }

    private static bool HasOnlyPlainGenericCommas(string source, string code)
    {
        var generics = OrdinaryGeneric.Matches(code).ToDictionary(match => match.Index, match => match.Length);
        char[]? probe = null;
        var depth = 0;
        for (var index = 0; index < code.Length; index++)
        {
            switch (code[index])
            {
                case '[' when depth == 0 && generics.TryGetValue(index, out var length) &&
                    code.AsSpan(index, length).SequenceEqual(source.AsSpan(index, length)):
                    // This complete bracketed type contains only unqualified
                    // generic arguments. No comments, quoting, or nested brackets.
                    probe ??= source.ToCharArray();
                    for (var offset = index; offset < index + length; offset++)
                    {
                        if (probe[offset] == ',')
                        {
                            probe[offset] = ' ';
                        }
                    }
                    index += length - 1;
                    break;
                case '[':
                    depth++;
                    break;
                case ']' when depth > 0:
                    depth--;
                    break;
                case ',' when depth > 0:
                    return false;
            }
        }
        // Keep the original probe's checks for everything except certified commas.
        return probe is not null && !CommandSignatureContext.MayProbeAssembly(new string(probe));
    }
}
