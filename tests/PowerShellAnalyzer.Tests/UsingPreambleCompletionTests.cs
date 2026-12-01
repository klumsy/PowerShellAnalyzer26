using System.Management.Automation;
using System.Management.Automation.Runspaces;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class UsingPreambleCompletionTests
{
    [Theory]
    [InlineData("using |\nfunction Get-Thing {}", "using ", "", "assembly", true)]
    [InlineData("# header\r\n  USING na|mespace # keep\r\n42", "USING na", "namespace", "namespace", false)]
    [InlineData("using namespace System.Text\nusing |\n[StringBuilder]::new()", "using ", "", "type", true)]
    [InlineData("#requires -Version 7.7\n\tusing namespace | # keep\r\n42", "using namespace *", "", "System", true)]
    [InlineData("using namespace  |\n42", "using namespace  *", "", "System", false)]
    public async Task PreservesNativeMetadataAndProjectsOnlyTheRealSlot(
        string marked, string query, string replacement, string witness, bool automaticSpace)
    {
        var caret = marked.IndexOf('|');
        var source = marked.Remove(caret, 1);
        var start = caret;
        while (start > 0 && char.IsAsciiLetter(source[start - 1])) start--;
        Assert.Equal(automaticSpace, UsingPreambleCompletion.CheckSpaceTrigger(source, caret) == true);

        using var runspace = RunspaceFactory.CreateRunspace();
        runspace.Open();
        using var native = System.Management.Automation.PowerShell.Create();
        native.Runspace = runspace;
        CompletionItem[] before = [];
        var projected = UsingPreambleCompletion.Complete(source, caret, (probe, index) =>
        {
            Assert.Equal(query, probe);
            Assert.Equal(query.Length, index);
            return before = CompleteNative();
        });
        Assert.Contains(before, row => row.CompletionText == witness);
        Assert.Equal(before.Select(Metadata), Assert.IsType<CompletionItem[]>(projected).Select(Metadata));

        await using var session = new PowerShellSession("using-preamble-completion");
        var token = TestContext.Current.CancellationToken;
        var editor = await session.CompleteEditorAsync(source, caret, token);
        var command = await session.CompleteAsync(source, caret, token);

        // Namespace discovery is process-wide: concurrently starting Avalonia can load
        // more assemblies between queries. Check stable SDK rows and their relative order.
        var after = CompleteNative();
        var stableOrder = before.Select(Metadata).Intersect(after.Select(Metadata)).ToArray();
        var stable = stableOrder.ToHashSet();
        var observed = before.Select(Metadata).Union(after.Select(Metadata)).ToHashSet();
        foreach (var rows in new[] { editor, command })
        {
            Assert.Contains(rows, row => row.CompletionText == witness);
            Assert.Equal(stableOrder, rows.Select(Metadata).Where(stable.Contains));
            Assert.All(rows, row =>
            {
                Assert.Contains(Metadata(row), observed);
                Assert.Equal(start, row.ReplacementIndex);
                Assert.Equal(replacement.Length, row.ReplacementLength);
                Assert.Equal(replacement, source.Substring(row.ReplacementIndex, row.ReplacementLength));
                Assert.DoesNotContain('*', row.CompletionText);
            });
        }

        CompletionItem[] CompleteNative()
        {
            var result = CommandCompletion.CompleteInput(query, query.Length, options: null, native);
            return result.CompletionMatches.Select(row => new CompletionItem(row.CompletionText, row.ListItemText, row.ToolTip,
                result.ReplacementIndex, result.ReplacementLength, (CompletionKind)row.ResultType)).ToArray();
        }

        static (string, string, string, CompletionKind) Metadata(CompletionItem row) =>
            (row.CompletionText, row.ListItemText, row.ToolTip, row.Kind);
    }

    [Theory]
    [InlineData("<#\nusing |\n#>")]
    [InlineData("@'\nusing namespace |\n'@")]
    [InlineData("@\"\nusing namespace |\n\"@")]
    [InlineData("Get-Item .\nusing |")]
    [InlineData("function Get-Probe {\nusing namespace |\n}")]
    [InlineData("using | namespace System.Text")]
    [InlineData("using namespace |System.Text")]
    [InlineData("using module |")]
    [InlineData("using assembly |")]
    [InlineData("using module MissingPsaModule\nusing |")]
    [InlineData("using |\n[Namespace.Type, PsaMissingAssembly]::new()")]
    public void AdapterNeverQueriesAnOccupiedInertOrDiscoverySensitiveSlot(string marked)
    {
        var caret = marked.IndexOf('|');
        var source = marked.Remove(caret, 1);
        Assert.NotEqual(true, UsingPreambleCompletion.CheckSpaceTrigger(source, caret));
        Assert.Null(UsingPreambleCompletion.Complete(source, caret, (_, _) => throw new InvalidOperationException("Unexpected SDK query")));
    }

    [Theory]
    [InlineData("Get-Item .\nusing ")]
    [InlineData("using module MissingPsaModule\nusing ")]
    [InlineData("using namespace \n[Namespace.Type, PsaMissingAssembly]", 16)]
    public void DeclinedPreambleSpaceDoesNotTriggerTheGeneralEditorParser(string source, int caret = -1) =>
        Assert.False(EditorCompletionTrigger.IsEligible(source, caret < 0 ? source.Length : caret));
}
