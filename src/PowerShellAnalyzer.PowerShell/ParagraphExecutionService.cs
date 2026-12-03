using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed class ParagraphExecutionService : IParagraphExecutionService
{
    private static readonly HashSet<string> ContextualNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "begin", "process", "end", "clean", "dynamicparam", "param"
    };

    public Task<ParagraphResolution> ResolveAsync(string source, int caretLine, ScriptParagraphLayout? currentLayout,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => Resolve(source, caretLine, currentLayout, cancellationToken), cancellationToken);

    public Task<ScriptSelectionRange?> SelectAsync(string source, int caretLine, ScriptParagraphLayout? currentLayout,
        CancellationToken cancellationToken = default) => Task.Run<ScriptSelectionRange?>(() =>
        {
            if (string.IsNullOrWhiteSpace(source)) return null;
            if (currentLayout is null)
            {
                if (ScriptStructureSelection.Parse(source, cancellationToken, out var tokens, out var errors) is not { } script)
                    return null;
                currentLayout = ProjectLayout(script, tokens, errors);
            }
            return FindRange(source, caretLine, currentLayout, cancellationToken)?.Range;
        }, cancellationToken);

    internal static ScriptParagraphLayout ProjectLayout(ScriptBlockAst script, Token[] tokens, ParseError[] errors)
    {
        var statements = new List<ScriptLineSpan>();
        var header = script.Attributes.Select(attribute => Lines(attribute.Extent))
            .Concat(script.UsingStatements.Select(statement => Lines(statement.Extent))).ToList();
        if (script.ParamBlock is { } parameters)
        {
            var extent = Lines(parameters.Extent);
            var first = parameters.Attributes.Select(attribute => Lines(attribute.Extent).First)
                .Concat(script.Attributes.Select(attribute => Lines(attribute.Extent).First)).Append(extent.First).Min();
            header.Add(new(first, extent.Last));
            statements.Add(new(first, extent.Last));
        }
        statements.AddRange(script.UsingStatements.Select(item => Lines(item.Extent)));
        var namedBlocks = new List<ScriptLineSpan>();
        foreach (var block in new[] { script.DynamicParamBlock, script.BeginBlock, script.ProcessBlock, script.EndBlock, script.CleanBlock })
        {
            if (block is null) continue;
            if (!block.Unnamed)
            {
                namedBlocks.Add(Lines(block.Extent));
                continue;
            }
            statements.AddRange(block.Statements.Select(statement => Lines(statement.Extent)));
            if (block.Traps is { } traps) statements.AddRange(traps.Select(trap => Lines(trap.Extent)));
        }

        if (namedBlocks.Count > 0)
        {
            // Named blocks share the script's declarations and parameter scope, even across blank lines.
            statements.Add(new(header.Concat(namedBlocks).Min(span => span.First), namedBlocks.Max(span => span.Last)));
        }

        var diagnostics = ProjectDiagnostics(script, errors);
        var comments = tokens.Where(token => token.Kind == TokenKind.Comment &&
            token.Extent.EndLineNumber > token.Extent.StartLineNumber).Select(token => Lines(token.Extent)).ToArray();
        return script.EndBlock is { Unnamed: true } end && end.Statements.Any(StartsWithContextualCommand)
            ? new NativeParagraphLayout(statements.ToArray(), comments, diagnostics, script)
            : new ScriptParagraphLayout(statements.ToArray(), comments, diagnostics);

    }

    private static ScriptLineSpan Lines(IScriptExtent extent) => new(extent.StartLineNumber,
        extent.EndColumnNumber == 1 && extent.EndLineNumber > extent.StartLineNumber
            ? extent.EndLineNumber - 1 : extent.EndLineNumber);

    private static ScriptLineSpan[] ProjectDiagnostics(ScriptBlockAst script, ParseError[] errors)
    {
        var root = script.EndBlock is { Unnamed: true } block ? block.Statements : null;
        var diagnostics = root?.OfType<ErrorStatementAst>().Select(statement => Lines(statement.Extent)).ToList() ?? [];
        var recoveryBudget = 8;
        foreach (var error in errors)
        {
            var extent = error.Extent;
            if (recoveryBudget > 0 && root is not null && error is
                { ErrorId: "MissingEndParenthesisAfterStatement", IncompleteInput: true })
            {
                recoveryBudget--;
                for (var index = 1; index < root.Count; index++)
                {
                    if (root[index - 1] is not ErrorStatementAst previous || root[index] is not PipelineAst current ||
                        current.Extent.StartOffset != extent.StartOffset || extent.EndOffset > current.Extent.EndOffset ||
                        Lines(previous.Extent).Last + 1 >= current.Extent.StartLineNumber)
                    {
                        continue;
                    }

                    // The parser can underline the first token of the next independent statement for a missing ')'.
                    // Move that diagnostic only after both guarded parses prove where it belongs.
                    if (PowerShellScriptParseService.ParseGuardedEditorSource(previous.Extent.Text, out _, out var previousErrors) is not null &&
                        previousErrors.Any(issue => issue.ErrorId == error.ErrorId && issue.IncompleteInput) &&
                        PowerShellScriptParseService.ParseGuardedEditorSource(current.Extent.Text, out _, out var currentErrors) is not null &&
                        currentErrors.Length == 0)
                    {
                        extent = previous.Extent;
                    }
                    break;
                }
            }
            diagnostics.Add(ReferenceEquals(extent, error.Extent) ? new(extent.StartLineNumber, extent.EndLineNumber) : Lines(extent));
        }
        return diagnostics.ToArray();
    }

    private static bool StartsWithContextualCommand(StatementAst statement) =>
        statement.Find(node => node is CommandAst command && command.Extent.StartOffset == statement.Extent.StartOffset &&
            ContextualNames.Contains(command.CommandElements[0].Extent.Text), searchNestedScriptBlocks: false) is not null;

    private static ParagraphResolution Resolve(string source, int caretLine, ScriptParagraphLayout? layout, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(source)) return default;
        if (layout is null)
        {
            if (PowerShellScriptParseService.ParseGuardedEditorSource(source, out var tokens, out var errors) is not { } script)
            {
                return new(ParagraphResolutionKind.NeedsParse);
            }
            layout = ProjectLayout(script, tokens, errors);
        }

        if (FindRange(source, caretLine, layout, token) is not { } paragraph) return default;
        var selected = paragraph.Lines;
        bool Intersects(ScriptLineSpan span) => span.First <= selected.Last && span.Last >= selected.First;
        if (layout.Errors.Any(Intersects)) return new(ParagraphResolutionKind.Invalid);
        if (!layout.Statements.Any(Intersects)) return default;

        var (startOffset, endOffset) = paragraph.Range;
        var text = source[startOffset..endOffset];
        if (layout is not NativeParagraphLayout native)
        {
            return new(ParagraphResolutionKind.Ready, text);
        }
        bool Selected(Ast node) => node.Extent.StartOffset >= startOffset && node.Extent.EndOffset <= endOffset;
        var included = native.Script.EndBlock!.Statements.Where(Selected).ToArray();
        if (included.Length == 0 || !StartsWithContextualCommand(included[0])) return new(ParagraphResolutionKind.Ready, text);

        // The parser can reinterpret a leading ordinary command as a named script block after extraction.
        var isolated = PowerShellScriptParseService.ParseGuardedEditorSource(text, out _, out var sliceErrors);
        if (isolated is { ParamBlock: null, EndBlock.Unnamed: true } && sliceErrors.Length == 0)
        {
            return new(ParagraphResolutionKind.Ready, text);
        }

        var body = new StatementBlockAst(native.Script.Extent, included.Select(statement => (StatementAst)statement.Copy()),
            native.Script.EndBlock.Traps?.Where(Selected).Select(trap => (TrapStatementAst)trap.Copy()));
        var copied = new ScriptBlockAst(native.Script.Extent, paramBlock: null, body, isFilter: false);
        return new(ParagraphResolutionKind.Ready, text, new NativeParagraphInvocationPlan(text, copied));
    }

    private static (ScriptLineSpan Lines, ScriptSelectionRange Range)? FindRange(string source, int caretLine,
        ScriptParagraphLayout layout, CancellationToken token)
    {
        var lines = GetLines(source, token);
        var boundaries = new int[lines.Count + 1];
        foreach (var span in layout.Statements.Concat(layout.MultilineComments))
        {
            token.ThrowIfCancellationRequested();
            if (span.First >= 1 && span.Last > span.First && span.Last <= lines.Count)
            {
                // Difference counts make joining multiline syntax linear in lines plus spans.
                // The first line is already nonblank; the scope covers each following line through the last one.
                boundaries[span.First]++;
                boundaries[span.Last]--;
            }
        }

        var index = Math.Clamp(caretLine - 1, 0, lines.Count - 1);
        var first = 0;
        var last = lines.Count - 1;
        var depth = 0;
        for (var line = 0; line < lines.Count; line++)
        {
            token.ThrowIfCancellationRequested();
            depth += boundaries[line];
            var (start, end) = lines[line];
            if (depth > 0 || !source.AsSpan(start, end - start).IsWhiteSpace()) continue;
            if (line == index) return null;
            if (line < index) first = line + 1;
            else
            {
                last = line - 1;
                break;
            }
        }

        return (new(first + 1, last + 1), new(lines[first].Start, lines[last].End));
    }

    private static List<(int Start, int End)> GetLines(string source, CancellationToken token)
    {
        var lines = new List<(int, int)>();
        for (var start = 0;;)
        {
            token.ThrowIfCancellationRequested();
            var offset = source.AsSpan(start).IndexOfAny('\r', '\n');
            if (offset < 0)
            {
                lines.Add((start, source.Length));
                return lines;
            }
            var end = start + offset;
            lines.Add((start, end));
            start = end + (source[end] == '\r' && end + 1 < source.Length && source[end + 1] == '\n' ? 2 : 1);
        }
    }

    private sealed record NativeParagraphLayout(IReadOnlyList<ScriptLineSpan> Statements,
        IReadOnlyList<ScriptLineSpan> MultilineComments, IReadOnlyList<ScriptLineSpan> Errors, ScriptBlockAst Script)
        : ScriptParagraphLayout(Statements, MultilineComments, Errors);
}

internal sealed record NativeParagraphInvocationPlan(string Text, ScriptBlockAst Script) : IParagraphInvocationPlan;
