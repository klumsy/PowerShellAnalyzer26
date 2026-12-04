using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class RunnableRegionUiTests
{
    [AvaloniaFact]
    public async Task WrapsTheFocusedSplitSelectionThenRunsOnlyOnTheNewShortcut()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1320;
        window.Height = 840;
        vm.AutoParse = false;
        var doc = vm.SelectedDocument!;
        var runspace = Assert.Single(vm.Runspaces);
        const string before = "#region @1 Baseline\r\n'not the new region'\r\n#endregion\r\n\r\n";
        const string selected = "$route = 'North Beacon'\r\n$route.ToUpperInvariant()\r\n";
        const string after = "\r\n'do not run the rest'";
        doc.Text = before + selected + after;
        doc.ReplaceBookmarkLines([5, 8]);
        UiTestHost.FindRequiredDescendant<Button>(window, "DocumentSplitButton")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UiTestHost.WaitForAsync(() => window.GetVisualDescendants().OfType<DocumentEditorView>().Any(view => view.IsSecondaryPane));
        var view = Assert.Single(window.GetVisualDescendants().OfType<DocumentEditorView>(), view => view.IsSecondaryPane);
        var editor = view.FindControl<TextEditor>("Editor")!;
        Assert.True(view.FocusEditor());
        editor.CaretOffset = before.Length;
        editor.TextArea.Selection = Selection.Create(editor.TextArea, before.Length + selected.Length, before.Length);
        var dialog = await OpenAsync(window);
        Assert.Equal("Ctrl+2", dialog.FindControl<ComboBox>("RegionKey")!.SelectedItem?.ToString());
        Assert.Contains("Ctrl+1", dialog.FindControl<TextBlock>("OccupiedRegionKeys")!.Text!);
        dialog.FindControl<TextBox>("RegionTitle")!.Text = "Uppercase route";
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "runnable-region-dialog.png", shell.ContentRoot)));
        dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        const string marker = "#region @2 Uppercase route\r\n";
        var expected = before + marker + selected + "#endregion\r\n" + after;
        await UiTestHost.WaitForAsync(() => doc.Text == expected);
        Assert.Equal(selected, editor.SelectedText);
        Assert.Equal(before.Length + marker.Length, editor.CaretOffset);
        Assert.Equal([6, 10], doc.BookmarkLines);
        Assert.True(view.IsEditorFocused);
        Assert.Empty(runspace.ResultRows);
        editor.Document.UndoStack.Undo();
        Assert.Equal(before + selected + after, doc.Text);
        Assert.Equal([5, 8], doc.BookmarkLines);
        editor.Document.UndoStack.Redo();
        Assert.Equal(expected, doc.Text);

        await vm.ParseDocumentCommand.ExecuteAsync(null);
        Assert.Equal("Parse succeeded.", doc.ParseSummary);
        window.KeyPress(Key.D2, RawInputModifiers.Control, PhysicalKey.Digit2, null);
        window.KeyRelease(Key.D2, RawInputModifiers.Control, PhysicalKey.Digit2, null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count == 1);
        Assert.Equal("NORTH BEACON", Assert.Single(runspace.ResultRows)?.ToString());
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "runnable-region-executed.png", shell.ContentRoot)));
    }

    [AvaloniaFact]
    public async Task CommandPaletteCanCreateAnUntitledRegionWithAnotherAvailableKey()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        var doc = vm.SelectedDocument!;
        const string source = "'only statement'";
        doc.Text = source;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        Assert.True(view.FocusEditor());
        view.FindControl<TextEditor>("Editor")!.Select(0, source.Length);
        window.KeyPress(Key.P, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.P, null);
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<CommandPaletteWindow>().Any(dialog => dialog.IsVisible));
        var palette = Assert.Single(window.OwnedWindows.OfType<CommandPaletteWindow>());
        palette.FindControl<TextBox>("PaletteQuery")!.Text = "create runnable region";
        palette.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<RunnableRegionWindow>().Any(dialog => dialog.IsVisible));
        var dialog = Assert.Single(window.OwnedWindows.OfType<RunnableRegionWindow>());
        dialog.FindControl<ComboBox>("RegionKey")!.SelectedIndex = 6;
        dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => doc.Text == "#region @7\n'only statement'\n#endregion");
        Assert.Empty(vm.SelectedRunspace!.ResultRows);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelOrAChangedSelectionDoesNotApplyThePreparedRegion(bool stale)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        var doc = vm.SelectedDocument!;
        const string source = "'first line'\n'second line'";
        doc.Text = source;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = view.FindControl<TextEditor>("Editor")!;
        Assert.True(view.FocusEditor());
        editor.Select(0, 12);
        var dialog = await OpenAsync(window);
        if (stale)
        {
            editor.Select(13, 13);
            dialog.FindControl<Button>("CreateRegion")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UiTestHost.WaitForAsync(() => vm.StatusText.Contains("No region was created", StringComparison.Ordinal));
        }
        else
        {
            dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible);
        }
        Assert.Equal(source, doc.Text);
        Assert.Empty(vm.SelectedRunspace!.ResultRows);
    }

    private static async Task<RunnableRegionWindow> OpenAsync(MainWindow window)
    {
        window.FindControl<MenuItem>("CreateRunnableRegionMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<RunnableRegionWindow>().Any(dialog => dialog.IsVisible));
        return Assert.Single(window.OwnedWindows.OfType<RunnableRegionWindow>());
    }
}
