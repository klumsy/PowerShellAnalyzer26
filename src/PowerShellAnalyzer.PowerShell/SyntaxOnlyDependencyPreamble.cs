using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal static class SyntaxOnlyDependencyPreamble
{
    private const int MaximumDirectives = 24;
    private const int MaximumDirectiveLength = 4096;
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    // Only rewrite leading, standalone directives whose arguments can be proved literal.
    // The whole result still has to pass the ordinary no-discovery parser gate.
    internal static string? Mask(string source, CancellationToken token)
    {
        char[]? masked = null;
        var directives = 0;
        for (var offset = 0; offset < source.Length;)
        {
            token.ThrowIfCancellationRequested();
            var end = EndOfLine(source, offset);
            var line = source.AsSpan(offset, end - offset);
            while (!line.IsEmpty && line[0] is ' ' or '\t') line = line[1..];
            var start = end - line.Length;
            if (line.IsEmpty)
            {
                offset = end + 1;
                continue;
            }

            if (line.StartsWith("<#", StringComparison.Ordinal))
            {
                var close = source.IndexOf("#>", start + 2, StringComparison.Ordinal);
                if (close < 0) break;
                var followingEnd = EndOfLine(source, close + 2);
                var following = source.AsSpan(close + 2, followingEnd - close - 2).Trim();
                if (!following.IsEmpty && (following[0] != '#' || IsWord(following, "#requires"))) break;
                offset = followingEnd + 1;
                continue;
            }

            var requires = IsWord(line, "#requires");
            var usingWord = IsWord(line, "using");
            if (!requires && line[0] == '#')
            {
                offset = end + 1;
                continue;
            }
            if (usingWord && IsWord(line[5..].TrimStart(), "namespace"))
            {
                // Keep namespace directives in the checked text so their own syntax is diagnosed.
                if (!IsLiteralDirective(line, requires: false, keepNamespace: true)) break;
                offset = end + 1;
                continue;
            }
            if ((!requires && !usingWord) || ++directives > MaximumDirectives || line.Length > MaximumDirectiveLength ||
                !IsLiteralDirective(line, requires)) break;

            masked ??= source.ToCharArray();
            masked.AsSpan(start, line.Length).Fill(' ');
            offset = end + 1;
        }
        return masked is null ? null : new(masked);
    }

    private static int EndOfLine(string source, int start)
    {
        var offset = source.AsSpan(start).IndexOfAny('\r', '\n');
        return offset < 0 ? source.Length : start + offset;
    }

    private static bool IsWord(ReadOnlySpan<char> text, string word) => text.StartsWith(word, StringComparison.OrdinalIgnoreCase) &&
        (text.Length == word.Length || text[word.Length] is ' ' or '\t');

    private static bool IsLiteralDirective(ReadOnlySpan<char> line, bool requires, bool keepNamespace = false)
    {
        // Parse it as an ordinary, inert command. Never give the parser the directive being classified.
        var ordinary = requires ? string.Concat("psaguard_", line[9..]) : string.Concat("psa__", line[5..]);
        if (PowerShellScriptParseService.ParseGuardedEditorSource(ordinary, out _, out var errors) is not
            { UsingStatements.Count: 0, EndBlock.Statements: [var statement] } || errors.Length != 0 ||
            WorkspaceModuleExports.GetDirectCommand(statement) is not { InvocationOperator: TokenKind.Unknown } command)
            return false;

        var args = command.CommandElements;
        if (!requires)
        {
            return args is [_, StringConstantExpressionAst keyword, ExpressionAst argument] &&
                (keepNamespace ? Names.Equals(keyword.Value, "namespace") && IsName(argument) :
                    Names.Equals(keyword.Value, "assembly") ? IsName(argument) : Names.Equals(keyword.Value, "module") && IsModule(argument));
        }
        if (args.Count < 2) return false;
        var seen = new HashSet<string>(Names);
        for (var index = 1; index < args.Count; index++)
        {
            if (args[index] is not CommandParameterAst { Argument: null } parameter || !seen.Add(parameter.ParameterName)) return false;
            if (Names.Equals(parameter.ParameterName, "RunAsAdministrator")) continue;
            if (++index == args.Count || args[index] is not ExpressionAst value) return false;
            if (Names.Equals(parameter.ParameterName, "Modules"))
            {
                if (value is ArrayLiteralAst items ? !items.Elements.All(IsModule) : !IsModule(value)) return false;
            }
            else if (Names.Equals(parameter.ParameterName, "Version"))
            {
                if (value is not ConstantExpressionAst || !Version.TryParse(value.Extent.Text.Trim('\'', '"'), out _)) return false;
            }
            else if (!Names.Equals(parameter.ParameterName, "PSEdition") ||
                value is not StringConstantExpressionAst name || !(Names.Equals(name.Value, "Core") || Names.Equals(name.Value, "Desktop")))
                return false;
        }
        return true;
    }

    private static bool IsName(ExpressionAst value) => value is StringConstantExpressionAst { Value.Length: > 0 } name &&
        !string.IsNullOrWhiteSpace(name.Value);

    private static bool IsModule(ExpressionAst value)
    {
        if (IsName(value)) return true;
        if (value is not HashtableAst table) return false;
        var keys = new HashSet<string>(Names);
        foreach (var pair in table.KeyValuePairs)
        {
            if (pair.Item1 is not StringConstantExpressionAst key || !keys.Add(key.Value) ||
                pair.Item2 is not PipelineAst { PipelineElements: [CommandExpressionAst { Redirections.Count: 0, Expression: StringConstantExpressionAst literal }] })
                return false;
            if (Names.Equals(key.Value, "ModuleName"))
            {
                if (!IsName(literal)) return false;
            }
            else if (Names.Equals(key.Value, "GUID"))
            {
                if (!Guid.TryParse(literal.Value, out _)) return false;
            }
            else if (!(Names.Equals(key.Value, "ModuleVersion") || Names.Equals(key.Value, "RequiredVersion") || Names.Equals(key.Value, "MaximumVersion")) ||
                !Version.TryParse(literal.Value, out _)) return false;
        }
        return keys.Contains("ModuleName") && keys.Count > 1 &&
            !(keys.Contains("RequiredVersion") && (keys.Contains("ModuleVersion") || keys.Contains("MaximumVersion")));
    }
}
