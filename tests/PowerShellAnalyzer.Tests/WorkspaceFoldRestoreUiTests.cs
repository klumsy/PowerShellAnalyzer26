using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Folding;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceFoldRestoreUiTests
{
    [AvaloniaFact]
    public async Task RestartsWithIndependentSplitFoldsAfterSwitchingTabsWithoutLoadingTheDependency()
    {
        using var files = new FoldWorkspace();
        var token = TestContext.Current.CancellationToken;
        await using (var shell = await OpenAsync(files))
        {
            var vm = shell.ViewModel;
            await vm.OpenFolderAsync(files.Project, token);
            await vm.OpenDocumentFromPathAsync(files.Notes, token);
            await vm.OpenDocumentFromPathAsync(files.Source, token);
            var active = vm.SelectedDocument!;
            UiTestHost.FindRequiredDescendant<Button>(shell.Window, "DocumentSplitButton")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UiTestHost.WaitForAsync(() => Panes(shell).Length == 2 && Panes(shell).All(pane => Folds(pane).Length == 2));
            var panes = Panes(shell);
            await ToggleGutterAsync(shell, panes[0], line: 4);
            await ToggleGutterAsync(shell, panes[1], line: 9);
            Assert.Equal([4], FoldedLines(panes[0]));
            Assert.Equal([9], FoldedLines(panes[1]));

            vm.SelectedDocument = vm.Documents.Single(document => document.SourcePath == files.Notes);
            await UiTestHost.WaitForAsync(() => Panes(shell).Length == 2 && Panes(shell).All(pane => Editor(pane).Text == FoldWorkspace.NoteText));
            vm.SelectedDocument = active;
            await UiTestHost.WaitForAsync(() => Panes(shell).Length == 2 && FoldedLines(Panes(shell)[0]).SequenceEqual([4]) &&
                FoldedLines(Panes(shell)[1]).SequenceEqual([9]));
            Assert.False(active.IsDirty);
            await CloseAsync(shell);
        }

        var stored = await new JsonWorkspaceSessionStore().LoadAsync(files.Profile, token);
        Assert.True(stored!.Layout!.EditorSplit);
        var hints = Assert.IsType<WorkspaceTabFolds>(stored.Tabs.Single(tab => tab.Path == files.Source).Folds);
        Assert.Equal(ScriptFoldKind.Region, Assert.Single(hints.Primary).Kind);
        Assert.NotEqual(Assert.Single(hints.Primary).Offset, Assert.Single(hints.Secondary).Offset);

        await using var restarted = await OpenAsync(files);
        await UiTestHost.WaitForAsync(() => Panes(restarted).Length == 2 && FoldedLines(Panes(restarted)[0]).SequenceEqual([4]) &&
            FoldedLines(Panes(restarted)[1]).SequenceEqual([9]));
        var (left, right) = (Panes(restarted)[0], Panes(restarted)[1]);
        await UiTestHost.WaitForAsync(() => IsLineVisible(left, 10) && !IsLineVisible(left, 5) &&
            IsLineVisible(right, 5) && !IsLineVisible(right, 10));
        var restored = restarted.ViewModel.SelectedDocument!;
        Assert.Contains("Restored folds without resolving dependencies", restored.ParseSummary);
        Assert.True(restored.AwaitingFirstRestoredParse);
        Assert.Empty(restored.ParseIssues);
        Assert.False(File.Exists(files.Executed));
        Assert.Equal(FoldWorkspace.SourceText, await File.ReadAllTextAsync(files.Source, token));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(restarted.Window, "restored-split-editor-folds.png", restarted.ContentRoot)));
    }

    [AvaloniaFact]
    public async Task ChangedDiskContentDoesNotRestoreHistoricalFoldOffsets()
    {
        using var files = new FoldWorkspace();
        var token = TestContext.Current.CancellationToken;
        await using (var shell = await OpenAsync(files))
        {
            await shell.ViewModel.OpenDocumentFromPathAsync(files.Source, token);
            await UiTestHost.WaitForAsync(() => Panes(shell).Length == 1 && Folds(Panes(shell)[0]).Length == 2);
            await ToggleGutterAsync(shell, Panes(shell)[0], 4);
            await CloseAsync(shell);
        }
        var original = new JsonWorkspaceSessionStore();
        Assert.NotNull((await original.LoadAsync(files.Profile, token))!.Tabs.Single(tab => tab.Path == files.Source).Folds);
        var changed = FoldWorkspace.SourceText.Replace("'North Beacon'", "'Other Station'", StringComparison.Ordinal);
        await File.WriteAllTextAsync(files.Source, changed, token);

        await using var restored = await OpenAsync(files);
        var document = restored.ViewModel.SelectedDocument!;
        Assert.Equal(files.Source, document.SourcePath);
        Assert.Null(document.PrimaryOutlineViewState);
        Assert.Contains("Restored without parsing", document.ParseSummary);
        Assert.Equal(changed, document.Text);
        Assert.Empty(FoldedLines(Assert.Single(Panes(restored))));
        Assert.False(File.Exists(files.Executed));
    }

    [AvaloniaFact]
    public async Task ClickingOrExpandingARegionAloneUpdatesAnEnabledCrashCheckpoint()
    {
        using var files = new FoldWorkspace();
        var token = TestContext.Current.CancellationToken;
        await using var shell = await OpenAsync(files);
        var vm = shell.ViewModel;
        await vm.OpenDocumentFromPathAsync(files.Source, token);
        await UiTestHost.WaitForAsync(() => Folds(Assert.Single(Panes(shell))).Length == 2);
        await vm.ToggleWorkspaceCrashRecoveryCommand.ExecuteAsync(null);
        var store = new JsonWorkspaceSessionStore();
        var path = Path.Combine(files.Profile, "Workspace", "session.json");
        Assert.Null((await store.LoadAsync(files.Profile, token))!.Tabs.Single(tab => tab.Path == files.Source).Folds);
        var editor = Assert.Single(Panes(shell));
        var caret = Editor(editor).CaretOffset;
        await ToggleGutterAsync(shell, editor, 4);
        await UiTestHost.WaitForAsync(() => File.ReadAllText(path).Contains("\"folds\"", StringComparison.Ordinal));
        var checkpoint = (await store.LoadAsync(files.Profile, token))!;
        Assert.True(checkpoint.IsCrashCheckpoint);
        var entry = checkpoint.Tabs.Single(tab => tab.Path == files.Source);
        Assert.Equal(caret, entry.Caret);
        Assert.Equal(ScriptFoldKind.Region, Assert.Single(entry.Folds!.Primary).Kind);
        Assert.Null(entry.Draft);

        await ToggleGutterAsync(shell, editor, 4);
        await UiTestHost.WaitForAsync(() => !File.ReadAllText(path).Contains("\"folds\"", StringComparison.Ordinal));
        Assert.Equal(caret, Editor(editor).CaretOffset);
        Assert.False(File.Exists(files.Executed));
    }

    private static DocumentEditorView[] Panes(UiShellHandle shell) =>
        shell.Window.GetVisualDescendants().OfType<DocumentEditorView>().Where(pane => pane.IsEffectivelyVisible)
            .OrderBy(pane => pane.IsSecondaryPane).ToArray();

    private static TextEditor Editor(DocumentEditorView pane) => pane.FindControl<TextEditor>("Editor")!;

    private static FoldingMargin Margin(DocumentEditorView pane) => Editor(pane).TextArea.LeftMargins.OfType<FoldingMargin>().Single();

    private static FoldingSection[] Folds(DocumentEditorView pane) => Margin(pane).FoldingManager.AllFoldings.ToArray();

    private static int[] FoldedLines(DocumentEditorView pane) => Folds(pane).Where(fold => fold.IsFolded)
        .Select(fold => Editor(pane).Document.GetLineByOffset(fold.StartOffset).LineNumber).ToArray();

    private static bool IsLineVisible(DocumentEditorView pane, int line) =>
        Editor(pane).TextArea.TextView is { VisualLinesValid: true } view &&
        view.VisualLines.Any(visual => visual.FirstDocumentLine.LineNumber == line);

    private static async Task ToggleGutterAsync(UiShellHandle shell, DocumentEditorView pane, int line)
    {
        var editor = Editor(pane);
        var view = editor.TextArea.TextView;
        var margin = Margin(pane);
        var fold = Assert.Single(Folds(pane), section => editor.Document.GetLineByOffset(section.StartOffset).LineNumber == line);
        await UiTestHost.WaitForAsync(() => IsLineVisible(pane, line));
        var visual = view.GetVisualLine(line);
        var point = margin.TranslatePoint(new Point(margin.Bounds.Width / 2,
            visual.VisualTop + visual.Height / 2 - view.VerticalOffset), shell.Window)!.Value;
        var wasFolded = fold.IsFolded;
        shell.Window.MouseDown(point, MouseButton.Left);
        shell.Window.MouseUp(point, MouseButton.Left);
        await UiTestHost.WaitForAsync(() => fold.IsFolded != wasFolded);
    }

    private static Task<UiShellHandle> OpenAsync(FoldWorkspace files) => UiTestHost.LaunchMainWindowAsync(files.Profile,
        workspaceSessionPersistence: WorkspaceSessionPersistence.Enabled,
        onShown: window => { window.Width = 1370; window.Height = 875; });

    private static async Task CloseAsync(UiShellHandle shell)
    {
        shell.Window.Close();
        await UiTestHost.WaitForAsync(() => !shell.Window.IsVisible);
    }

    private sealed class FoldWorkspace : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateDirectory(Path.Combine(TestPaths.FindRepoRoot(), "Agentworking",
            $"fold-restore-{Guid.NewGuid():N}"));

        internal const string SourceText = """
            using module './No-Load.psm1'
            # Coast survey runbook

            #region @1 Collect station readings
            $station = 'North Beacon'
            $reading = 42
            #endregion

            #region @2 Publish the summary
            $title = 'Harbor signals'
            $report = "Latest reading: $reading"
            #endregion

            $title
            """;
        internal const string NoteText = "# Survey notes";
        internal string Source { get; }
        internal string Notes { get; }
        internal string Executed { get; }
        internal string Project { get; }
        internal string Profile { get; }

        internal FoldWorkspace()
        {
            Project = _root.CreateSubdirectory("HarborSurvey").FullName;
            Profile = _root.CreateSubdirectory("Profile").FullName;
            Source = Path.Combine(Project, "Survey.ps1");
            Notes = Path.Combine(Project, "Notes.ps1");
            Executed = Path.Combine(Project, "unexpected-module-load.txt");
            File.WriteAllText(Source, SourceText);
            File.WriteAllText(Notes, NoteText);
            File.WriteAllText(Path.Combine(Project, "No-Load.psm1"),
                $"[IO.File]::WriteAllText('{Executed.Replace("'", "''", StringComparison.Ordinal)}', 'loaded')");
        }

        public void Dispose() => _root.Delete(recursive: true);
    }
}
