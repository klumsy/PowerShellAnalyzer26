using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class MethodCompletionAcceptanceUiTests
{
    [AvaloniaTheory]
    [InlineData("[string]::IsNullOr^Empty('') | Out-String # keep", "IsNullOrEmpty", "IsNullOrEmpty(",
        "[string]::IsNullOrEmpty(^'') | Out-String # keep", "editor-method-completion-opener.png")]
    [InlineData("([string]29).Sub^(1) | Out-String # keep", "Sub", "Substring(",
        "([string]29).Substring(^1) | Out-String # keep", null)]
    [InlineData("('abc').Su^ (1) | Out-String # keep", "Su", "Substring(",
        "('abc').Substring(^1) | Out-String # keep", "editor-method-completion-space-opener.png")]
    [InlineData("('abc').Su^\t(1) | Out-String # keep", "Su", "Substring(",
        "('abc').Substring(^1) | Out-String # keep", null)]
    [InlineData("[string]::IsNullOrE^ | Out-String # keep", "IsNullOrE", "IsNullOrEmpty(",
        "[string]::IsNullOrEmpty(^ | Out-String # keep", null)]
    [InlineData("[string]::IsNullOr^('') | Out-String", "IsNullOr", "IsNullOrWhiteSpace(",
        "[string]::IsNullOrWhiteSpace(^'') | Out-String", null)]
    public async Task TabAcceptsAnUnmodifiedNativeMethodRowOnBothSurfaces(
        string marked, string replacedToken, string selectedText, string expectedMarked, string? screenshot)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = 1080;
        shell.Window.Height = 780;
        var document = Assert.Single(shell.ViewModel.Documents);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        var (commandBox, popup) = GetCommandControls(shell);

        var (draft, caret) = ReadCaret(marked);
        var (expected, expectedCaret) = ReadCaret(expectedMarked);
        var sdk = await runspace.Session.CompleteAsync(draft, caret, TestContext.Current.CancellationToken);
        var selected = Assert.Single(sdk, item => item.CompletionText == selectedText);
        Assert.Equal(CompletionKind.Method, selected.Kind);
        Assert.Equal(draft.IndexOf(replacedToken, StringComparison.Ordinal), selected.ReplacementIndex);
        Assert.Equal(replacedToken.Length, selected.ReplacementLength);
        var row = sdk.ToList().IndexOf(selected);

        document.Text = draft;
        document.CaretOffset = caret;
        Assert.True(view.FocusEditor());
        RequestCompletion(shell);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal(sdk.Select(item => item.CompletionText), view.VisibleCompletionItems);
        AcceptRowThroughTab(shell, row);
        Assert.Equal(expected, document.Text);
        Assert.Equal(expectedCaret, document.CaretOffset);
        Assert.Equal(expectedCaret, editor.CaretOffset);
        Assert.False(view.IsCompletionWindowOpen);
        await UiTestHost.WaitForAsync(() => view.GetVisualDescendants().OfType<CommandSignatureCard>()
            .Any(card => card.DataContext is CommandSignatureViewModel { IsDotNetMethod: true }));
        if (screenshot is not null)
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, screenshot, shell.ContentRoot)));
        }

        Assert.True(commandBox.Focus());
        commandBox.Text = draft;
        commandBox.CaretIndex = caret;
        RequestCompletion(shell);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Assert.Equal(sdk, runspace.CommandSuggestions.Select(item => item.Item));
        AcceptRowThroughTab(shell, row);
        Assert.Equal(expected, commandBox.Text);
        Assert.Equal(expectedCaret, commandBox.CaretIndex);
        Assert.Equal(expected, runspace.CommandText);
        Assert.Equal(expectedCaret, runspace.CommandCaretIndex);
        Assert.False(popup.IsOpen);
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        await UiTestHost.WaitForAsync(() => workspace.FindControl<Popup>("CommandSignaturePopup")!.IsOpen &&
            workspace.FindControl<CommandSignatureCard>("ReplSignatureCard")!.DataContext is CommandSignatureViewModel { IsDotNetMethod: true });
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task EditingEitherSurfaceDismissesOldMethodRowsBeforeTheyCanBeAccepted()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var (commandBox, popup) = GetCommandControls(shell);
        const string revised = "'revised'";
        var (draft, caret) = ReadCaret("[string]::IsNullOrE^('')");

        document.Text = draft;
        document.CaretOffset = caret;
        Assert.True(view.FocusEditor());
        RequestCompletion(shell);
        await UiTestHost.WaitForAsync(() => view.VisibleCompletionItems.Contains("IsNullOrEmpty("));
        document.Text = revised;
        Assert.False(view.IsCompletionWindowOpen);
        AcceptRowThroughTab(shell, 0);
        Assert.Equal(revised, document.Text.Trim());

        Assert.True(commandBox.Focus());
        commandBox.Text = draft;
        commandBox.CaretIndex = caret;
        RequestCompletion(shell);
        await UiTestHost.WaitForAsync(() => popup.IsOpen &&
            runspace.CommandSuggestions.Any(item => item.CompletionText == "IsNullOrEmpty("));
        commandBox.Text = revised;
        commandBox.CaretIndex = revised.Length;
        Assert.Null(shell.ViewModel.ApplySelectedCommandSuggestion(commandBox.CaretIndex));
        Assert.False(popup.IsOpen);
        AcceptRowThroughTab(shell, 0);
        Assert.Equal(revised, commandBox.Text);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    private static (string Text, int Caret) ReadCaret(string marked)
    {
        var caret = marked.IndexOf('^');
        return (marked.Remove(caret, 1), caret);
    }

    private static (TextBox CommandBox, Popup Popup) GetCommandControls(UiShellHandle shell)
    {
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        return (workspace.FindControl<TextBox>("CommandBox")!, workspace.FindControl<Popup>("CommandSuggestionPopup")!);
    }

    private static void RequestCompletion(UiShellHandle shell) =>
        shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);

    private static void AcceptRowThroughTab(UiShellHandle shell, int row)
    {
        for (var index = 0; index < row; index++)
        {
            shell.Window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        }
        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
    }
}
