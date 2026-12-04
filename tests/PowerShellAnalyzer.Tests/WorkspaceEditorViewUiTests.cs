using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceEditorViewUiTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QuitRestoresBothPanePositionsOnlyForTheSameSource(bool changedOnDisk)
    {
        using var directory = new EditorWorkspace();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(directory.Source, Script, token);
        WorkspaceEditorPane left;
        WorkspaceEditorPane right;
        await using (var shell = await directory.OpenAsync())
        {
            await shell.ViewModel.OpenDocumentFromPathAsync(directory.Source, token);
            UiTestHost.FindRequiredDescendant<Button>(shell.Window, "DocumentSplitButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UiTestHost.WaitForAsync(() => Panes(shell).Length == 2 && Panes(shell)[1].TextArea.IsFocused);
            var panes = Panes(shell);
            left = await SetViewAsync(panes[0], line: 21, backwards: true, new Vector(22, 270));
            right = await SetViewAsync(panes[1], line: 61, backwards: false, new Vector(38, 940));
            shell.Window.Close();
            await UiTestHost.WaitForAsync(() => !shell.Window.IsVisible);
        }

        var stored = Assert.IsType<WorkspaceSession>(await directory.Store.LoadAsync(directory.Profile, token));
        var hint = Assert.IsType<WorkspaceTabEditorView>(Assert.Single(stored.Tabs, tab => tab.Path == directory.Source).EditorView);
        Assert.Equal(left, hint.Primary);
        Assert.Equal(right, hint.Secondary);
        if (changedOnDisk)
            await File.WriteAllTextAsync(directory.Source, Script.Replace("Relay", "Depot", StringComparison.Ordinal), token);

        await using var restarted = await directory.OpenAsync();
        await UiTestHost.WaitForAsync(() => Panes(restarted).Length == 2);
        var restored = Panes(restarted);
        if (changedOnDisk)
        {
            Assert.All(restored, pane => { Assert.Contains("Depot", pane.Text); Assert.Equal(0, pane.SelectionLength); });
            Assert.Null(restarted.ViewModel.SelectedDocument!.SecondaryEditorViewState);
        }
        else
        {
            await UiTestHost.WaitForAsync(() => ReadView(restored[0]) == left && ReadView(restored[1]) == right);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(restarted.Window, "workspace-restarted-editor-views.png", restarted.ContentRoot)));
        }
    }

    [AvaloniaFact]
    public async Task ScrollAndSelectionWithoutMovingTheCaretUpdateTheOptedInCheckpoint()
    {
        using var directory = new EditorWorkspace();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(directory.Source, Script, token);
        await using var shell = await directory.OpenAsync();
        await shell.ViewModel.OpenDocumentFromPathAsync(directory.Source, token);
        var editor = Assert.Single(Panes(shell));
        editor.CaretOffset = editor.Document.GetLineByNumber(9).Offset;
        await shell.ViewModel.ToggleWorkspaceCrashRecoveryCommand.ExecuteAsync(null);
        var initial = Assert.IsType<WorkspaceSession>(await directory.Store.LoadAsync(directory.Profile, token));
        Assert.True(initial.IsCrashCheckpoint);
        var tab = Assert.Single(initial.Tabs, tab => tab.Path == directory.Source);
        Assert.NotNull(tab.EditorView?.Primary);
        var caret = editor.CaretOffset;

        ((IScrollable)editor.TextArea.TextView).Offset = new Vector(4, 580);
        await UiTestHost.WaitForAsync(() => editor.TextArea.TextView.VerticalOffset == 580);
        var scrolled = await WaitForCheckpointAsync(pane => pane.VerticalOffset == 580);
        Assert.Equal(caret, scrolled.Caret);
        Assert.Equal(scrolled.Anchor, scrolled.Active);

        editor.TextArea.Selection = Selection.Create(editor.TextArea, caret + 5, caret);
        var selected = await WaitForCheckpointAsync(pane => pane.Anchor == caret + 5 && pane.Active == caret);
        Assert.Equal(caret, selected.Caret);
        Assert.Equal(580, selected.VerticalOffset);
        Assert.False(shell.ViewModel.SelectedDocument!.IsDirty);

        async Task<WorkspaceEditorPane> WaitForCheckpointAsync(Func<WorkspaceEditorPane, bool> match)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(8));
            while (true)
            {
                var checkpoint = await directory.Store.LoadAsync(directory.Profile, deadline.Token);
                if (checkpoint is { IsCrashCheckpoint: true } && checkpoint.Tabs.Single(tab => tab.Path == directory.Source) is
                    { Draft: null, EditorView.Primary: { } pane } && match(pane)) return pane;
                await Task.Delay(50, deadline.Token);
            }
        }
    }

    private static readonly string Script = string.Join("\r\n", Enumerable.Range(1, 145).Select(index =>
        $"$reading = [pscustomobject]@{{ Station = 'Relay'; Sample = {index}; SignalDb = -43; Band = 'North'; State = 'Online' }} # Confirm phase alignment before publishing this row to the field operations dashboard."));

    private static async Task<WorkspaceEditorPane> SetViewAsync(TextEditor editor, int line, bool backwards, Vector offset)
    {
        var start = editor.Document.GetLineByNumber(line).Offset;
        var (anchor, active) = backwards ? (start + 12, start + 1) : (start + 1, start + 12);
        editor.CaretOffset = active;
        editor.TextArea.Selection = Selection.Create(editor.TextArea, anchor, active);
        var view = editor.TextArea.TextView;
        var scroll = (IScrollable)view;
        await UiTestHost.WaitForAsync(() => view.VisualLinesValid && scroll.Extent.Width - scroll.Viewport.Width >= offset.X &&
            scroll.Extent.Height - scroll.Viewport.Height >= offset.Y);
        scroll.Offset = offset;
        await UiTestHost.WaitForAsync(() => view.VisualLinesValid && view.ScrollOffset == offset);
        return ReadView(editor);
    }

    private static WorkspaceEditorPane ReadView(TextEditor editor)
    {
        var selection = editor.TextArea.Selection;
        var caret = editor.CaretOffset;
        var view = editor.TextArea.TextView;
        return new(caret, selection.IsEmpty ? caret : editor.Document.GetOffset(selection.StartPosition.Location),
            selection.IsEmpty ? caret : editor.Document.GetOffset(selection.EndPosition.Location), view.HorizontalOffset, view.VerticalOffset);
    }

    private static TextEditor[] Panes(UiShellHandle shell) => shell.Window.GetVisualDescendants().OfType<DocumentEditorView>()
        .Where(view => view.IsEffectivelyVisible).OrderBy(view => view.IsSecondaryPane)
        .Select(view => view.FindControl<TextEditor>("Editor")!).ToArray();

    private sealed class EditorWorkspace : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-editor-view-restart-");
        internal string Source => Path.Combine(_directory.FullName, "Readings.ps1");
        internal string Profile => Path.Combine(_directory.FullName, "Profile");
        internal JsonWorkspaceSessionStore Store { get; } = new();
        internal Task<UiShellHandle> OpenAsync() => UiTestHost.LaunchMainWindowAsync(Profile,
            workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled);
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
