using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.PowerShell;

internal static class InvocationOperatorCompletion
{
    public static void MarkVerifiedTargets(string source, CompletionItem[] candidates, CancellationToken cancellationToken)
    {
        if (candidates.FirstOrDefault(CompletionInsertion.HasQuotedProviderCallPrefix) is not { } candidate ||
            candidate.ReplacementIndex <= 0 || candidate.ReplacementIndex >= source.Length ||
            candidate.ReplacementLength <= 0 || candidate.ReplacementLength > source.Length - candidate.ReplacementIndex)
        {
            return;
        }

        var start = candidate.ReplacementIndex;
        var end = start + candidate.ReplacementLength;
        var operatorOffset = source.AsSpan(0, start).TrimEnd().Length - 1;
        if (operatorOffset < 0 || source[operatorOffset] is not ('&' or '.'))
        {
            return;
        }

        // Don't infer an operator from punctuation alone, and don't add a
        // parser pass for input that could require module or assembly discovery.
        cancellationToken.ThrowIfCancellationRequested();
        if (PowerShellScriptParseService.ParseGuardedEditorSource(source, out _, out var errors) is not { } script ||
            errors.Length != 0 ||
            script.Find(node => node is CommandAst { InvocationOperator: TokenKind.Ampersand or TokenKind.Dot } command &&
                command.Extent.StartOffset == operatorOffset &&
                command.CommandElements[0] is StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } target &&
                target.Extent.StartOffset == start && target.Extent.EndOffset == end,
                searchNestedScriptBlocks: true) is null)
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        for (var i = 0; i < candidates.Length; i++)
        {
            var item = candidates[i];
            if (item.ReplacementIndex == start && item.ReplacementLength == candidate.ReplacementLength &&
                CompletionInsertion.HasQuotedProviderCallPrefix(item))
            {
                candidates[i] = item with { ReuseExistingInvocationOperator = true };
            }
        }
    }
}
