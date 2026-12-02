using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal sealed record NativeDebugSelectionPlan(string Source, string Path, string SelectedText, ScriptBlockAst Script) : IDebugSelectionPlan
{
    internal static IDebugSelectionPlan? Prepare(string source, string path, int start, int length, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (length <= 0 || start < 0 || length > source.Length - start || source.Length > DiskSiblingSource.MaximumBytes ||
            !System.IO.Path.IsPathFullyQualified(path) || !PowerShellScriptParseService.CanParseGuardedEditorSource(source) ||
            CommandSignatureContext.ParseWithIsolatedDynamicKeywords(source, out _, out var errors, path) is not
            {
                ParamBlock: null, BeginBlock: null, ProcessBlock: null, DynamicParamBlock: null, CleanBlock: null,
                UsingStatements.Count: 0, Attributes.Count: 0,
                EndBlock: { Unnamed: true, Traps: null or { Count: 0 } } body
            } || errors.Length != 0)
            return null;

        var end = start + length;
        var selected = new List<StatementAst>();
        foreach (var statement in body.Statements)
        {
            token.ThrowIfCancellationRequested();
            var extent = statement.Extent;
            if (extent.EndOffset <= start || extent.StartOffset >= end) continue;
            if (extent.StartOffset < start || extent.EndOffset > end) return null;
            selected.Add((StatementAst)statement.Copy());
        }
        if (selected.Count == 0 || NativeDebugSelectionBinding.CreateRange(selected[0].Extent, selected[^1].Extent) is not { } range)
            return null;

        // The compiler executes only the copied statements. Native sequence points and
        // their GetFullScript() still identify the original file and complete buffer.
        var block = new StatementBlockAst(range, selected, traps: null);
        return new NativeDebugSelectionPlan(source, path, source[start..end],
            new ScriptBlockAst(range, paramBlock: null, block, isFilter: false));
    }
}
