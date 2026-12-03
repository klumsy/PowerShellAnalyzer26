using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal static class SyntaxOnlyDependencyPreamble
{
    private const string Requires = "#requires";
    private const int MaximumDirectives = 24;
    private const int MaximumDirectiveLength = 4096;
    private const int MaximumBoundaries = 48;
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal sealed record UsingScan(string Text, UsingDependency[] Dependencies, int End);

    internal sealed record UsingDependency(int Start, int End, ExpressionAst? Module, ExpressionAst? Assembly = null);

    internal sealed record SyntaxScan(string Text, ScriptBlockAst Script, Token[] Tokens, ParseError[] Errors);

    internal static SyntaxScan? ReadSyntaxOnly(string source, CancellationToken token)
    {
        if (source.Length > DiskSiblingSource.MaximumBytes) return null;
        var hasRequires = source.Contains(Requires, StringComparison.OrdinalIgnoreCase);
        // Neutralize before lexing, not after: the parser reparses requirement comments.
        var probe = hasRequires ? source.Replace(Requires, "#psamaskd", StringComparison.OrdinalIgnoreCase) : source;
        var usings = ReadUsingPreamble(probe, token);
        var masked = usings?.Text ?? probe;
        if (!hasRequires && usings is null) return null;
        if (usings?.Dependencies.Any(span => source.AsSpan(span.Start, span.End - span.Start)
                .Contains(Requires, StringComparison.OrdinalIgnoreCase)) == true) return null;
        if (PowerShellScriptParseService.ParsePassiveEditorText(masked, out var tokens, out var errors) is not { } script) return null;
        if (!hasRequires) return new(masked, script, tokens, errors);
        var requirements = 0;
        foreach (var comment in tokens)
        {
            token.ThrowIfCancellationRequested();
            // Nested interpolation comments are not script requirements in PowerShell.
            if (comment.Kind != TokenKind.Comment) continue;
            var span = source.AsSpan(comment.Extent.StartOffset, comment.Extent.EndOffset - comment.Extent.StartOffset);
            if (!span.StartsWith(Requires, StringComparison.OrdinalIgnoreCase)) continue;
            if (++requirements > MaximumDirectives || span.Length > MaximumDirectiveLength || !IsLiteralRequirement(span)) return null;
        }
        return new(masked, script, tokens, errors);
    }

    internal static UsingScan? ReadUsingPreamble(string source, CancellationToken token = default)
    {
        if (source.Length > DiskSiblingSource.MaximumBytes || !source.Contains("using", StringComparison.OrdinalIgnoreCase)) return null;
        char[]? masked = null;
        var dependencies = new List<UsingDependency>();
        var offset = source.StartsWith('\uFEFF') ? 1 : 0;
        var end = offset;
        for (var count = 0; count < MaximumDirectives; count++)
        {
            token.ThrowIfCancellationRequested();
            offset = SkipTrivia(source, offset);
            if (!StartsUsing(source.AsSpan(offset)) || FindUsing(source, offset, token) is not { } scope) break;
            if (scope.Kind is "module" or "assembly")
            {
                masked ??= source.ToCharArray();
                for (var i = offset; i < scope.End; i++)
                    if (masked[i] is not ('\r' or '\n')) masked[i] = ' ';
                dependencies.Add(new(offset, scope.End, scope.Kind == "module" ? scope.Argument : null,
                    scope.Kind == "assembly" ? scope.Argument : null));
            }
            end = scope.End;
            offset = scope.Next;
        }
        return masked is null ? null : new(new(masked), dependencies.ToArray(), end);
    }

    private static bool StartsUsing(ReadOnlySpan<char> text) => text.StartsWith("using", StringComparison.OrdinalIgnoreCase) &&
        text.Length > 5 && (text[5] is ' ' or '\t' || text is [_, _, _, _, _, '`', '\r' or '\n', ..]);

    private static (string Kind, ExpressionAst Argument, int End, int Next)? FindUsing(string source, int start, CancellationToken token)
    {
        var limit = Math.Min(source.Length, start + MaximumDirectiveLength);
        var attempts = 0;
        for (var end = start + 5; end <= limit; end++)
        {
            if (end != source.Length && source[end] is not (';' or '\r' or '\n')) continue;
            if (++attempts > MaximumBoundaries) break;
            token.ThrowIfCancellationRequested();
            var newline = end < source.Length && source[end] is '\r' or '\n';
            var semicolon = end < source.Length && source[end] == ';';
            var next = end == source.Length ? end : end + (source[end] == '\r' && end + 1 < source.Length && source[end + 1] == '\n' ? 2 : 1);
            // Same width as "using"; the directive itself never reaches the parser.
            var ordinary = string.Concat("psa__", source.AsSpan(start + 5, next - start - 5));
            var command = ParseInertCommand(ordinary, out var tokens, out var errors);
            var continued = newline && tokens.Any(item => item.Kind == TokenKind.LineContinuation && item.Extent.StartOffset == end - start - 1);
            // A semicolon inside a comment or quoted path is not a directive separator.
            if (!continued && (!semicolon || tokens.Any(item => item.Kind == TokenKind.Semi && item.Extent.StartOffset == end - start)) &&
                errors.Length == 0 && command?.CommandElements is
                [StringConstantExpressionAst { Value: "psa__" },
                    StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } keyword, ExpressionAst argument] &&
                keyword.Value.Equals(keyword.Extent.Text, StringComparison.OrdinalIgnoreCase))
            {
                var kind = keyword.Value.ToLowerInvariant();
                if ((kind is "namespace" or "assembly" && IsName(argument)) || (kind == "module" && IsModule(argument)))
                    return (kind, argument, start + command.Extent.EndOffset, next);
            }
            if (newline && !continued && !errors.Any(error => error.IncompleteInput)) break;
            if (newline) end = next - 1;
        }
        return null;
    }

    private static int SkipTrivia(string source, int offset)
    {
        while (offset < source.Length)
        {
            if (source[offset] is ' ' or '\t' or '\r' or '\n') offset++;
            else if (source[offset] == '#')
            {
                var eol = source.AsSpan(offset).IndexOfAny('\r', '\n');
                offset = eol < 0 ? source.Length : offset + eol;
            }
            else if (source.AsSpan(offset).StartsWith("<#", StringComparison.Ordinal))
            {
                var close = source.IndexOf("#>", offset + 2, StringComparison.Ordinal);
                offset = close < 0 ? source.Length : close + 2;
            }
            else break;
        }
        return offset;
    }

    private static CommandAst? ParseInertCommand(string text, out Token[] tokens, out ParseError[] errors) =>
        PowerShellScriptParseService.ParsePassiveEditorText(text, out tokens, out errors) is
            { UsingStatements.Count: 0, EndBlock.Statements: [var statement] } &&
        WorkspaceModuleExports.GetDirectCommand(statement) is { InvocationOperator: TokenKind.Unknown } command ? command : null;

    private static bool IsLiteralRequirement(ReadOnlySpan<char> comment)
    {
        if (comment.Length > Requires.Length && comment[Requires.Length] is not (' ' or '\t')) return false;
        var ordinary = string.Concat("psaguard_", comment[Requires.Length..]);
        if (ParseInertCommand(ordinary, out _, out var errors) is not { } command || errors.Length > 0) return false;
        var args = command.CommandElements;
        var seen = new HashSet<string>(Names);
        for (var index = 1; index < args.Count; index++)
        {
            if (args[index] is not CommandParameterAst parameter || !seen.Add(parameter.ParameterName)) return false;
            if (Names.Equals(parameter.ParameterName, "RunAsAdministrator") && parameter.Argument is null) continue;
            var value = parameter.Argument;
            if (value is null && (++index == args.Count || (value = args[index] as ExpressionAst) is null)) return false;
            if (Names.Equals(parameter.ParameterName, "Modules"))
            {
                if (value is ArrayLiteralAst items ? !items.Elements.All(IsModule) : !IsModule(value)) return false;
            }
            else if (Names.Equals(parameter.ParameterName, "Version"))
            {
                var version = value.Extent.Text.Trim('\'', '"');
                if (value is not ConstantExpressionAst || !Version.TryParse(version, out _) &&
                    !(version.Length > 0 && version.All(char.IsAsciiDigit) && int.TryParse(version, out _))) return false;
            }
            else if (Names.Equals(parameter.ParameterName, "Assembly") && IsName(value)) continue;
            else if (!Names.Equals(parameter.ParameterName, "PSEdition") ||
                value is not StringConstantExpressionAst name || !(Names.Equals(name.Value, "Core") || Names.Equals(name.Value, "Desktop")))
                return false;
        }
        return true;
    }

    private static bool IsName(ExpressionAst value) => value is StringConstantExpressionAst { Value.Length: > 0 } name &&
        !string.IsNullOrWhiteSpace(name.Value);

    private static bool IsModule(ExpressionAst value) => IsName(value) || value is HashtableAst &&
        WorkspaceModuleExports.ReadRequirements(value) is [var specification] && !string.IsNullOrWhiteSpace(specification.Path);
}
