using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class DraftClrEventCompletionUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DraftEventCanBeSelectedAndInsertedWithoutTouchingTheSuffix(bool automatic)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        window.Width = 960;
        window.Height = 720;
        var session = Assert.Single(shell.ViewModel.Runspaces);
        await UiTestHost.WaitForAsync(() => session.ProviderItems.Count > 0);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        const string receiver = """
            #region @1  Observe the station list
            $stations = [System.Collections.ObjectModel.ObservableCollection[string]]::new()
            $stations
            """;
        const string suffix = " | Out-Null # keep\n#endregion";
        var head = automatic ? receiver : receiver + ".Co";
        editor.Text = head + (automatic ? "" : "unt") + suffix;
        editor.CaretOffset = head.Length;
        Assert.True(view.FocusEditor());
        if (automatic)
        {
            window.KeyTextInput(".");
        }
        else
        {
            window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        }
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen && view.VisibleCompletionItems.Contains("CollectionChanged"));
        Assert.Contains("Count", view.VisibleCompletionItems);
        var index = view.VisibleCompletionItems.ToList().IndexOf("CollectionChanged");
        Assert.True(index > 0);
        for (var i = 0; i < index; i++)
        {
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        }
        var details = UiTestHost.FindRequiredDescendant<CompletionCandidateDetails>(window);
        var selection = Assert.IsType<CompletionSuggestionViewModel>(details.DataContext);
        Assert.Equal("Event", selection.KindName);
        Assert.StartsWith("Editor draft | .NET event", selection.DetailsText);
        Assert.True(view.IsEditorFocused);
        if (!automatic)
        {
            var start = details.TranslatePoint(default, view)!.Value;
            Assert.InRange(start.X + details.Bounds.Width, 0, view.Bounds.Width + 1);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "draft-clr-event-completion-960.png", shell.ContentRoot)));
        }
        window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Assert.Equal(receiver + ".CollectionChanged" + suffix, editor.Text);
        Assert.Equal(receiver.Length + ".CollectionChanged".Length, editor.CaretOffset);
        Assert.False(view.IsCompletionWindowOpen);
        Assert.DoesNotContain(session.TranscriptBlocks, block => block.HasCommandText);
    }
}
