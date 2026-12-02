using System.Management.Automation;
using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal static class WorkspaceScriptModuleRequirements
{
    private const string Directive = "#requires";
    private const int MaxDirectives = 24;
    private const int MaxLine = 4096;
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal sealed record Scan(string Masked, WorkspaceModuleExports.Requirement[] Modules, (int Start, int End)[] Directives);

    internal static Scan? Read(string source)
    {
        if (source.Length > DiskSiblingSource.MaximumBytes || !source.Contains(Directive, StringComparison.OrdinalIgnoreCase)) return null;
        var directives = new List<(int Start, int End)>();
        char[]? probe = null;
        for (var offset = 0; offset < source.Length;)
        {
            var newline = source.AsSpan(offset).IndexOfAny('\r', '\n');
            var end = newline < 0 ? source.Length : offset + newline;
            var first = offset;
            while (first < end && source[first] is ' ' or '\t') first++;
            var line = source.AsSpan(first, end - first);
            if (line.StartsWith(Directive, StringComparison.OrdinalIgnoreCase) &&
                (line.Length == Directive.Length || line[Directive.Length] is ' ' or '\t'))
            {
                if (line.Length > MaxLine || directives.Count == MaxDirectives) return null;
                directives.Add((first, end));
                // Keep quote and comment delimiters unchanged while proving this is a real comment,
                // not a line inside a here-string or block comment. Never parse a live directive.
                probe ??= source.ToCharArray();
                "psa_mask".AsSpan().CopyTo(probe.AsSpan(first + 1, Directive.Length - 1));
            }
            offset = end + 1;
        }
        if (probe is null || PowerShellScriptParseService.ParseGuardedEditorSource(new(probe), out var tokens, out _) is null)
            return null;
        var commentOffsets = tokens.Where(token => token.Kind == TokenKind.Comment)
            .Select(token => (token.Extent.StartOffset, token.Extent.EndOffset)).ToHashSet();
        var modules = new List<WorkspaceModuleExports.Requirement>();
        foreach (var (start, end) in directives)
        {
            if (!commentOffsets.Contains((start, end)) || !ReadDirective(source.AsSpan(start + Directive.Length, end - start - Directive.Length), modules))
                return null;
            probe.AsSpan(start, end - start).Fill(' ');
        }
        return modules.Count == 0 ? null : new(new(probe), modules.ToArray(), directives.ToArray());
    }

    private static bool ReadDirective(ReadOnlySpan<char> arguments, List<WorkspaceModuleExports.Requirement> modules)
    {
        var ordinary = string.Concat("psa_requirement", arguments);
        if (PowerShellScriptParseService.ParseGuardedEditorSource(ordinary, out _, out var errors) is not
            { EndBlock.Statements: [var statement] } || errors.Length != 0 ||
            WorkspaceModuleExports.GetDirectCommand(statement) is not { InvocationOperator: TokenKind.Unknown } command)
            return false;

        var flags = new HashSet<string>(Names);
        var elements = command.CommandElements;
        for (var index = 1; index < elements.Count; index += 2)
        {
            if (index + 1 >= elements.Count || elements[index] is not CommandParameterAst { Argument: null } flag ||
                !flags.Add(flag.ParameterName) || elements[index + 1] is not ExpressionAst value) return false;

            if (Names.Equals(flag.ParameterName, "Modules"))
            {
                if (WorkspaceModuleExports.ReadRequirements(value) is not { Length: > 0 } required ||
                    modules.Count + required.Length > MaxDirectives || required.Any(module => !module.IsExplicitScriptFile && !module.IsName)) return false;
                modules.AddRange(required);
            }
            else if (Names.Equals(flag.ParameterName, "Version"))
            {
                if (value is not ConstantExpressionAst || !Version.TryParse(value.Extent.Text.Trim('\'', '"'), out var version) ||
                    version > PSVersionInfo.PSVersion) return false;
            }
            else if (!Names.Equals(flag.ParameterName, "PSEdition") || value is not StringConstantExpressionAst edition ||
                !Names.Equals(edition.Value, "Core")) return false;
        }
        return flags.Count != 0;
    }
}
