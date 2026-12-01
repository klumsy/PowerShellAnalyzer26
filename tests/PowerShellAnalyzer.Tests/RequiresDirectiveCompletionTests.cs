using System.Management.Automation;
using System.Management.Automation.Runspaces;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class RequiresDirectiveCompletionTests
{
    [Theory]
    [InlineData("#requires -|", "Modules,PSEdition,RunAsAdministrator,Version", "", true)]
    [InlineData("# header\r\n  #REQUIRES -P|SEdition Core\r\nfunction Get-Probe { }", "PSEdition", "PSEdition", true)]
    [InlineData("#requires -PSEdition C|ore -Version 7.7\n'leave me'", "Core", "Core", true)]
    [InlineData("#requires -PSEdition |", "Core,Desktop", "", true)]
    [InlineData("#requires -PSEdition |Core", "Core,Desktop", "Core", false)]
    [InlineData("#requires -PSEdition | -Version 7.7", "Core,Desktop", "", true)]
    [InlineData("#requires -PSEdition C|ore # minimum supported edition", "Core", "Core", true)]
    [InlineData("#requires -| -Version 7.7", "Modules,PSEdition,RunAsAdministrator", "", true)]
    [InlineData("#requires -Version 7.7 -PSE|dition", "PSEdition", "PSEdition", true)]
    [InlineData("#requires -PSEdition De|sktop\r# next", "Desktop", "Desktop", true)]
    public async Task PreservesNativeMetadataAndOrderButReplacesOnlyTheWholeWord(string marked, string expected, string word, bool passive)
    {
        var caret = marked.IndexOf('|');
        var source = marked.Remove(caret, 1);
        var start = caret;
        while (start > 0 && char.IsAsciiLetter(source[start - 1]))
        {
            start--;
        }
        var directive = source.IndexOf("#requires", StringComparison.OrdinalIgnoreCase);
        var prefix = source[directive..caret];
        using var nativeRunspace = RunspaceFactory.CreateRunspace();
        nativeRunspace.Open();
        using var nativePowerShell = System.Management.Automation.PowerShell.Create();
        nativePowerShell.Runspace = nativeRunspace;
        var native = CommandCompletion.CompleteInput(prefix, prefix.Length, options: null, nativePowerShell);
        var labels = expected.Split(',');
        var expectedNative = native.CompletionMatches.Where(row => labels.Contains(row.CompletionText)).ToArray();
        Assert.Equal(labels, expectedNative.Select(row => row.CompletionText));
        Assert.Equal(passive, EditorCompletionTrigger.IsEligible(source, caret));

        await using var session = new PowerShellSession("requires-directive-probe");
        var token = TestContext.Current.CancellationToken;
        var editor = await session.CompleteEditorAsync(source, caret, token);
        Assert.Equal(editor, await session.CompleteAsync(source, caret, token));
        Assert.Equal(labels, editor.Select(row => row.CompletionText));
        Assert.Equal(expectedNative.Select(row => ((CompletionKind)row.ResultType, row.ListItemText, row.ToolTip)),
            editor.Select(row => (row.Kind, row.ListItemText, row.ToolTip)));
        foreach (var row in editor)
        {
            Assert.Equal(start, row.ReplacementIndex);
            Assert.Equal(word.Length, row.ReplacementLength);
            Assert.Equal(word, source.Substring(start, row.ReplacementLength));
        }
    }

    [Theory]
    [InlineData("<#\n#requires -P|\n#>")]
    [InlineData("@'\n#requires -P|\n'@")]
    [InlineData("@\"\n#requires -P|\n\"@")]
    [InlineData("Write-Output ok #requires -P|")]
    [InlineData("##requires -P|")]
    [InlineData("#requires -Modules Psa|Probe")]
    [InlineData("#requires -Modules PsaProbe -P|")]
    [InlineData("#requires -PSEdition C|ore! \n")]
    [InlineData("#requires -Version 7.7 # -P|")]
    [InlineData("#requires -P|SEdition $(Write-Output 'not code')")]
    [InlineData("#requires -P|\nusing module MissingPsaModule")]
    public void DoesNotUseTheDirectiveAdapterOnInertOrUnprovedSource(string marked)
    {
        var caret = marked.IndexOf('|');
        var source = marked.Remove(caret, 1);
        Assert.NotEqual(true, RequiresDirectiveCompletion.CheckTrigger(source, caret));
        Assert.False(EditorCompletionTrigger.IsEligible(source, caret));
        Assert.Null(RequiresDirectiveCompletion.Complete(source, caret, (_, _) => throw new InvalidOperationException("Unexpected SDK query")));
    }
}
