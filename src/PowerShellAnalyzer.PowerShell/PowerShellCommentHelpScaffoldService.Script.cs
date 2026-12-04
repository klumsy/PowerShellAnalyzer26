using System.Management.Automation.Language;
using System.Text;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellCommentHelpScaffoldService
{
    private const string ScriptSynopsis = "Describe what this script does.";

    public Task<CommentHelpScaffold?> CreateScriptAsync(string source, CancellationToken cancellationToken) =>
        Task.Run(() => CreateScript(source, cancellationToken), cancellationToken);

    private static CommentHelpScaffold? CreateScript(string source, CancellationToken token)
    {
        if (source.Length > DiskSiblingSource.MaximumBytes ||
            ParseScriptForHelp(source, token) is not { } draft ||
            draft.Tokens.Any(item => item.Kind == TokenKind.Comment &&
                item.Text.StartsWith("# SIG # Begin signature block", StringComparison.OrdinalIgnoreCase)) ||
            ReadScriptHelp(draft.Script) is not null)
            return null;

        var names = draft.Script.ParamBlock?.Parameters.Select(parameter => parameter.Name.VariablePath.UserPath).ToArray() ?? [];
        if (!ValidParameterNames(names) ||
            names.Length != 0 && draft.Script.ParamBlock is { } parameters &&
            draft.Tokens.Any(item => item.Kind == TokenKind.Comment &&
                item.Extent.StartOffset >= parameters.Extent.StartOffset &&
                item.Extent.EndOffset <= parameters.Extent.EndOffset))
            return null;

        var lineEnd = source.AsSpan().IndexOfAny('\r', '\n');
        var newline = lineEnd < 0 ? "\n" : source.AsSpan(lineEnd).StartsWith("\r\n", StringComparison.Ordinal)
            ? "\r\n" : source[lineEnd].ToString();
        var shebang = source.StartsWith("#!", StringComparison.Ordinal);
        var offset = !shebang ? 0 : lineEnd < 0 ? source.Length : lineEnd + newline.Length;
        var builder = new StringBuilder();
        if (shebang)
            builder.Append(newline).Append(lineEnd < 0 ? newline : string.Empty);
        var synopsisOffset = AppendHelpBlock(builder, newline, string.Empty, ScriptSynopsis, names);

        // Two blank lines keep a first function from claiming the script's help.
        builder.Append(newline).Append(newline).Append(newline);
        var edit = new CommentHelpScaffold(offset, builder.ToString(), synopsisOffset, ScriptSynopsis.Length);
        token.ThrowIfCancellationRequested();
        return ParseScriptForHelp(source.Insert(offset, edit.Text), token) is { } edited &&
            ReadScriptHelp(edited.Script) is { } help && help.Synopsis?.TrimEnd() == ScriptSynopsis &&
            names.All(name => help.Parameters.ContainsKey(name.ToUpperInvariant())) ? edit : null;
    }

    private static (ScriptBlockAst Script, Token[] Tokens)? ParseScriptForHelp(string source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (PowerShellScriptParseService.ParseGuardedEditorSource(source, out var tokens, out var errors) is { } script)
            return errors.Length == 0 ? (script, tokens) : null;

        // Keep recognized module/assembly and requirement directives inert while asking the SDK about help.
        return SyntaxOnlyDependencyPreamble.ReadSyntaxOnly(source, token) is { Errors.Length: 0 } scan
            ? (scan.Script, scan.Tokens) : null;
    }

    private static CommentHelpInfo? ReadScriptHelp(ScriptBlockAst script) =>
        CommandSignatureContext.WithIsolatedDynamicKeywords(script.GetHelpContent);
}
