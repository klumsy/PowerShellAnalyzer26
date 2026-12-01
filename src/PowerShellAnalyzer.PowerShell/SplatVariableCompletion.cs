using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class SplatVariableCompletion
{
    internal static bool OpensSlot(string source, int caret)
    {
        if (caret < 2 || caret > source.Length || source[caret - 1] != '@' || source[caret - 2] is not (' ' or '\t') ||
            caret < source.Length && source[caret] is not (' ' or '\t' or '\r' or '\n' or '|' or ';' or ')' or '}'))
        {
            return false;
        }

        const string placeholder = "PsaSplatCursor";
        var probe = source.Insert(caret, placeholder);
        return PowerShellScriptParseService.ParseGuardedEditorSource(probe, out _, out _) is { } script &&
            script.Find(node => node is VariableExpressionAst { Splatted: true } variable &&
                variable.Extent.StartOffset == caret - 1 && variable.Extent.EndOffset == caret + placeholder.Length &&
                IsCommandArgument(variable), searchNestedScriptBlocks: true) is not null;
    }

    internal static bool IsCommandArgument(VariableExpressionAst variable) => variable.Parent is CommandAst command &&
        command.CommandElements.Count > 1 && command.CommandElements.Skip(1).Any(element => ReferenceEquals(element, variable));

    internal static CompletionItem[]? Complete(string source, int caret, Func<string, int, IReadOnlyList<CompletionItem>> complete,
        CancellationToken cancellationToken)
    {
        if (!OpensSlot(source, caret))
        {
            return null;
        }

        // The SDK understands an empty ordinary variable, not a lone splat sigil. Both occupy the same span.
        var probe = string.Concat(source.AsSpan(0, caret - 1), "$", source.AsSpan(caret));
        cancellationToken.ThrowIfCancellationRequested();
        var rows = CommandSignatureContext.WithIsolatedDynamicKeywords(() => complete(probe, caret));
        var matches = new List<CompletionItem>(rows.Count);
        foreach (var item in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.Kind != CompletionKind.Variable || item.ReplacementIndex != caret - 1 || item.ReplacementLength != 1 ||
                item.CompletionText is not ['$', _, ..] || !IsSimpleName(item.CompletionText.AsSpan(1)))
            {
                continue;
            }

            matches.Add(item with { CompletionText = "@" + item.CompletionText[1..] });
        }
        return matches.ToArray();
    }

    internal static bool IsSimpleName(ReadOnlySpan<char> name)
    {
        foreach (var character in name)
        {
            if (!IsNameCharacter(character))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsNameCharacter(char c) => char.IsLetterOrDigit(c) || c == '_';
}
