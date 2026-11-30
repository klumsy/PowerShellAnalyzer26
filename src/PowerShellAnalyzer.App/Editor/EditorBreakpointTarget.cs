using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.App.Editor;

internal sealed record EditorBreakpointTarget(BreakpointKind Kind, string Target)
{
    public static EditorBreakpointTarget? Resolve(string text, int offset, bool atCaret)
    {
        if (offset < 0 || offset > text.Length)
        {
            return null;
        }

        if (PowerShellScriptParseService.ParseGuardedEditorSource(text, out var tokens, out _) is not { } script)
        {
            return null;
        }
        // Use outer tokens so neither variable reads nor commands inside strings become targets.
        var token = tokens.FirstOrDefault(token => token.Kind is not (TokenKind.NewLine or TokenKind.EndOfInput) &&
            token.Extent.StartOffset <= offset && offset < token.Extent.EndOffset);
        if (token is null && atCaret && (offset == text.Length || char.IsWhiteSpace(text[offset])))
        {
            token = tokens.LastOrDefault(token => token.Extent.StartOffset < offset && token.Extent.EndOffset == offset);
        }

        if (token is VariableToken { VariablePath.IsVariable: true } variable)
        {
            return ResolveVariable(variable);
        }

        if (token is null or VariableToken || token.Kind == TokenKind.Comment)
        {
            return null;
        }

        var command = (CommandAst?)script.Find(node => node is CommandAst
            {
                CommandElements: [StringConstantExpressionAst literal, ..]
            } && literal.Extent.StartOffset == token.Extent.StartOffset && literal.Extent.EndOffset == token.Extent.EndOffset,
            searchNestedScriptBlocks: true);
        return command?.GetCommandName() is { } commandName && !string.IsNullOrWhiteSpace(commandName) &&
            commandName == commandName.Trim() && !commandName.Any(char.IsControl)
            ? new(BreakpointKind.Command, WildcardPattern.Escape(commandName))
            : null;
    }

    private static EditorBreakpointTarget? ResolveVariable(VariableToken variable)
    {
        // Native write breakpoints match unqualified names, but the engine accepts braced syntax for names with spaces.
        var path = variable.VariablePath;
        var name = path.IsUnqualified ? path.UserPath : path.UserPath[(path.UserPath.IndexOf(':') + 1)..];
        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl) || !new VariablePath(name).IsUnqualified)
        {
            return null;
        }

        var text = variable.Extent.Text;
        var braced = text.StartsWith("${", StringComparison.Ordinal);
        if (braced && path.IsUnqualified)
        {
            return new(BreakpointKind.Variable, text);
        }

        return new(BreakpointKind.Variable, braced || name.StartsWith('$')
            ? "${" + name.Replace("`", "``", StringComparison.Ordinal).Replace("}", "`}", StringComparison.Ordinal) + "}"
            : name);
    }
}
