using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorArgumentListCompletionTests
{
    private const string PropertyPrefix = "Get-ChildItem | Select-Object -Property Name";
    private const string PropertySuffix = " | Out-String # keep the next stage";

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

    [AvaloniaFact]
    public async Task TypingCommaAndTabInsertsTheNextPropertyWithoutChangingThePipelineSuffix()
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
        var sdk = await runspace.Session.CompleteAsync(afterComma + PropertySuffix, afterComma.Length,
            TestContext.Current.CancellationToken);
        var expected = sdk.Select(item => item.CompletionText).ToArray();
        var fullName = Array.IndexOf(expected, "FullName");
        Assert.True(fullName >= 0);
        shell.Window.KeyTextInput(",");
        await UiTestHost.WaitForAsync(() => shell.Window.GetVisualDescendants()
            .OfType<CompletionCandidateRow>().Any(row => row.Bounds.Width > 0));
        Assert.Equal(afterComma + PropertySuffix, document.Text);
        Assert.Equal(expected, view.VisibleCompletionItems);

        for (var row = 0; row < fullName; row++)
        {
            shell.Window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        }
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-command-array-completion.png", shell.ContentRoot)));
        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Assert.Equal(afterComma + "FullName" + PropertySuffix, document.Text);
        Assert.Equal((afterComma + "FullName").Length, editor.CaretOffset);
        Assert.False(view.IsCompletionWindowOpen);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }
}
