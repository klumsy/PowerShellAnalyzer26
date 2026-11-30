using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorCompletionPopupUiTests
{
    [AvaloniaFact]
    public async Task SelectedEditorCandidateShowsDetailsAndInsertsNativeTextAtTheCaret()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = 720;
        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window);
        const string prefix = "'unchanged'\n[string]::";
        const string suffix = " | Out-String";
        const string draft = prefix + "IsNullOr" + suffix;
        document.Text = draft;
        document.CaretOffset = (prefix + "IsNullOr").Length;
        editorView.FocusEditor();

        shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => shell.Window.GetVisualDescendants()
            .OfType<CompletionCandidateRow>().Any(row => row.Bounds.Width > 0));

        var list = UiTestHost.FindRequiredDescendant<CompletionList>(shell.Window);
        var row = UiTestHost.FindRequiredDescendant<CompletionCandidateRow>(list);
        Assert.Equal("Method", row.FindControl<TextBlock>("CandidateKind")!.Text);
        Assert.NotNull(row.FindControl<PathIcon>("CandidateIcon")!.Data);
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(shell.Window);
        var detailText = details.FindControl<TextBlock>("CandidateDetails")!;
        Assert.Contains("IsNullOrEmpty", detailText.Text);
        Assert.InRange(details.Bounds.Width, 1, 320);
        Assert.InRange(details.Bounds.Height, 1, 64);

        shell.Window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        Assert.Contains("IsNullOrWhiteSpace", detailText.Text);
        Assert.DoesNotContain("IsNullOrEmpty", detailText.Text);
        Assert.Equal(draft, document.Text);
        Assert.True(editorView.IsEditorFocused);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-intellisense-details.png", shell.ContentRoot)));

        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        const string insertion = "IsNullOrWhiteSpace(";
        Assert.Equal(prefix + insertion + suffix, document.Text);
        Assert.Equal((prefix + insertion).Length, editor.CaretOffset);
        Assert.False(editorView.IsCompletionWindowOpen);
        Assert.DoesNotContain(shell.Window.GetVisualDescendants(), visual => visual is CompletionCandidateDetails);
    }
}
