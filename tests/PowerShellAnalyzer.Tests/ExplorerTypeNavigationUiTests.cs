using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerTypeNavigationUiTests
{
    [AvaloniaFact]
    public async Task TypingNarrowsAndCyclesVisibleRowsWithoutOpeningOrLoadingThem()
    {
        var root = Directory.CreateTempSubdirectory("psa-explorer-type-");
        try
        {
            var token = TestContext.Current.CancellationToken;
            var archive = root.CreateSubdirectory("archive");
            await File.WriteAllTextAsync(Path.Combine(archive.FullName, "hidden-match.ps1"), "'hidden'", token);
            var logs = root.CreateSubdirectory("logs");
            await File.WriteAllTextAsync(Path.Combine(logs.FullName, "today.ps1"), "'today'", token);
            await File.WriteAllTextAsync(Path.Combine(logs.FullName, "tomorrow.ps1"), "'tomorrow'", token);
            foreach (var name in Enumerable.Range(0, 35).Select(index => $"metric-{index:D2}.ps1")
                         .Concat(["release-notes.ps1", "report-current.ps1"]))
            {
                await File.WriteAllTextAsync(Path.Combine(root.FullName, name), $"'{name}'", token);
            }

            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var window = shell.Window;
            window.Width = 800;
            window.Height = 580;
            window.SetSidebarPaneWidth(180);
            var vm = shell.ViewModel;
            await vm.OpenFolderAsync(root.FullName, token);
            var original = Assert.Single(vm.Documents);
            var tree = UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree");
            var sidebar = UiTestHost.FindRequiredDescendant<WorkbenchSidebarView>(window, "WorkbenchSidebar");
            var viewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(tree);
            sidebar.FocusExplorer(vm);
            await UiTestHost.WaitForAsync(() => SelectedName() == "archive" && tree.IsKeyboardFocusWithin);

            window.KeyTextInput("r");
            Assert.Equal("release-notes.ps1", SelectedName());
            window.KeyTextInput("e");
            window.KeyTextInput("p");
            Assert.Equal("report-current.ps1", SelectedName());
            await UiTestHost.WaitForAsync(() => SelectedInViewport("report-current.ps1"));
            Assert.Same(original, vm.SelectedDocument);
            Assert.Single(vm.Documents);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-type-navigation-180.png", shell.ContentRoot)));

            window.KeyTextInput("m");
            Assert.Equal("metric-00.ps1", SelectedName());
            window.KeyTextInput("m");
            Assert.Equal("metric-01.ps1", SelectedName());
            window.KeyTextInput("hidden");
            Assert.Equal("metric-01.ps1", SelectedName());
            Assert.Equal(FileExplorerLoadState.NotLoaded, vm.FileExplorerItems.Single(item => item.Name == "archive").LoadState);

            window.KeyTextInput("lo");
            Assert.Equal("logs", SelectedName());
            var directory = vm.FileExplorerItems.Single(item => item.Name == "logs");
            Assert.Equal(FileExplorerLoadState.NotLoaded, directory.LoadState);
            Assert.False(directory.IsExpanded);
            Press(Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => directory.IsExpanded && directory.Children.Any(item => item.Name == "today.ps1"));
            Assert.Same(original, vm.SelectedDocument);
            await UiTestHost.WaitForAsync(() => tree.GetVisualDescendants().OfType<TreeViewItem>().Any(row =>
                row.DataContext is FileExplorerItemViewModel { Name: "tomorrow.ps1" } && row.Bounds.Height > 0));
            window.KeyTextInput("t");
            Assert.Equal("today.ps1", SelectedName());
            window.KeyTextInput("t");
            Assert.Equal("tomorrow.ps1", SelectedName());

            window.KeyTextInput("report");
            Assert.Equal("report-current.ps1", SelectedName());
            Press(Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.SourcePath == Path.Combine(root.FullName, "report-current.ps1"));
            Assert.Equal(2, vm.Documents.Count);

            string? SelectedName() => vm.SelectedFileExplorerItem?.Name;
            bool SelectedInViewport(string name) => tree.GetVisualDescendants().OfType<TreeViewItem>()
                .Any(row => row.DataContext is FileExplorerItemViewModel item && item.Name == name && row.IsSelected &&
                    row.IsKeyboardFocusWithin && row.TranslatePoint(default, viewport) is { Y: >= -1 } point &&
                    point.Y + row.Bounds.Height <= viewport.Bounds.Height + 1);
            void Press(Key key, PhysicalKey physical)
            {
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                window.KeyRelease(key, RawInputModifiers.None, physical, null);
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task ExplorerPrefixIsRetiredWhenTheEditorTakesFocus()
    {
        var root = Directory.CreateTempSubdirectory("psa-explorer-type-focus-");
        try
        {
            var token = TestContext.Current.CancellationToken;
            foreach (var name in new[] { "alpha.ps1", "pipeline.ps1", "release.ps1", "report.ps1" })
            {
                await File.WriteAllTextAsync(Path.Combine(root.FullName, name), $"'{name}'", token);
            }

            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var vm = shell.ViewModel;
            var window = shell.Window;
            await vm.OpenFolderAsync(root.FullName, token);
            var sidebar = UiTestHost.FindRequiredDescendant<WorkbenchSidebarView>(window, "WorkbenchSidebar");
            var tree = UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree");
            var editorArea = UiTestHost.FindRequiredDescendant<DocumentAreaView>(window, "DocumentArea");
            var document = Assert.Single(vm.Documents);
            var before = document.Text;
            sidebar.FocusExplorer(vm);
            await UiTestHost.WaitForAsync(() => tree.IsKeyboardFocusWithin);
            window.KeyTextInput("re");
            Assert.Equal("release.ps1", vm.SelectedFileExplorerItem?.Name);

            Assert.True(editorArea.FocusActiveEditor());
            Assert.False(tree.IsKeyboardFocusWithin);
            sidebar.FocusExplorer(vm);
            Assert.True(tree.IsKeyboardFocusWithin);
            Assert.Equal("release.ps1", vm.SelectedFileExplorerItem?.Name);
            window.KeyTextInput("p");
            Assert.Equal("pipeline.ps1", vm.SelectedFileExplorerItem?.Name);
            Assert.Equal(before, document.Text);
            Assert.Same(document, Assert.Single(vm.Documents));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
