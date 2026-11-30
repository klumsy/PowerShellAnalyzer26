using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorArgumentListCompletionTests
{
    private const string PropertyPrefix = "Get-ChildItem | Select-Object -Property Name";
    private const string PropertySuffix = " | Out-String # keep the next stage";

    [AvaloniaTheory]
    [InlineData("seed")]
    [InlineData("'./path with spaces'")]
    public async Task FirstSpaceAfterAPositionalLiteralOffersTheNextSdkValues(string argument)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        var token = TestContext.Current.CancellationToken;
        var setup = await runspace.Session.ExecuteAsync(new ExecutionRequest("""
            function global:Invoke-PsaSecondSlot {
                param(
                    [Parameter(Position=0)][string]$Name,
                    [Parameter(Position=1)][ValidateSet('Zulu','Alpha')][string]$Mode
                )
                throw 'Do not execute the draft'
            }
            """), token);
        await foreach (var item in setup.ReadAllAsync(token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
        }

        var prefix = "Invoke-PsaSecondSlot " + argument;
        const string suffix = " | Out-Null # keep";
        var slot = prefix + " ";
        var sdk = await runspace.Session.CompleteAsync(slot + suffix, slot.Length, token);
        var expected = new[] { "Alpha", "Zulu" };
        Assert.Equal(expected, sdk.Select(item => item.CompletionText));
        Assert.All(sdk, item => Assert.Equal((CompletionKind.ParameterValue, slot.Length, 0),
            (item.Kind, item.ReplacementIndex, item.ReplacementLength)));

        document.Text = prefix + suffix;
        document.CaretOffset = prefix.Length;
        Assert.True(view.FocusEditor());
        shell.Window.KeyTextInput(" ");
        Assert.Equal(slot + suffix, document.Text);
        Assert.Equal(slot.Length, editor.CaretOffset);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal(expected, view.VisibleCompletionItems);
        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Assert.Equal(slot + "Alpha" + suffix, document.Text);
        Assert.Equal(slot.Length + "Alpha".Length, editor.CaretOffset);
        Assert.False(view.IsCompletionWindowOpen);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [Theory]
    [InlineData("Join-Path ./scripts ^", true)]
    [InlineData("Invoke-PsaSecondSlot \"some value\" ^; Get-Date", true)]
    [InlineData("Invoke-PsaSecondSlot 10 ^ # keep", true)]
    [InlineData("Invoke-PsaSecondSlot seed  ^", false)]
    [InlineData("Invoke-PsaSecondSlot seed ^Zulu", false)]
    [InlineData("Invoke-PsaSecondSlot seed ^ Zulu", false)]
    [InlineData("Invoke-PsaSecondSlot seed ^-Verbose", false)]
    [InlineData("Invoke-PsaSecondSlot seed ^# attached comment", false)]
    [InlineData("Invoke-PsaSecondSlot seed ^ <# keep #> Zulu", false)]
    [InlineData("Invoke-PsaSecondSlot seed ^ `\nZulu", false)]
    [InlineData("Invoke-PsaSecondSlot seed ^ 2> 'out.log'", false)]
    [InlineData("Invoke-PsaSecondSlot -Name seed ^", false)]
    [InlineData("Invoke-PsaSecondSlot $name ^", false)]
    [InlineData("Invoke-PsaSecondSlot $name seed ^", false)]
    [InlineData("Invoke-PsaSecondSlot \"$name\" ^", false)]
    [InlineData("Invoke-PsaSecondSlot (Get-Date) ^", false)]
    [InlineData("Invoke-PsaSecondSlot seed,other ^", false)]
    [InlineData("Invoke-PsaSecondSlot @splat seed ^", false)]
    [InlineData("Invoke-PsaSecondSlot --% seed ^", false)]
    [InlineData("& $command seed ^", false)]
    [InlineData("& 'Invoke-PsaSecondSlot' seed ^", false)]
    [InlineData("./invoke.ps1 seed ^", false)]
    [InlineData("PsaModule\\Invoke-PsaSecondSlot seed ^", false)]
    [InlineData("Invoke-PsaSecondSlot 'unfinished ^", false)]
    [InlineData("Invoke-PsaSecondSlot seed ^; function script:Invoke-PsaSecondSlot {}", false)]
    [InlineData("#requires -Modules PsaAbsentModule\nInvoke-PsaSecondSlot seed ^", false)]
    public void SpaceTriggerRequiresAnEmptySlotAfterCompletePositionalLiterals(string marked, bool expected)
    {
        var caret = marked.IndexOf('^');
        Assert.Equal(expected, EditorCompletionTrigger.IsEligible(marked.Remove(caret, 1), caret));
    }

    [Theory]
    [InlineData(PropertyPrefix + ",^" + PropertySuffix, CompletionKind.Property, "FullName")]
    [InlineData("Get-Command -CommandType Alias,^", CompletionKind.ParameterValue, "Cmdlet")]
    [InlineData("Get-Command -CommandType:Alias,^", CompletionKind.ParameterValue, "Cmdlet")]
    public async Task EmptyItemUsesPowerShellCandidateOrderAndZeroWidthInsertion(string marked,
        CompletionKind kind, string expected)
    {
        await using var session = new PowerShellSession("editor-array-argument-completion");
        var caret = marked.IndexOf('^');
        var text = marked.Remove(caret, 1);
        var cancellationToken = TestContext.Current.CancellationToken;
        var sdk = await session.CompleteAsync(text, caret, cancellationToken);
        Assert.Contains(sdk, item => item.CompletionText == expected);
        Assert.All(sdk, item =>
        {
            Assert.Equal(kind, item.Kind);
            Assert.Equal(caret, item.ReplacementIndex);
            Assert.Equal(0, item.ReplacementLength);
        });
        Assert.Equal(sdk, await session.CompleteEditorAsync(text, caret, cancellationToken));
    }

    [Theory]
    [InlineData("Invoke-PsaDraftList -Mode ^", "Alpha,Zulu", 0)]
    [InlineData("Invoke-PsaDraftList A^", "Alpha", 1)]
    public async Task PowerShellAlreadyCompletesLiteralValidateSetValuesInAnUnsavedFunctionBody(string query,
        string expected, int replacementLength)
    {
        await using var session = new PowerShellSession("native-same-body-validateset");
        var marked = """
            function Outer {
                function Invoke-PsaDraftList {
                    param([ValidateSet('Zulu','Alpha')][string]$Mode)
                    throw 'Do not run the draft'
                }
            """ + "\n    " + query + "\n}";
        var caret = marked.IndexOf('^');
        var text = marked.Remove(caret, 1);
        var cancellationToken = TestContext.Current.CancellationToken;
        var sdk = await session.CompleteAsync(text, caret, cancellationToken);
        Assert.Equal(expected.Split(','), sdk.Select(item => item.CompletionText));
        Assert.All(sdk, item =>
        {
            Assert.Equal(CompletionKind.ParameterValue, item.Kind);
            Assert.Equal(caret - replacementLength, item.ReplacementIndex);
            Assert.Equal(replacementLength, item.ReplacementLength);
        });
        Assert.Equal(sdk, await session.CompleteEditorAsync(text, caret, cancellationToken));
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task TypingACommaAndOptionalSpaceInsertsTheNextPropertyWithoutChangingThePipelineSuffix(
        bool typeSpace, bool waitForCommaPopup)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = 1080;
        shell.Window.Height = 780;
        var document = shell.ViewModel.SelectedDocument!;
        var runspace = shell.ViewModel.SelectedRunspace!;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        document.Text = PropertyPrefix + PropertySuffix;
        document.CaretOffset = PropertyPrefix.Length;
        Assert.True(view.FocusEditor());

        const string afterComma = PropertyPrefix + ",";
        var slot = typeSpace ? afterComma + " " : afterComma;
        var sdk = await runspace.Session.CompleteAsync(slot + PropertySuffix, slot.Length,
            TestContext.Current.CancellationToken);
        Assert.All(sdk, item => Assert.Equal((slot.Length, 0), (item.ReplacementIndex, item.ReplacementLength)));
        var expected = sdk.Select(item => item.CompletionText).ToArray();
        var fullName = Array.IndexOf(expected, "FullName");
        Assert.True(fullName >= 0);
        shell.Window.KeyTextInput(",");
        if (waitForCommaPopup)
        {
            await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        }
        if (typeSpace)
        {
            shell.Window.KeyTextInput(" ");
        }
        await UiTestHost.WaitForAsync(() => shell.Window.GetVisualDescendants()
            .OfType<CompletionCandidateRow>().Any(row => row.Bounds.Width > 0));
        Assert.Equal(slot + PropertySuffix, document.Text);
        Assert.Equal(slot.Length, editor.CaretOffset);
        Assert.Equal(expected, view.VisibleCompletionItems);

        for (var row = 0; row < fullName; row++)
        {
            shell.Window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        }
        var screenshot = typeSpace ? "editor-command-array-space-completion.png" : "editor-command-array-completion.png";
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, screenshot, shell.ContentRoot)));
        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Assert.Equal(slot + "FullName" + PropertySuffix, document.Text);
        Assert.Equal((slot + "FullName").Length, editor.CaretOffset);
        Assert.False(view.IsCompletionWindowOpen);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task CommaSpaceUsesFreshCustomCandidatesFromTheSelectedRunspace()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var owner = shell.ViewModel;
        var first = Assert.Single(owner.Runspaces);
        await owner.NewRunspaceCommand.ExecuteAsync(null);
        var second = Assert.IsType<RunspaceTabViewModel>(owner.SelectedRunspace);
        Assert.NotSame(first, second);
        var document = owner.SelectedDocument!;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        var cancellationToken = TestContext.Current.CancellationToken;
        const string prefix = "Find-PsaArray -Name Existing";
        const string slot = prefix + ", ";
        const string suffix = " | Out-Null # keep";

        await InstallAsync(first, "first");
        await InstallAsync(second, "second");
        foreach (var (runspace, label) in new[] { (first, "first"), (second, "second") })
        {
            owner.SelectedRunspace = runspace;
            document.Text = prefix + suffix;
            document.CaretOffset = prefix.Length;
            Assert.True(view.FocusEditor());
            var sdk = await runspace.Session.CompleteAsync(slot + suffix, slot.Length, cancellationToken);
            var expected = new[] { $"Zulu-{label}", $"Alpha-{label}" };
            Assert.Equal(expected, sdk.Select(row => row.CompletionText));
            Assert.All(sdk, row => Assert.Equal((slot.Length, 0), (row.ReplacementIndex, row.ReplacementLength)));

            shell.Window.KeyTextInput(",");
            shell.Window.KeyTextInput(" ");
            await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
            Assert.Equal(expected, view.VisibleCompletionItems);
            shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Assert.Equal(slot + expected[0] + suffix, document.Text);
            Assert.Equal(slot.Length + expected[0].Length, editor.CaretOffset);
            Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
        }

        async Task InstallAsync(RunspaceTabViewModel runspace, string label)
        {
            var setup = await runspace.Session.ExecuteAsync(new ExecutionRequest($$"""
                function global:Find-PsaArray { param([string[]]$Name) throw 'Do not execute the draft' }
                Register-ArgumentCompleter -CommandName Find-PsaArray -ParameterName Name -ScriptBlock {
                    foreach ($name in 'Zulu-{{label}}', 'Alpha-{{label}}') {
                        [System.Management.Automation.CompletionResult]::new($name, $name, 'ParameterValue', $name)
                    }
                }
                """), cancellationToken);
            await foreach (var item in setup.ReadAllAsync(cancellationToken))
            {
                Assert.IsNotType<ErrorReceivedEvent>(item);
            }
        }
    }
}
