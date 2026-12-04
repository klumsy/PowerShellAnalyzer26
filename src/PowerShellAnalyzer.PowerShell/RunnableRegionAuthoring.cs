using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class RunnableRegionAuthoring
{
    private const int SourceLimit = 512 * 1024;

    internal static RunnableRegionAnalysis Plan(string source, ScriptSelectionRange selection, CancellationToken token)
    {
        if (selection.Start < 0 || selection.End <= selection.Start || selection.End > source.Length)
            return new(RunnableRegionStatus.InvalidSelection);
        if (source.Length > SourceLimit ||
            PowerShellScriptParseService.ParsePassiveEditorText(source, out var tokens, out var errors) is not { } script)
            return new(RunnableRegionStatus.UnsupportedSource);
        token.ThrowIfCancellationRequested();
        if (errors.Length > 0) return new(RunnableRegionStatus.InvalidSyntax);

        var left = selection.Start;
        if (left > 0 && source[left - 1] == '\r' && source[left] == '\n') left--;
        var start = source.AsSpan(0, left).LastIndexOfAny('\r', '\n') + 1;
        var end = selection.End;
        if (source[end - 1] is not ('\r' or '\n'))
        {
            var lineBreak = source.AsSpan(end).IndexOfAny('\r', '\n');
            end = lineBreak < 0 ? source.Length : end + lineBreak + 1;
        }
        if (source[end - 1] == '\r' && end < source.Length && source[end] == '\n') end++;

        if (script.EndBlock is not { Unnamed: true } body ||
            Overlaps(script.ParamBlock?.Extent, start, end) || script.UsingStatements.Any(s => Overlaps(s.Extent, start, end)))
            return new(RunnableRegionStatus.InvalidSelection);
        var statements = body.Statements.Where(s => Overlaps(s.Extent, start, end)).ToArray();
        if (statements.Length == 0 || statements.Any(s => s.Extent.StartOffset < start || s.Extent.EndOffset > end))
            return new(RunnableRegionStatus.InvalidSelection);

        var used = new SortedSet<int>();
        var depth = 0;
        foreach (var item in tokens)
        {
            token.ThrowIfCancellationRequested();
            var extent = item.Extent;
            if (extent.StartOffset < start && extent.EndOffset > start ||
                extent.StartOffset < end && extent.EndOffset > end ||
                item.Kind == TokenKind.LineContinuation && (extent.EndOffset == start || extent.EndOffset == end))
                return new(RunnableRegionStatus.InvalidSelection);
            if (!PowerShellScriptParseService.TryReadRegionDirective(source, item, out var opens, out var name)) continue;
            if (opens && name.Length >= 2 && name[0] == '@' && name[1] is >= '1' and <= '9' &&
                (name.Length == 2 || char.IsWhiteSpace(name[2]))) used.Add(name[1] - '0');
            if (extent.StartOffset < start || extent.StartOffset >= end) continue;
            depth += opens ? 1 : -1;
            if (depth < 0) return new(RunnableRegionStatus.InvalidSelection);
        }
        if (depth != 0) return new(RunnableRegionStatus.InvalidSelection);
        if (used.Count == 9) return new(RunnableRegionStatus.NoFreeKeys);

        // Confirm the selected statements still parse as the same script when invoked independently.
        var selected = source[start..end];
        if (PowerShellScriptParseService.ParsePassiveEditorText(selected, out _, out var fragmentErrors) is not
            { EndBlock: { Unnamed: true } fragment } || fragmentErrors.Length != 0 || statements.Length != fragment.Statements.Count ||
            body.Traps?.Any(t => Overlaps(t.Extent, start, end)) == true ||
            statements.Where((statement, i) => statement.GetType() != fragment.Statements[i].GetType() ||
                statement.Extent.Text != fragment.Statements[i].Extent.Text).Any())
            return new(RunnableRegionStatus.InvalidSelection);

        var indentLength = 0;
        while (indentLength < selected.Length && selected[indentLength] is ' ' or '\t') indentLength++;
        var lineEnding = selected.AsSpan().IndexOfAny('\r', '\n');
        var newline = lineEnding < 0 ? NearbyNewline(source, start) :
            selected[lineEnding] == '\n' ? "\n" : selected.AsSpan(lineEnding).StartsWith("\r\n", StringComparison.Ordinal) ? "\r\n" : "\r";
        var endsWithNewline = selected[^1] is '\r' or '\n';
        var lastLine = LineNumber(selected) - (endsWithNewline ? 1 : 0);
        var firstLine = LineNumber(source.AsSpan(0, start));
        return new(RunnableRegionStatus.Ready, new(start, end, firstLine, firstLine + lastLine - 1, selected[..indentLength], newline,
            endsWithNewline, [.. used]));
    }

    internal static bool Verify(string source, RunnableRegionEdit edit, CancellationToken token)
    {
        if (edit.Start < 0 || edit.Start >= edit.End || edit.End > source.Length || source.Length > SourceLimit) return false;
        var candidate = source.Insert(edit.End, edit.Closing).Insert(edit.Start, edit.Opening);
        if (PowerShellScriptParseService.ParsePassiveEditorText(candidate, out var tokens, out var errors) is null ||
            errors.Length != 0) return false;
        var marker = $"#region @{edit.Key}";
        return PowerShellScriptParseService.FindFolds(candidate, tokens, token).Any(fold =>
            fold.Kind == ScriptFoldKind.Region && fold.StartOffset == edit.Start + edit.Opening.IndexOf('#') &&
            fold.EndOffset == edit.End + edit.Opening.Length + edit.Closing.TrimEnd('\r', '\n').Length &&
            (fold.Title == marker || fold.Title.StartsWith(marker + " ", StringComparison.Ordinal)));
    }

    private static bool Overlaps(IScriptExtent? extent, int start, int end) =>
        extent is not null && extent.StartOffset < end && extent.EndOffset > start;

    private static string NearbyNewline(string source, int start) =>
        start == 0 ? "\n" : source[start - 1] == '\r' ? "\r" :
            start >= 2 && source[start - 2] == '\r' ? "\r\n" : "\n";

    private static int LineNumber(ReadOnlySpan<char> preceding)
    {
        var number = 1;
        for (var i = 0; i < preceding.Length; i++)
            if (preceding[i] == '\n' || preceding[i] == '\r' && (i + 1 == preceding.Length || preceding[i + 1] != '\n')) number++;
        return number;
    }
}
