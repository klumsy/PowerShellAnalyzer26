using System.Management.Automation;
using System.Management.Automation.Language;
using System.Text.RegularExpressions;

namespace PowerShellAnalyzer.PowerShell;

internal sealed record CommandSignatureContext(string InvocationName, CommandAst Command, int Caret)
{
    // The public parser can inspect modules/assemblies or load DSC keywords. This is
    // intentionally conservative: it also rejects these spellings in comments/strings.
    // Using directives can separate the keywords with block comments or continuations.
    private static readonly Regex DiscoveryKeyword = new(
        @"(?:^|[^\p{L}\p{Nd}_])(?:configuration(?:$|[^\p{L}\p{Nd}_])|using(?:\s|<#[\s\S]*?#>|`(?:\r\n?|\n))+(?:module|assembly))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static CommandSignatureContext? Find(string source, int caret)
    {
        if ((uint)caret > (uint)source.Length || DiscoveryKeyword.IsMatch(source))
        {
            return null;
        }

        ScriptBlockAst script;
        Token[] tokens;
        try
        {
            script = Parser.ParseInput(source, out tokens, out _);
        }
        catch (ParseException)
        {
            return null;
        }
        if (tokens.Any(token => token.Kind == TokenKind.Comment &&
            token.Extent.StartOffset <= caret && caret <= token.Extent.EndOffset))
        {
            return null;
        }

        // An outer command's extent includes entire argument expressions, including nested
        // commands and empty space inside their script blocks. Prefer the innermost context.
        var node = script.FindAll(static node => node is CommandAst or ScriptBlockExpressionAst or
                ParenExpressionAst or SubExpressionAst or ArrayExpressionAst or ScriptBlockAst,
                searchNestedScriptBlocks: true)
            .Where(node => ContainsCaret(node, source, caret))
            .OrderByDescending(static node => node.Extent.StartOffset)
            .ThenBy(static node => node.Extent.EndOffset)
            .ThenBy(static node => node is not CommandAst)
            .FirstOrDefault();

        if (node is not CommandAst command || command.InvocationOperator == TokenKind.Dot ||
            command.CommandElements[0] is not StringConstantExpressionAst name ||
            !IsCommandName(name.Value) ||
            command.Redirections.Any(redirection => redirection.Extent.StartOffset < caret &&
                caret <= redirection.Extent.EndOffset) ||
            command.CommandElements.Skip(1).Any(element => element.Extent.StartOffset <= caret &&
                element is StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord, Value: "--%" }))
        {
            return null;
        }

        return new CommandSignatureContext(name.Value, command, caret);
    }

    public static bool IsCommandName(string name)
    {
        var separator = name.IndexOf('\\');
        if (separator < 0)
        {
            return IsSimpleName(name.AsSpan(), allowDots: false);
        }

        return IsSimpleName(name.AsSpan(0, separator), allowDots: true) &&
            IsSimpleName(name.AsSpan(separator + 1), allowDots: false);
    }

    private static bool IsSimpleName(ReadOnlySpan<char> name, bool allowDots)
    {
        if (!allowDots && (name.SequenceEqual("?") || name.SequenceEqual("%")))
        {
            return true;
        }

        if (name.IsEmpty || !(char.IsLetterOrDigit(name[0]) || name[0] == '_'))
        {
            return false;
        }

        foreach (var ch in name)
        {
            if (!(char.IsLetterOrDigit(ch) || ch is '_' or '-' || allowDots && ch == '.'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool ContainsCaret(Ast node, string source, int caret)
    {
        var extent = node.Extent;
        if (node is not CommandAst command)
        {
            return extent.StartOffset < caret && caret < extent.EndOffset;
        }

        return command.CommandElements[0].Extent.StartOffset <= caret &&
            (caret <= extent.EndOffset || IsArgumentGap(source.AsSpan(extent.EndOffset, caret - extent.EndOffset)));
    }

    private static bool IsArgumentGap(ReadOnlySpan<char> gap)
    {
        for (var i = 0; i < gap.Length; i++)
        {
            var ch = gap[i];
            if (char.IsWhiteSpace(ch) && ch is not ('\n' or '\r'))
            {
                continue;
            }

            if (ch == '`' && i + 1 < gap.Length && gap[i + 1] is '\r' or '\n')
            {
                i++;
                if (gap[i] == '\r' && i + 1 < gap.Length && gap[i + 1] == '\n')
                {
                    i++;
                }

                continue;
            }

            return false;
        }

        return true;
    }
}
