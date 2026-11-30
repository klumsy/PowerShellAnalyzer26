using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class ArrayValueCompletionBoundary
{
    private const int MaximumSourceChars = 32_768;

    public static void MarkOccupiedInsertions(string source, int caret, CompletionItem[] rows, CancellationToken cancellationToken)
    {
        if (source.Length > MaximumSourceChars || caret <= 0 || caret >= source.Length ||
            !source.AsSpan(0, caret).TrimEnd().EndsWith(",") || !rows.Any(WouldJoinAtCaret))
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (PowerShellScriptParseService.ParseGuardedEditorSource(source, out _, out var errors) is not { } script ||
            errors.Length != 0 ||
            script.Find(node => node is ArrayLiteralAst { Parent: CommandAst or CommandParameterAst { Parent: CommandAst } } array &&
                array.Elements.Skip(1).Any(value => value.Extent.StartOffset == caret), searchNestedScriptBlocks: true) is null)
        {
            return;
        }

        // PowerShell treats the beginning of an existing item as an empty
        // slot, so its zero-width insert would concatenate the two values.
        cancellationToken.ThrowIfCancellationRequested();
        for (var i = 0; i < rows.Length; i++)
        {
            if (WouldJoinAtCaret(rows[i]))
            {
                rows[i] = rows[i] with { JoinsExistingArrayValue = true };
            }
        }

        bool WouldJoinAtCaret(CompletionItem row) =>
            row.ReplacementIndex == caret && row.ReplacementLength == 0 &&
            row.Kind is CompletionKind.ParameterValue or CompletionKind.Property &&
            !row.CompletionText.AsSpan().TrimEnd().EndsWith(",");
    }
}
