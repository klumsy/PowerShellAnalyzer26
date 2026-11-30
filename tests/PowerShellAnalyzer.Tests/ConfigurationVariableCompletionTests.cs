using System.Management.Automation;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ConfigurationVariableCompletionTests
{
    private const string Header = "function Get-DeploymentInfo {\n    [System.IO.FileInfo]$configuration = $null\n    ";
    private const string Suffix = " | Out-Null\n}";

    [Theory]
    [InlineData("$configur", "$configur", "$configuration", CompletionKind.Variable)]
    [InlineData("$configuration.Ext", "Ext", "Extension", CompletionKind.Property)]
    [InlineData("Get-Item -", "-", "-LiteralPath", CompletionKind.ParameterName)]
    public async Task EditorPreservesTheRawSdkRowsAndSpans(string input, string replaced, string expected, CompletionKind kind)
    {
        await using var session = new PowerShellSession("configuration-variable-completion");
        using var sdk = System.Management.Automation.PowerShell.Create();
        sdk.Runspace = session.NativeRunspace;
        var caret = Header.Length + input.Length;
        var source = Header + input + Suffix;
        var raw = CommandCompletion.CompleteInput(source, caret, options: null, sdk);
        Assert.Equal(caret - replaced.Length, raw.ReplacementIndex);
        Assert.Equal(replaced.Length, raw.ReplacementLength);
        var rows = raw.CompletionMatches.Select(item => new CompletionItem(item.CompletionText, item.ListItemText,
            item.ToolTip, raw.ReplacementIndex, raw.ReplacementLength, (CompletionKind)item.ResultType)).ToArray();
        Assert.Contains(rows, item => item.CompletionText == expected && item.Kind == kind);
        if (kind == CompletionKind.ParameterName)
        {
            Assert.True(rows.Length > 1);
        }

        Assert.Equal(rows, await session.CompleteEditorAsync(source, caret, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("$configur")]
    [InlineData("$configuration.Ext")]
    [InlineData("Get-Item -LiteralP")]
    public void OrdinaryCompletionAdmitsTheAutomaticParserAndTrigger(string input)
    {
        var source = Header + input + Suffix;
        Assert.NotNull(PowerShellScriptParseService.ParseEditorCompletionTrigger(source, out _, out _));
        Assert.True(EditorCompletionTrigger.IsEligible(source, Header.Length + input.Length));
    }

    [Theory]
    [InlineData("$configuration = $null")]
    [InlineData("[System.IO.FileInfo]$CONFIGURATION = $null")]
    [InlineData("# Setup\n$label = 'team''s build'\n$configuration = \"prod\"")]
    [InlineData("Write-Output ($configuration.Extension)")]
    public void AdmitsOrdinaryLiteralVariableSpelling(string statement)
    {
        var source = "function Invoke-Deployment {\n" + statement + "\n}";
        Assert.False(CommandSignatureContext.MayDiscoverFromKeyword(source));
        Assert.Equal(EditorCompletionGuard.Route.Draft, EditorCompletionGuard.Classify(source));
    }

    [Fact]
    public void SignatureHelpUsesTheSameDiscoveryGate()
    {
        const string command = "Get-Item -Path './example'";
        var context = CommandSignatureContext.Find(Header + command + "\n}", Header.Length + command.Length, includeDraft: true);
        Assert.Equal("Get-Item", context?.InvocationName);
    }

    [Theory]
    [InlineData("configuration TestDsc { Node localhost {} }")]
    [InlineData("$configuration;configuration TestDsc { Node localhost {} }")]
    [InlineData("$configuration;using <# break #> module './do-not-load.psm1'")]
    [InlineData("$configuration;using `\n assembly './do-not-load.dll'")]
    [InlineData("`$configuration")]
    [InlineData("``$configuration")]
    [InlineData("$$configuration")]
    [InlineData("$$$configuration")]
    [InlineData("$configuration`\nName")]
    [InlineData("${configuration}")]
    [InlineData("$script:configuration")]
    [InlineData("$configuration:Path")]
    [InlineData("$configuration?")]
    [InlineData("Write-Output ' $configuration '")]
    [InlineData("Write-Output \" $configuration \"")]
    [InlineData("@'\n$configuration\n'@")]
    [InlineData("# $configuration")]
    [InlineData("<#\n$configuration\n#>")]
    [InlineData("Write-Output --% $configuration")]
    [InlineData("Write-Output plain=$configuration")]
    [InlineData("Write-Output [int]$configuration")]
    [InlineData("Write-Output $configuration]")]
    public void DiscoveryAndAmbiguityStillDeclineBeforeParsing(string statement)
    {
        var source = "function Invoke-Deployment {}\n" + statement + "\nGet-Item -Path './example'";

        // Assert the preflight first: never send a discovery fixture to the SDK as a control.
        Assert.True(CommandSignatureContext.MayDiscoverFromKeyword(source));
        Assert.Equal(EditorCompletionGuard.Route.Decline, EditorCompletionGuard.Classify(source));
        Assert.Null(PowerShellScriptParseService.ParseEditorCompletionTrigger(source, out _, out _));
        Assert.Null(CommandSignatureContext.Find(source, source.Length, includeDraft: true));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HeadlessEditorOffersAndCommitsTheMember(bool explicitRequest)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var window = shell.Window;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        const string prefix = Header + "$configuration.";
        var initial = prefix + (explicitRequest ? "Ext" : "Ex");
        document.Text = initial + Suffix;
        document.CaretOffset = initial.Length;
        Assert.True(view.FocusEditor());

        if (explicitRequest)
        {
            window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        }
        else
        {
            window.KeyTextInput("t");
        }

        await UiTestHost.WaitForAsync(() => window.GetVisualDescendants().OfType<CompletionCandidateRow>()
            .Any(row => row.Bounds.Width > 0));
        Assert.Equal(["Extension"], view.VisibleCompletionItems);
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Assert.Equal(prefix + "Extension" + Suffix, document.Text);
        Assert.Equal(prefix.Length + "Extension".Length, editor.CaretOffset);
        Assert.False(view.IsCompletionWindowOpen);
        Assert.DoesNotContain(shell.ViewModel.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
    }
}
