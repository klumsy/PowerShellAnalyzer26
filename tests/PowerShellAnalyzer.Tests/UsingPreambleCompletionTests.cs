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
        var nativeRows = CommandCompletion.CompleteInput(query, query.Length, options: null, native).CompletionMatches;
        Assert.Contains(nativeRows, row => row.CompletionText == witness);

        await using var session = new PowerShellSession("using-preamble-completion");
        var token = TestContext.Current.CancellationToken;
        var editor = await session.CompleteEditorAsync(source, caret, token);
        Assert.Equal(editor, await session.CompleteAsync(source, caret, token));
        Assert.Equal(nativeRows.Select(row => (row.CompletionText, row.ListItemText, row.ToolTip, (CompletionKind)row.ResultType)),
            editor.Select(row => (row.CompletionText, row.ListItemText, row.ToolTip, row.Kind)));
        Assert.All(editor, row =>
        {
            Assert.Equal(start, row.ReplacementIndex);
            Assert.Equal(replacement.Length, row.ReplacementLength);
            Assert.Equal(replacement, source.Substring(row.ReplacementIndex, row.ReplacementLength));
            Assert.DoesNotContain('*', row.CompletionText);
        });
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
