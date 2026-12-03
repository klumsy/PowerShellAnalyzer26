using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ExplorerVisibilityUiTests
{
    [AvaloniaFact]
    public async Task ExplorerViewOptionsHideRowsWithoutLosingDraftsDisclosureOrAnExplicitCopy()
    {
        using var fixture = new Workspace();
        var source = fixture.Folder("Survey");
        var destination = fixture.Folder("Reports");
        var build = fixture.Folder("Survey/bin");
        var unseen = fixture.Folder("Survey/Readings");
        var hidden = fixture.Write("Survey/.calibration.ps1", "'stored calibration'");
        var generated = fixture.Write("Survey/bin/Sample.ps1", "'generated'");
        fixture.Write("Survey/Readings/relay.ps1");
        fixture.Write("Survey/Readings/.notes.ps1");
        fixture.Write(".DS_Store");
        fixture.Folder(".git");
        fixture.Folder("TestResults");
        fixture.Write("Workspace.psd1");
        var token = TestContext.Current.CancellationToken;
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        window.Width = 980;
        window.Height = 720;
        window.SetSidebarPaneWidth(180);
        await vm.OpenFolderAsync(fixture.Root, token);
        Assert.Equal(fixture.Root, vm.WorkspaceFolderPath);
        await vm.OpenDocumentFromPathAsync(hidden, token);
        var draft = vm.SelectedDocument!;
        draft.Text = "'unsaved calibration'";
        var folder = Assert.Single(vm.FileExplorerItems, item => item.FullPath == source);
        folder.IsExpanded = true;
        await UiTestHost.WaitForAsync(() => folder.ChildrenLoaded);
        var bin = Assert.Single(folder.Children, item => item.FullPath == build);
        bin.IsExpanded = true;
        await UiTestHost.WaitForAsync(() => bin.ChildrenLoaded);
        var hiddenRow = Assert.Single(folder.Children, item => item.FullPath == hidden);
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree");
        tree.SelectedItem = hiddenRow;
        Assert.True(vm.StageExplorerTransfer(hiddenRow, cut: false));
        Assert.True(vm.CaptureExplorerRow(hiddenRow)?.IsCurrent());
        var pending = vm.CaptureExplorerRow(hiddenRow)!.Value.IsCurrent;

        var button = UiTestHost.FindRequiredDescendant<Button>(window, "ExplorerViewOptionsButton");
        var flyout = Assert.IsType<Flyout>(button.Flyout);
        await UiTestHost.WaitForAsync(() => button.Bounds.Width >= 22 && button.IsEffectivelyVisible);
        var heading = UiTestHost.FindRequiredDescendant<TextBlock>(window, "ExplorerHeading");
        var title = new TextBlock { Text = heading.Text, FontSize = heading.FontSize, FontWeight = heading.FontWeight, FontFamily = heading.FontFamily };
        title.Measure(Size.Infinity);
        Assert.True(heading.Bounds.Width >= title.DesiredSize.Width, $"Explorer title: {heading.Bounds.Width} < {title.DesiredSize.Width}.");
        var pathLabel = UiTestHost.FindRequiredDescendant<TextBlock>(window, "ExplorerWorkspacePath");
        Assert.Equal("Relay", pathLabel.Text);
        Assert.Equal(fixture.Root, ToolTip.GetTip(pathLabel));
        Click(button);
        var panel = Assert.IsType<StackPanel>(flyout.Content);
        await UiTestHost.WaitForAsync(() => flyout.IsOpen && panel.IsEffectivelyVisible);
        var hideHidden = UiTestHost.FindRequiredDescendant<CheckBox>(panel, "ExplorerHideHiddenCheckBox");
        var hideBuild = UiTestHost.FindRequiredDescendant<CheckBox>(panel, "ExplorerHideBuildCheckBox");
        Click(hideHidden);
        Click(hideBuild);
        await UiTestHost.WaitForAsync(() => vm.IsExplorerFiltered && vm.HideExplorerBuildFolders &&
            FindRow(tree, folder) is not null && FindRow(tree, hiddenRow) is null && FindRow(tree, bin) is null);
        Assert.Same(folder, vm.SelectedFileExplorerItem);
        Assert.Same(folder, tree.SelectedItem);
        Assert.False(pending());
        Assert.Null(vm.CaptureExplorerRow(hiddenRow));
        Assert.False(vm.StageExplorerTransfer(hiddenRow, cut: true));
        Assert.Same(draft, vm.SelectedDocument);
        Assert.True(folder.IsExpanded);
        Assert.True(bin.IsExpanded);
        Assert.Equal(new[] { "Reports", "Survey", "Workspace.psd1" }, vm.VisibleFileExplorerItems.Select(item => item.Name));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "explorer-view-options-filtered.png", shell.ContentRoot)));
        PressEscape(panel);

        await vm.RevealActiveFileInExplorerCommand.ExecuteAsync(null);
        Assert.Equal(MainWindowViewModel.ExplorerEntryHiddenMessage, vm.StatusText);
        Assert.Same(folder, vm.SelectedFileExplorerItem);
        var readings = Assert.Single(folder.Children, item => item.FullPath == unseen);
        readings.IsExpanded = true;
        await UiTestHost.WaitForAsync(() => readings.ChildrenLoaded);
        Assert.Equal(new[] { "relay.ps1" }, readings.VisibleChildren.Select(item => item.Name));
        Assert.Equal(2, readings.Children.Count);

        var reports = Assert.Single(vm.FileExplorerItems, item => item.FullPath == destination);
        var paste = vm.CaptureExplorerPaste(reports);
        Assert.NotNull(paste);
        await paste();
        var copied = Path.Combine(destination, ".calibration.ps1");
        Assert.Equal("'stored calibration'", await File.ReadAllTextAsync(copied, token));
        Assert.Equal("'stored calibration'", await File.ReadAllTextAsync(hidden, token));
        Assert.Equal("'unsaved calibration'", draft.Text);

        flyout.ShowAt(button);
        await UiTestHost.WaitForAsync(() => flyout.IsOpen);
        Click(UiTestHost.FindRequiredDescendant<Button>(panel, "ExplorerShowAllButton"));
        await UiTestHost.WaitForAsync(() => !flyout.IsOpen && FindRow(tree, hiddenRow) is not null &&
            FindRow(tree, bin) is not null && FindRow(tree, bin.Children.First(item => item.FullPath == generated)) is not null);
        Assert.False(vm.IsExplorerFiltered);
        Assert.False(pending());
        Assert.Same(draft, vm.SelectedDocument);
        Assert.True(draft.IsDirty);
        Assert.DoesNotContain(vm.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);

        static void PressEscape(Control control)
        {
            var top = TopLevel.GetTopLevel(control)!;
            top.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            top.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        }
    }

    [AvaloniaFact]
    public async Task AnEntirelyFilteredRootOffersOneKeyboardActionToRestoreItsEntries()
    {
        using var fixture = new Workspace();
        fixture.Folder("obj");
        fixture.Write(".notes.ps1");
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var (window, vm) = (shell.Window, shell.ViewModel);
        await vm.OpenFolderAsync(fixture.Root, TestContext.Current.CancellationToken);
        vm.HideExplorerHiddenItems = vm.HideExplorerBuildFolders = true;
        var show = UiTestHost.FindRequiredDescendant<Button>(window, "ExplorerEmptyShowAllButton");
        await UiTestHost.WaitForAsync(() => show.IsEffectivelyVisible);
        Assert.Empty(vm.VisibleFileExplorerItems);
        Assert.True(show.Focus());
        window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        var tree = UiTestHost.FindRequiredDescendant<TreeView>(window, "SidebarExplorerTree");
        await UiTestHost.WaitForAsync(() => !show.IsEffectivelyVisible && tree.IsKeyboardFocusWithin);
        Assert.Equal(2, tree.ItemCount);

        vm.IsFileExplorerVisible = false;
        vm.ShowDocumentMap = true;
        window.FindControl<MenuItem>("ExplorerViewOptionsMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var options = UiTestHost.FindRequiredDescendant<Button>(window, "ExplorerViewOptionsButton");
        var flyout = Assert.IsType<Flyout>(options.Flyout);
        await UiTestHost.WaitForAsync(() => vm.IsFileExplorerVisible && !vm.ShowDocumentMap && flyout.IsOpen);
        flyout.Hide();
    }

    private static TreeViewItem? FindRow(TreeView tree, FileExplorerItemViewModel item) =>
        tree.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(row => row.IsEffectivelyVisible && ReferenceEquals(row.DataContext, item));

    private static void Click(Control control)
    {
        var top = TopLevel.GetTopLevel(control)!;
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), top)!.Value;
        top.MouseDown(point, MouseButton.Left);
        top.MouseUp(point, MouseButton.Left);
    }

    private sealed class Workspace : IDisposable
    {
        private readonly DirectoryInfo _parent = Directory.CreateTempSubdirectory("psa-explorer-view-");
        public Workspace() => Root = _parent.CreateSubdirectory("Relay").FullName;
        public string Root { get; }
        public string Folder(string path) => Directory.CreateDirectory(Path.Combine(Root, path)).FullName;
        public string Write(string name, string text = "'fixture'")
        {
            var path = Path.Combine(Root, name);
            File.WriteAllText(path, text);
            return path;
        }

        public void Dispose() => _parent.Delete(recursive: true);
    }
}
