using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorQuotedArgumentCompletionUiTests
{
    [AvaloniaTheory]
    [InlineData("Get-Command -CommandType ", "'", "")]
    [InlineData("Get-Command -CommandType ", "\"", "")]
    [InlineData("Get-Command -CommandType ", "'", "' -Name Get-Item | Out-String # keep")]
    [InlineData("Get-Command -CommandType:", "\"", "\" -Name Get-Item | Out-String # keep")]
    public async Task OpeningAnEmptyQuotedArgumentOffersExactNativeValues(string prefix, string quote, string suffix)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var draft = prefix + quote + suffix;
        var caret = prefix.Length + 1;
        var native = await runspace.Session.CompleteAsync(draft, caret, TestContext.Current.CancellationToken);
        Assert.True(native.Count > 2);
        Assert.All(native, item => Assert.Equal((prefix.Length, suffix.Length == 0 ? 1 : 2),
            (item.ReplacementIndex, item.ReplacementLength)));
        Assert.Equal(quote + "All" + quote, native[1].CompletionText);

        editor.Text = prefix + suffix;
        editor.CaretOffset = prefix.Length;
        Assert.True(view.FocusEditor());
        window.KeyTextInput(quote);
        Assert.Equal(draft, editor.Text);
        Assert.Equal(caret, editor.CaretOffset);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal(native.Select(row => row.CompletionText), view.VisibleCompletionItems);
        Assert.True(view.IsEditorFocused);
        if (suffix.Length > 0 && quote == "'")
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "editor-empty-quoted-argument-700.png", shell.ContentRoot)));
        }

        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        var remainder = suffix.Length == 0 ? suffix : suffix[1..];
        Assert.Equal(prefix + quote + "All" + quote + remainder, editor.Text);
        Assert.Equal(prefix.Length + 5, editor.CaretOffset);
        Assert.False(view.IsCompletionWindowOpen);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }
}
