using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed class ParagraphExecutionService : IParagraphExecutionService
{
    public Task<ParagraphResolution> ResolveAsync(string source, int caretLine, ScriptParagraphLayout? currentLayout,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => Resolve(source, caretLine, currentLayout, cancellationToken), cancellationToken);

    internal static ScriptParagraphLayout ProjectLayout(ScriptBlockAst script, Token[] tokens, ParseError[] errors)
    {
        var statements = new List<ScriptLineSpan>();
        if (script.ParamBlock is { } parameters) statements.Add(Lines(parameters.Extent));
        statements.AddRange(script.UsingStatements.Select(item => Lines(item.Extent)));
        foreach (var block in new[] { script.DynamicParamBlock, script.BeginBlock, script.ProcessBlock, script.EndBlock, script.CleanBlock })
        {
            if (block is null) continue;
            if (!block.Unnamed)
            {
                statements.Add(Lines(block.Extent));
                continue;
            }
            statements.AddRange(block.Statements.Select(statement => Lines(statement.Extent)));
            if (block.Traps is { } traps) statements.AddRange(traps.Select(trap => Lines(trap.Extent)));
        }

        return new(statements.ToArray(), tokens.Where(token => token.Kind == TokenKind.Comment &&
                token.Extent.EndLineNumber > token.Extent.StartLineNumber).Select(token => Lines(token.Extent)).ToArray(),
            errors.Select(error => new ScriptLineSpan(error.Extent.StartLineNumber, error.Extent.EndLineNumber)).ToArray());

        static ScriptLineSpan Lines(IScriptExtent extent) => new(extent.StartLineNumber,
            extent.EndColumnNumber == 1 && extent.EndLineNumber > extent.StartLineNumber
                ? extent.EndLineNumber - 1 : extent.EndLineNumber);
    }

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
            if (line == index) return default;
            if (line < index) first = line + 1;
            else
            {
                last = line - 1;
                break;
            }
        }

        var selected = new ScriptLineSpan(first + 1, last + 1);
        bool Intersects(ScriptLineSpan span) => span.First <= selected.Last && span.Last >= selected.First;
        if (layout.Errors.Any(Intersects)) return new(ParagraphResolutionKind.Invalid);
        return layout.Statements.Any(Intersects)
            ? new(ParagraphResolutionKind.Ready, source[lines[first].Start..lines[last].End]) : default;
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
}
