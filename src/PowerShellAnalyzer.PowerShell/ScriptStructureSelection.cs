using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class ScriptStructureSelection
{
    internal static ScriptBlockAst? Parse(string source, CancellationToken token, out Token[] tokens, out ParseError[] errors)
    {
        token.ThrowIfCancellationRequested();
        tokens = [];
        errors = [];
        if (source.Length > DiskSiblingSource.MaximumBytes) return null;
        if (PowerShellScriptParseService.ParsePassiveEditorText(source, out tokens, out errors) is { } script) return script;
        if (SyntaxOnlyDependencyPreamble.ReadSyntaxOnly(source, token) is not { } scan) return null;
        tokens = scan.Tokens;
        errors = scan.Errors;
        return scan.Script;
    }

    internal static IReadOnlyList<ScriptSelectionRange> Expand(string source, ScriptSelectionRange seed, CancellationToken token)
    {
        if (seed.Start < 0 || seed.End < seed.Start || seed.End > source.Length ||
            Parse(source, token, out var tokens, out var errors) is not { } script) return [];

        var candidates = new HashSet<ScriptSelectionRange>();
        // At the end of a token, favor that token unless another one starts at the caret.
        var probe = seed.Start;
        if (seed.Length == 0 && probe > 0 && !char.IsWhiteSpace(source[probe - 1]) &&
            (probe == source.Length || char.IsWhiteSpace(source[probe]))) probe--;
        if (probe == source.Length) probe--;
        var regions = PowerShellScriptParseService.FindFolds(source, tokens, token)
            .Where(fold => fold.Kind == ScriptFoldKind.Region)
            .Select(fold => new ScriptSelectionRange(fold.StartOffset, fold.EndOffset))
            .Where(range => range.Contains(seed) && (seed.Length != 0 || probe >= range.Start && probe < range.End))
            .ToArray();

        foreach (var part in tokens)
        {
            if (part.Kind is not (TokenKind.NewLine or TokenKind.LineContinuation or TokenKind.EndOfInput))
                Add(part.Extent.StartOffset, part.Extent.EndOffset);
        }

        // Returning false from FindAll's predicate still visits children, including nested scripts.
        foreach (var node in script.FindAll(node =>
        {
            token.ThrowIfCancellationRequested();
            return node is not (ErrorStatementAst or ErrorExpressionAst);
        }, searchNestedScriptBlocks: true))
        {
            Add(node.Extent.StartOffset, node.Extent.EndOffset);
        }

        foreach (var region in regions) Add(region.Start, region.End, structural: false);

        Add(0, source.Length, structural: false);
        var result = new List<ScriptSelectionRange>();
        var current = seed;
        foreach (var candidate in candidates.OrderBy(range => range.Length).ThenByDescending(range => range.Start))
        {
            if (!candidate.Contains(current) || candidate.Length <= current.Length) continue;
            result.Add(candidate);
            current = candidate;
        }
        return result;

        void Add(int start, int end, bool structural = true)
        {
            token.ThrowIfCancellationRequested();
            if (start < 0 || end > source.Length || start > seed.Start || end < seed.End || start >= end ||
                seed.Length == 0 && (probe < start || probe >= end) || source.AsSpan(start, end - start).IsWhiteSpace()) return;

            var range = new ScriptSelectionRange(start, end);
            // A scope that crosses an explicit region would jump over it instead of expanding into it.
            if (structural && regions.Any(region => !region.Contains(range) && !range.Contains(region))) return;
            // Recovered nodes can reach the next independent statement or EOF. Don't present them as valid syntax.
            if (structural && errors.Any(error => error.ErrorId != "TypeNotFound" && error.Extent.StartOffset < end &&
                    (error.Extent.EndOffset > start || error.Extent.EndOffset == start && error.Extent.StartOffset == start))) return;
            candidates.Add(range);
        }
    }
}
