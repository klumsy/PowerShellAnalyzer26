using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorCompletionBackspaceUiTests
{
    [AvaloniaFact]
    public async Task BackspaceBroadensTheSdkListAndCommitsWithoutTouchingTheFollowingParameter()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        const string prefix = "Get-Command -CommandType ";
        const string suffix = " -Name Get-Item # keep";
        editor.Text = prefix + "Ali" + suffix;
        editor.CaretOffset = prefix.Length + 3;
        Assert.True(view.FocusEditor());
        Complete();
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen && view.VisibleCompletionItems is ["Alias"]);
        Assert.Equal(prefix.Length + 3, editor.CaretOffset);
        window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen && view.VisibleCompletionItems is ["Alias", "All"]);
        Assert.Equal(prefix + "Al" + suffix, editor.Text);
        Assert.Equal(prefix.Length + 2, editor.CaretOffset);
        Assert.True(view.IsEditorFocused);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "editor-completion-backspace-700.png", shell.ContentRoot)));

        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Assert.Equal(prefix + "All" + suffix, editor.Text);
        Assert.Equal(prefix.Length + 3, editor.CaretOffset);
        Assert.False(view.IsCompletionWindowOpen);

        editor.Text = prefix + "Ali" + suffix;
        editor.CaretOffset = prefix.Length + 3;
        Complete();
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
        Assert.Equal(prefix + "Al" + suffix, editor.Text);
        await Task.Delay(250, TestContext.Current.CancellationToken);
        Assert.False(view.IsCompletionWindowOpen);

        void Complete() => window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
    }

    [AvaloniaFact]
    public async Task ConsecutiveBackspacesUseOnlyTheLatestPrefixAndCaret()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window);
        const string prefix = "Get-Command -CommandType ";
        const string suffix = " -Name Get-Item # keep";
        var expected = await Assert.Single(shell.ViewModel.Runspaces).Session.CompleteAsync(prefix + "A" + suffix,
            prefix.Length + 1, TestContext.Current.CancellationToken);
        Assert.Contains(expected, row => row.CompletionText == "Application");
        editor.Text = prefix + "Ali" + suffix;
        editor.CaretOffset = prefix.Length + 3;
        Assert.True(view.FocusEditor());
        window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen && view.VisibleCompletionItems is ["Alias"]);

        window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
        window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen &&
            view.VisibleCompletionItems.SequenceEqual(expected.Select(row => row.CompletionText)));
        Assert.Equal(prefix + "A" + suffix, editor.Text);
        Assert.Equal(prefix.Length + 1, editor.CaretOffset);
        window.KeyPress(Key.End, RawInputModifiers.None, PhysicalKey.End, null);
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Assert.Equal(prefix + expected[^1].CompletionText + suffix, editor.Text);
    }
}
