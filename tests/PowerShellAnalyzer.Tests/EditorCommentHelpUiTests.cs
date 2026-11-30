using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorCommentHelpUiTests
{
    private const string Function = "function Get-PsaCommentHelp { param([string]$Widget) }";

    [AvaloniaFact]
    public async Task TypingDotAndKeywordInAnUnclosedBlockRefreshesSuggestionsAndEscapeLeavesTheDraft()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView);
        const string before = "<#\n ";
        document.Text = before;
        document.CaretOffset = before.Length;
        editorView.FocusEditor();

        shell.Window.KeyTextInput(".");
        await UiTestHost.WaitForAsync(() => editorView.IsCompletionWindowOpen);
        Assert.Contains("SYNOPSIS", editorView.VisibleCompletionItems);
        Assert.Contains("PARAMETER", editorView.VisibleCompletionItems);
        shell.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.False(editorView.IsCompletionWindowOpen);
        Assert.Equal(before + ".", document.Text);

        foreach (var input in new[] { "s", "y", "n" })
        {
            shell.Window.KeyTextInput(input);
        }

        await UiTestHost.WaitForAsync(() => editorView.IsCompletionWindowOpen);
        Assert.Equal(["SYNOPSIS"], editorView.VisibleCompletionItems);
        Assert.Equal(before + ".syn", document.Text);
        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Assert.Equal(before + ".SYNOPSIS", document.Text);
        Assert.Equal(document.Text.Length, editor.CaretOffset);
        Assert.False(editorView.IsCompletionWindowOpen);
    }

    [AvaloniaTheory]
    [InlineData("<#\n  .", "sy", "n", "opsis", " keep this", "SYNOPSIS", Key.Enter)]
    [InlineData("<#\n  .pArAmEtEr", "", " ", "", "", " Widget", Key.Tab)]
    [InlineData("<#\n  .PARAMETER ", "W", "i", "dget", "", "Widget", Key.Enter)]
    public async Task AcceptsOnlyTheSdkSpanAndLeavesTheCaretBeforeTheSuffix(
        string before, string partial, string input, string replacedTail, string untouched, string insertion, Key key)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView);
        var suffix = untouched + "\n#>\n" + Function + "\n# Leave this line alone";
        document.Text = before + partial + replacedTail + suffix;
        document.CaretOffset = before.Length + partial.Length;
        editorView.FocusEditor();

        shell.Window.KeyTextInput(input);
        await UiTestHost.WaitForAsync(() => editorView.IsCompletionWindowOpen);
        Assert.Equal([insertion.TrimStart()], editorView.VisibleCompletionItems);
        Assert.Equal(before + partial + input + replacedTail + suffix, document.Text);

        shell.Window.KeyPress(key, RawInputModifiers.None, key == Key.Enter ? PhysicalKey.Enter : PhysicalKey.Tab, null);
        Assert.Equal(before + insertion + suffix, document.Text);
        Assert.Equal(before.Length + insertion.Length, editor.CaretOffset);
        Assert.False(editorView.IsCompletionWindowOpen);
    }

    [AvaloniaFact]
    public async Task HelpLikeTextOutsideBlockDirectivePositionsDoesNotOpenSuggestions()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        foreach (var (before, after) in new[]
        {
            ("# .sy", "\n" + Function),
            ("<#\n  Prose mentions .sy", "\n#>\n" + Function),
            ("<#\n  .SYNOPSIS\n  Some prose .sy", "\n#>\n" + Function),
            ("<#\n  .PARAMETER Widget Some prose .sy", "\n#>\n" + Function),
            ("Write-Output '<#\n .sy", "\n#>'"),
            ("Write-Output @\"\n<#\n .sy", "\n#>\n\"@"),
            ("\"$(<#\n .sy", "\n#>\n1)\"")
        })
        {
            document.Text = before + after;
            document.CaretOffset = before.Length;
            editorView.FocusEditor();
            shell.Window.KeyTextInput("n");
            await Task.Delay(250, TestContext.Current.CancellationToken);
            Assert.Equal(before + "n" + after, document.Text);
            Assert.False(editorView.IsCompletionWindowOpen, $"Opened after typing in '{before}|{after}'.");
        }
    }
}
