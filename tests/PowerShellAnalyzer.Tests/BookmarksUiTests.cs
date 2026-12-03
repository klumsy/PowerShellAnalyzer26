using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class BookmarksUiTests
{
    [AvaloniaFact]
    public async Task EditorEditsAndUndoKeepBookmarksOnTheOriginalLinesAcrossTabs()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, owner) = (shell.Window, shell.ViewModel);
        owner.AutoParse = false;
        var primary = owner.SelectedDocument!;
        primary.Text = "# Harbor survey\r\n$station = 'Alder Wharf'\r\n$station";
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(window);
        Assert.True(view.FocusEditor());
        await UiTestHost.WaitForAsync(() => editor.Text == primary.Text);
        editor.CaretOffset = primary.Text.IndexOf("$station =", StringComparison.Ordinal);
        Press(window, Key.F2, RawInputModifiers.Control);
        await UiTestHost.WaitForAsync(() => primary.BookmarkLines.SequenceEqual([2]));

        editor.Document.Insert(editor.CaretOffset, "# North Sound\r\n");
        await UiTestHost.WaitForAsync(() => primary.BookmarkLines.SequenceEqual([3]));
        editor.Document.UndoStack.Undo();
        await UiTestHost.WaitForAsync(() => primary.BookmarkLines.SequenceEqual([2]));
        editor.Document.UndoStack.Redo();
        await UiTestHost.WaitForAsync(() => primary.BookmarkLines.SequenceEqual([3]));

        owner.NewDocumentCommand.Execute(null);
        var report = owner.SelectedDocument!;
        report.Text = "# Signal report\n$threshold = -60";
        await MarkAsync(owner, report, 2);
        await UiTestHost.WaitForAsync(() => editor.Text == report.Text);
        Assert.True(view.FocusEditor());
        editor.CaretOffset = report.Text.IndexOf("$threshold", StringComparison.Ordinal);
        Press(window, Key.F2);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(owner.SelectedDocument, primary) &&
            editor.TextArea.IsFocused && editor.TextArea.Caret.Line == 3);
        Press(window, Key.F2, RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(owner.SelectedDocument, report) &&
            editor.TextArea.IsFocused && editor.TextArea.Caret.Line == 2);
        owner.NavigateSourceBackCommand.Execute(null);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(owner.SelectedDocument, primary) && editor.TextArea.Caret.Line == 3);

        var start = primary.Text.IndexOf("$station =", StringComparison.Ordinal);
        var end = primary.Text.LastIndexOf("$station", StringComparison.Ordinal);
        editor.Document.Remove(start, end - start);
        await UiTestHost.WaitForAsync(() => !primary.HasBookmarks && report.HasBookmarks);
        Assert.True(owner.NextBookmarkCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task SearchPreviewsBookmarksAndRefusesAStaleRowBeforeNavigating()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-bookmarks-");
        try
        {
            var project = root.CreateSubdirectory("HarborSurvey");
            var readings = project.CreateSubdirectory("readings");
            var reports = project.CreateSubdirectory("reports");
            var source = Path.Combine(readings.FullName, "Get-RelayReading.ps1");
            var report = Path.Combine(reports.FullName, "New-SignalReport.ps1");
            await File.WriteAllTextAsync(source, """
                # Harbor relay reading
                $station = 'Alder Wharf'
                [pscustomobject]@{ Name = $station; Signal = -38 }
                """, token);
            await File.WriteAllTextAsync(report, """
                # Group the station readings
                $readings | Sort-Object Signal -Descending
                $readings | ConvertTo-Html -Fragment
                """, token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var (window, owner) = (shell.Window, shell.ViewModel);
            window.Width = 1200;
            window.Height = 820;
            owner.AutoParse = false;
            await owner.OpenFolderAsync(project.FullName, token);
            await owner.OpenDocumentFromPathAsync(source, token);
            var relayTab = owner.SelectedDocument!;
            await MarkAsync(owner, relayTab, 2);
            await MarkAsync(owner, relayTab, 3);
            await owner.OpenDocumentFromPathAsync(report, token);
            var reportTab = owner.SelectedDocument!;
            await MarkAsync(owner, reportTab, 3);
            Assert.True(UiTestHost.FindRequiredDescendant<DocumentEditorView>(window).FocusEditor());
            Press(window, Key.F2, RawInputModifiers.Control | RawInputModifiers.Shift);
            await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<BookmarksWindow>().Any(picker => picker.IsVisible));
            var dialog = Assert.Single(window.OwnedWindows.OfType<BookmarksWindow>());
            var query = dialog.FindControl<TextBox>("BookmarkQuery")!;
            var choices = dialog.FindControl<ListBox>("BookmarkChoices")!;
            Assert.Equal(3, choices.ItemCount);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(dialog, "open-editor-bookmarks.png", shell.ContentRoot)));

            query.Text = "alder wharf";
            await UiTestHost.WaitForAsync(() => choices.ItemCount == 1);
            Assert.Equal("Get-RelayReading.ps1:2", Assert.IsType<BookmarkRow>(choices.SelectedItem).Location);
            relayTab.Text = "# Reviewed\n" + relayTab.Text;
            Press(dialog, Key.Enter);
            Assert.True(dialog.IsVisible);
            Assert.Same(reportTab, owner.SelectedDocument);
            Assert.Equal("Get-RelayReading.ps1:3", Assert.IsType<BookmarkRow>(choices.SelectedItem).Location);
            Assert.Contains("source changed", dialog.FindControl<TextBlock>("BookmarkStatus")!.Text);

            // Enter is delivered on key-down; the dialog may be disposed before key-up.
            dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            await UiTestHost.WaitForAsync(() => !dialog.IsVisible && ReferenceEquals(owner.SelectedDocument, relayTab));
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(window, "Editor");
            await UiTestHost.WaitForAsync(() => editor.TextArea.IsFocused && editor.TextArea.Caret.Line == 3);
            Assert.Equal("$station = 'Alder Wharf'", editor.Document.GetText(editor.Document.GetLineByNumber(3)));

            Press(window, Key.F2, RawInputModifiers.Control | RawInputModifiers.Shift);
            await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<BookmarksWindow>().Any(picker => picker.IsVisible));
            var removeDialog = Assert.Single(window.OwnedWindows.OfType<BookmarksWindow>());
            removeDialog.FindControl<TextBox>("BookmarkQuery")!.Text = "alder";
            var remove = removeDialog.FindControl<Button>("RemoveBookmark")!;
            var point = remove.TranslatePoint(new Point(remove.Bounds.Width / 2, remove.Bounds.Height / 2), removeDialog)!.Value;
            var text = relayTab.Text;
            removeDialog.MouseDown(point, MouseButton.Left);
            removeDialog.MouseUp(point, MouseButton.Left);
            Assert.Equal([4], relayTab.BookmarkLines);
            Assert.Equal(text, relayTab.Text);
            removeDialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await UiTestHost.WaitForAsync(() => !removeDialog.IsVisible && editor.TextArea.IsFocused);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReopenClosedEditorRestoresBookmarksOnlyWhenDiskStillMatches(bool changeDisk)
    {
        var token = TestContext.Current.CancellationToken;
        var root = Directory.CreateTempSubdirectory("psa-reopen-bookmarks-");
        try
        {
            var path = Path.Combine(root.FullName, "RelayStatus.ps1");
            await File.WriteAllTextAsync(path, "# Relay status\n'Nominal'", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var owner = shell.ViewModel;
            await owner.OpenDocumentFromPathAsync(path, token);
            var initial = owner.SelectedDocument!;
            await MarkAsync(owner, initial, 2);
            await owner.CloseSelectedDocumentCommand.ExecuteAsync(null);
            Assert.DoesNotContain(initial, owner.Documents);
            Assert.False(owner.NextBookmarkCommand.CanExecute(null));
            if (changeDisk) await File.WriteAllTextAsync(path, "# Updated externally\n'Degraded'", token);
            await owner.ReopenClosedEditorCommand.ExecuteAsync(null);
            Assert.Equal(path, owner.SelectedDocument!.SourcePath);
            Assert.NotSame(initial, owner.SelectedDocument);
            Assert.Equal(changeDisk ? [] : [2], owner.SelectedDocument.BookmarkLines);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static async Task MarkAsync(MainWindowViewModel owner, DocumentTabViewModel tab, int line)
    {
        Assert.Same(tab, owner.SelectedDocument);
        tab.CaretLine = line;
        await owner.ToggleBookmarkCommand.ExecuteAsync(null);
        Assert.Contains(line, tab.BookmarkLines);
    }

    private static void Press(Window window, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        var physical = key == Key.Enter ? PhysicalKey.Enter : PhysicalKey.F2;
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
