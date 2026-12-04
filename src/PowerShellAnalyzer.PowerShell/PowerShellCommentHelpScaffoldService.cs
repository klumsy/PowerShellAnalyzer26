using System.Management.Automation.Language;
using System.Text;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellCommentHelpScaffoldService : ICommentHelpScaffoldService
{
    private const string Synopsis = "Describe what this function does.";

    public Task<CommentHelpScaffold?> CreateAsync(string source, int caret, CancellationToken cancellationToken) =>
        Task.Run(() => Create(source, caret, cancellationToken), cancellationToken);

    private static CommentHelpScaffold? Create(string source, int caret, CancellationToken cancellationToken)
    {
        if ((uint)caret >= (uint)source.Length ||
            CommandSignatureContext.ParseWithoutDiscovery(source, out var tokens, out var errors) is not { } script ||
            errors.Length != 0 || tokens.Any(token => IsCommentOrStringAtCaret(token, caret)))
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var function = script.FindAll(ast => ast is FunctionDefinitionAst &&
                ast.Extent.StartOffset <= caret && caret < ast.Extent.EndOffset, searchNestedScriptBlocks: true)
            .Cast<FunctionDefinitionAst>()
            .MaxBy(ast => ast.Extent.StartOffset);
        if (function is null || !tokens.Any(token => token.Kind == TokenKind.Function &&
                token.Extent.StartOffset == function.Extent.StartOffset) || ReadHelp(script, function, tokens) is not null)
        {
            return null;
        }

        var open = Array.FindIndex(tokens, token => token.Kind == TokenKind.LCurly &&
            token.Extent.StartOffset == function.Body.Extent.StartOffset);
        if (open < 0)
        {
            return null;
        }

        var parameters = function.Parameters ?? function.Body.ParamBlock?.Parameters;
        var names = parameters?.Select(parameter => parameter.Name.VariablePath.UserPath).ToArray() ?? [];
        // Leave inline parameter help intact rather than shadowing it with generated descriptions.
        var declarationEnd = function.Body.ParamBlock?.Extent.EndOffset ?? function.Body.Extent.StartOffset;
        if (names.Length > 0 && (!ValidParameterNames(names) ||
            tokens.Any(token => token.Kind == TokenKind.Comment && token.Extent.StartOffset >= function.Extent.StartOffset &&
                token.Extent.StartOffset < declarationEnd)))
        {
            return null;
        }

        var openBrace = tokens[open];
        var following = tokens.Skip(open + 1).First(token => token.Kind != TokenKind.NewLine);
        // Moving an inline comment to the start of a line can change how PowerShell reads it.
        if (following.Kind == TokenKind.Comment && following.Extent.StartLineNumber == openBrace.Extent.EndLineNumber)
        {
            return null;
        }

        var edit = BuildScaffold(source, function, openBrace, following, names);
        cancellationToken.ThrowIfCancellationRequested();
        var edited = source.Insert(edit.Offset, edit.Text);
        if (CommandSignatureContext.ParseWithoutDiscovery(edited, out var editedTokens, out errors) is not { } editedScript ||
            errors.Length != 0 || editedScript.Find(ast => ast is FunctionDefinitionAst &&
                ast.Extent.StartOffset == function.Extent.StartOffset &&
                ast.Extent.EndOffset == function.Extent.EndOffset + edit.Text.Length, searchNestedScriptBlocks: true)
                is not FunctionDefinitionAst editedFunction ||
            ReadHelp(editedScript, editedFunction, editedTokens) is not { } help || help.Synopsis?.TrimEnd() != Synopsis ||
            names.Any(name => !help.Parameters.ContainsKey(name.ToUpperInvariant())))
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return edit;
    }

    private static CommentHelpScaffold BuildScaffold(
        string source, FunctionDefinitionAst function, Token openBrace, Token following, string[] names)
    {
        var outerIndent = LeadingIndent(function.Extent);
        var innerIndent = following.Kind != TokenKind.RCurly && following.Extent.StartLineNumber > openBrace.Extent.EndLineNumber
            ? LeadingIndent(following.Extent)
            : string.Empty;
        if (innerIndent.Length <= outerIndent.Length || !innerIndent.StartsWith(outerIndent, StringComparison.Ordinal))
        {
            innerIndent = outerIndent + (outerIndent.EndsWith('\t') ? "\t" : "    ");
        }

        var offset = openBrace.Extent.EndOffset;
        var afterBrace = source.AsSpan(offset);
        var lineEnd = afterBrace.IndexOfAny('\r', '\n');
        var newline = lineEnd < 0 ? "\n" : afterBrace[lineEnd..].StartsWith("\r\n", StringComparison.Ordinal)
            ? "\r\n" : afterBrace[lineEnd].ToString();
        var builder = new StringBuilder().Append(newline);
        var synopsisOffset = AppendHelpBlock(builder, newline, innerIndent, Synopsis, names);
        // Separate the scaffold from existing comments. Keep original code and whitespace byte-for-byte.
        builder.Append(newline);
        if (following.Kind is TokenKind.Function or TokenKind.Filter)
        {
            // One blank line still allows the next declaration to claim preceding help.
            builder.Append(newline);
        }
        if (lineEnd < 0 || !afterBrace[..lineEnd].IsWhiteSpace())
        {
            builder.Append(newline).Append(following.Kind == TokenKind.RCurly ? outerIndent : innerIndent);
        }

        return new CommentHelpScaffold(offset, builder.ToString(), synopsisOffset, Synopsis.Length);
    }

    private static int AppendHelpBlock(StringBuilder builder, string newline, string indent, string synopsis, string[] names)
    {
        builder.Append(indent).Append("<#");
        Line(".SYNOPSIS");
        Line(synopsis);
        var synopsisOffset = builder.Length - synopsis.Length;
        builder.Append(newline);
        Line(".DESCRIPTION");
        Line("Describe the behavior in more detail.");
        foreach (var name in names)
        {
            builder.Append(newline);
            Line($".PARAMETER {name}");
            Line($"Describe {name}.");
        }
        Line("#>");
        return synopsisOffset;

        void Line(string content) => builder.Append(newline).Append(indent).Append(content);
    }

    private static bool ValidParameterNames(string[] names) => names.All(name =>
        name.Length > 0 && name.All(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-'));

    private static bool IsCommentOrStringAtCaret(Token token, int caret)
    {
        if (caret < token.Extent.StartOffset || caret > token.Extent.EndOffset)
        {
            return false;
        }

        if (caret == token.Extent.EndOffset)
        {
            return token.Kind == TokenKind.Comment && token.Text[0] == '#';
        }

        return token.Kind switch
        {
            TokenKind.Comment or TokenKind.StringLiteral or TokenKind.StringExpandable or
                TokenKind.HereStringLiteral or TokenKind.HereStringExpandable => true,
            // In argument mode PowerShell represents compounds such as prefix"text" as Generic.
            TokenKind.Generic => token.Text.Any(ch => ch is '\'' or '"' or (>= '\u2018' and <= '\u201e')),
            _ => false
        };
    }

    private static CommentHelpInfo? ReadHelp(ScriptBlockAst script, FunctionDefinitionAst function, Token[] tokens) =>
        function.GetHelpContent(new Dictionary<Ast, Token[]> { [script] = tokens });

    private static string LeadingIndent(IScriptExtent extent)
    {
        var line = extent.StartScriptPosition.Line.AsSpan();
        var length = 0;
        while (length < line.Length && line[length] is ' ' or '\t')
        {
            length++;
        }

        return line[..length].ToString();
    }
}
