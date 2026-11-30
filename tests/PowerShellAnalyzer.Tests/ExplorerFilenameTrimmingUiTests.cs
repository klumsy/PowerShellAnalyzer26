using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerFilenameTrimmingUiTests
{
    [AvaloniaTheory]
    [InlineData(0, 27, "")]
    [InlineData(0, 27, "\u03A9")]
    [InlineData(12, 14, "")]
    public async Task ExplorerKeepsLongScriptNamesDistinctWhileTrimmedAndRestoresThemWhenWidened(
        int depth, int wideCharacterCount, string qualifier)
    {
        const string devSuffix = "-dev.ps1";
        const string prodSuffix = "-prod.ps1";
        const string originalScript = "'original'";
        const string edit = " # unsaved";
        var stem = new string('W', wideCharacterCount) + qualifier;
        var devName = stem + devSuffix;
        var prodName = stem + prodSuffix;
        var root = Directory.CreateTempSubdirectory("psa-explorer-filename-trimming-");

        try
        {
            var token = TestContext.Current.CancellationToken;
            var folder = root;
            for (var level = 0; level < depth; level++)
            {
                folder = folder.CreateSubdirectory($"level-{level}");
            }

            var devPath = Path.Combine(folder.FullName, devName);
            var prodPath = Path.Combine(folder.FullName, prodName);
            await File.WriteAllTextAsync(devPath, originalScript, token);
            await File.WriteAllTextAsync(prodPath, originalScript, token);

            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var window = shell.Window;
            var vm = shell.ViewModel;
            var sidebar = UiTestHost.FindRequiredDescendant<WorkbenchSidebarView>(window, "WorkbenchSidebar");
            var tree = UiTestHost.FindRequiredDescendant<TreeView>(sidebar, "SidebarExplorerTree");
            await vm.OpenFolderAsync(root.FullName, token);
            await ResizeAsync(180);

            IEnumerable<FileExplorerItemViewModel> entries = vm.FileExplorerItems;
            for (var level = 0; level < depth; level++)
            {
                var directory = Assert.Single(entries);
                await Dispatcher.UIThread.InvokeAsync(() => directory.IsExpanded = true);
                await UiTestHost.WaitForAsync(() => directory.LoadState == FileExplorerLoadState.Loaded);
                entries = directory.Children;
            }

            var devItem = Assert.Single(entries, item => item.FullPath == devPath);
            var prodItem = Assert.Single(entries, item => item.FullPath == prodPath);
            await UiTestHost.WaitForAsync(() => Labels(devItem).Any(IsLaidOut) && Labels(prodItem).Any(IsLaidOut));
            var devLabel = Assert.Single(Labels(devItem), IsLaidOut);
            var prodLabel = Assert.Single(Labels(prodItem), IsLaidOut);
            var devRow = Assert.IsType<TreeViewItem>(devLabel.FindAncestorOfType<TreeViewItem>());
            var prodRow = Assert.IsType<TreeViewItem>(prodLabel.FindAncestorOfType<TreeViewItem>());
            Assert.NotSame(devRow, prodRow);
            var marker = Assert.Single(devRow.GetVisualDescendants().OfType<TextBlock>(),
                block => block.Classes.Contains("explorer-dirty-marker"));
            var viewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(tree);
            var captureSnapshots = depth == 0 && qualifier.Length == 0;

            Assert.False(marker.IsEffectivelyVisible);
            AssertDistinctTrimmedNames();

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var center = new Point(devLabel.Bounds.Width / 2, devLabel.Bounds.Height / 2);
                var point = devLabel.TranslatePoint(center, window)!.Value;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
            });
            await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.SourcePath == devPath && devRow.IsSelected);
            var document = vm.SelectedDocument!;
            Assert.Equal(originalScript, document.Text);

            DocumentEditorView? editorView = null;
            await UiTestHost.WaitForAsync(() => (editorView = window.GetVisualDescendants().OfType<DocumentEditorView>()
                .FirstOrDefault(view => view.IsEffectivelyVisible && ReferenceEquals(view.DataContext, document))) is not null);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                Assert.True(editorView!.FocusEditor());
                var editor = UiTestHost.FindRequiredDescendant<TextEditor>(editorView);
                editor.CaretOffset = editor.Text.Length;
                window.KeyTextInput(edit);
            });
            await UiTestHost.WaitForAsync(() => IsLaidOut(marker));
            Assert.True(document.IsDirty);
            Assert.Equal(originalScript + edit, document.Text);
            AssertDirtyMarkerFits();
            AssertDistinctTrimmedNames();
            if (captureSnapshots)
            {
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-filename-trimming-180.png", shell.ContentRoot)));
            }

            await ResizeAsync(420);
            Assert.Equal(devName, RenderedText(devLabel));
            Assert.Equal(prodName, RenderedText(prodLabel));
            AssertDirtyMarkerFits();
            Assert.Same(devItem, tree.SelectedItem);
            Assert.True(devRow.IsSelected);
            Assert.False(prodRow.IsSelected);
            Assert.Same(document, vm.SelectedDocument);
            if (captureSnapshots)
            {
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-filename-trimming-420.png", shell.ContentRoot)));
            }

            async Task ResizeAsync(double width)
            {
                await Dispatcher.UIThread.InvokeAsync(() => window.SetSidebarPaneWidth(width));
                await UiTestHost.WaitForAsync(() => sidebar.Bounds.Width == width);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
            }

            IEnumerable<TextBlock> Labels(FileExplorerItemViewModel item) => tree.GetVisualDescendants().OfType<TextBlock>()
                .Where(block => block.Classes.Contains("explorer-item-name") && ReferenceEquals(block.DataContext, item));

            void AssertDistinctTrimmedNames()
            {
                AssertIdentity(devLabel, devName, devPath);
                AssertIdentity(prodLabel, prodName, prodPath);
                // At maximum indentation the dirty marker leaves room for only part of the suffix.
                var renderedDev = AssertTrimmedName(devLabel, depth == 0 ? qualifier + devSuffix : "ev.ps1");
                var renderedProd = AssertTrimmedName(prodLabel, depth == 0 ? qualifier + prodSuffix : "od.ps1");
                Assert.NotEqual(renderedDev, renderedProd);
            }

            string AssertTrimmedName(TextBlock label, string suffix)
            {
                var line = Assert.Single(label.TextLayout.TextLines);
                Assert.InRange(line.Width, 1, label.Bounds.Width + 0.5);
                var lineRight = label.TranslatePoint(new Point(line.Width, 0), viewport)!.Value.X;
                Assert.InRange(lineRight, 0, viewport.Bounds.Width + 0.5);
                var rendered = RenderedText(line);
                Assert.EndsWith(suffix, rendered, StringComparison.Ordinal);
                Assert.Contains("\u2026", rendered, StringComparison.Ordinal);
                return rendered;
            }

            void AssertDirtyMarkerFits()
            {
                Assert.True(IsLaidOut(marker));
                Assert.Equal("*", RenderedText(marker));
                var markerLeft = marker.TranslatePoint(default, viewport)!.Value.X;
                var nameRight = devLabel.TranslatePoint(new Point(devLabel.Bounds.Width, 0), viewport)!.Value.X;
                Assert.InRange(markerLeft, nameRight, viewport.Bounds.Width);
                Assert.InRange(markerLeft + marker.Bounds.Width, markerLeft, viewport.Bounds.Width + 0.5);
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static bool IsLaidOut(Control control) =>
        control.IsEffectivelyVisible && control.Bounds.Width > 0 && control.Bounds.Height > 0;

    private static void AssertIdentity(TextBlock label, string name, string path)
    {
        Assert.Equal(name, label.Text);
        Assert.Equal(path, ToolTip.GetTip(Assert.IsType<Grid>(label.GetVisualParent())));
    }

    private static string RenderedText(TextBlock label) => RenderedText(Assert.Single(label.TextLayout.TextLines));

    private static string RenderedText(TextLine line) => string.Concat(line.TextRuns
        .OfType<ShapedTextRun>().Select(run => run.Text.ToString()));
}
