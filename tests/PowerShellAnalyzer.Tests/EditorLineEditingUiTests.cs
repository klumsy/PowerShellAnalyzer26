using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorLineEditingUiTests
{
    [AvaloniaFact]
    public async Task MovesBackwardsSelectionInSplitPaneAndKeepsTheBookmarksThroughUndoRedo()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 1340;
        window.Height = 850;
        vm.AutoParse = false;
        var doc = vm.SelectedDocument!;
        const string header = "#region @1 Harbor relay report\n";
        const string selected = "$station = 'North Beacon'\n$signal = -38\n";
        const string band = "$band = 'VHF'\n";
        const string rest = "\n[pscustomobject]@{\n    Station = $station\n    Signal  = $signal\n    Band    = $band\n}\n#endregion";
        doc.Text = header + band + selected + rest;
        doc.ReplaceBookmarkLines([2, 4]);
        UiTestHost.FindRequiredDescendant<Button>(window, "DocumentSplitButton")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UiTestHost.WaitForAsync(() => window.GetVisualDescendants().OfType<DocumentEditorView>().Any(view => view.IsSecondaryPane));
        var views = window.GetVisualDescendants().OfType<DocumentEditorView>().Where(view => view.IsEffectivelyVisible).ToArray();
        var right = Assert.Single(views, view => view.IsSecondaryPane);
        var (editor, primary) = (right.FindControl<TextEditor>("Editor")!,
            Assert.Single(views, view => !view.IsSecondaryPane).FindControl<TextEditor>("Editor")!);
        Assert.Same(primary.Document, editor.Document);
        Assert.True(right.FocusEditor());
        var start = header.Length + band.Length;
        editor.CaretOffset = start;
        editor.TextArea.Selection = Selection.Create(editor.TextArea, start + selected.Length, start);

        Press(window, Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Alt);
        await UiTestHost.WaitForAsync(() => doc.Text == header + selected + band + rest);
        Assert.Equal([3, 4], doc.BookmarkLines);
        Assert.Equal(header.Length, editor.CaretOffset);
        Assert.Equal(selected, editor.SelectedText);
        Assert.Equal(doc.Text, primary.Text);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "editor-line-editing.png", shell.ContentRoot)));

        editor.Document.UndoStack.Undo();
        Assert.Equal(header + band + selected + rest, doc.Text);
        Assert.Equal([2, 4], doc.BookmarkLines);
        primary.Document.UndoStack.Redo();
        Assert.Equal(header + selected + band + rest, doc.Text);
        Assert.Equal([3, 4], doc.BookmarkLines);
        Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaFact]
    public async Task MenuAndShortcutActOnLinesWithoutCopyingBookmarksOrTouchingTheRepl()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        vm.AutoParse = false;
        var doc = vm.SelectedDocument!;
        const string initial = "# Relay report\r\n$signal = -38";
        doc.Text = initial;
        doc.ReplaceBookmarkLines([2]);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = view.FindControl<TextEditor>("Editor")!;
        Assert.True(view.FocusEditor());
        editor.CaretOffset = initial.LastIndexOf('=', StringComparison.Ordinal);
        Press(window, Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Alt | RawInputModifiers.Shift);
        var withCopy = initial + "\r\n$signal = -38";
        Assert.Equal(withCopy, doc.Text);
        Assert.Equal([2], doc.BookmarkLines);
        Assert.Equal(3, editor.TextArea.Caret.Line);
        Assert.Equal(9, editor.TextArea.Caret.Column);
        editor.CaretOffset = editor.Document.GetLineByNumber(2).Offset;
        window.FindControl<MenuItem>("DeleteEditorLinesMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(initial, doc.Text);
        Assert.Empty(doc.BookmarkLines);
        editor.Document.UndoStack.Undo();
        Assert.Equal(withCopy, doc.Text);
        Assert.Equal([2], doc.BookmarkLines);
        editor.Document.UndoStack.Redo();
        Assert.Equal(initial, doc.Text);
        Assert.Empty(doc.BookmarkLines);

        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        command.Text = "'draft'";
        Assert.True(command.Focus());
        Press(window, Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Alt);
        Assert.Equal(initial, doc.Text);
        Assert.Equal("'draft'", command.Text);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CommandPaletteChecksTheOriginalEditorSelection(bool changeSelection)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        vm.AutoParse = false;
        var doc = vm.SelectedDocument!;
        const string initial = "# Relay report\n$signal = -38";
        doc.Text = initial;
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        var editor = view.FindControl<TextEditor>("Editor")!;
        Assert.True(view.FocusEditor());
        editor.CaretOffset = initial.IndexOf('$');
        Press(window, Key.P, PhysicalKey.P, RawInputModifiers.Control | RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<CommandPaletteWindow>().Any(palette => palette.IsVisible));
        var dialog = Assert.Single(window.OwnedWindows.OfType<CommandPaletteWindow>());
        dialog.FindControl<TextBox>("PaletteQuery")!.Text = "move lines up";
        var palette = Assert.IsType<CommandPaletteViewModel>(dialog.DataContext);
        Assert.Equal("Move Lines Up", palette.Selected!.Title);
        Assert.True(palette.CanRun);
        if (changeSelection) editor.CaretOffset = 0;
        dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        if (changeSelection)
        {
            Assert.True(dialog.IsVisible);
            Assert.False(palette.CanRun);
            Assert.Contains("unavailable", palette.Status, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(initial, doc.Text);
            dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        }
        else
        {
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible && doc.Text == "$signal = -38\n# Relay report");
            Assert.True(editor.IsKeyboardFocusWithin);
        }
    }

    private static void Press(MainWindow window, Key key, PhysicalKey physical, RawInputModifiers modifiers)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
