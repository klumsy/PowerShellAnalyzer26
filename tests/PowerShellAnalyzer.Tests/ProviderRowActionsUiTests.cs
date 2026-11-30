using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ProviderRowActionsUiTests
{
    private const string FileSystemPrefix = @"Microsoft.PowerShell.Core\FileSystem::";
    private const string AliasPath = @"Microsoft.PowerShell.Core\Alias::";
    private const string DriveName = "AExact";

    [AvaloniaFact]
    public async Task TreeCopiesThePointerOrFocusedRowWithoutSelectingOrLoadingIt()
    {
        using var folder = new TemporaryProviderFolder();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var (runspace, drive, workspace) = await MountAsync(shell, folder);
        var tree = workspace.FindControl<TreeDataGrid>("ProviderTreeGrid")!;
        var source = runspace.ProviderTreeSource!;
        var alias = Assert.Single(runspace.ProviderItems, item => item.Name == "Alias");
        var aliasLabel = await TreeLabelAsync(tree, alias);
        var aliasRow = aliasLabel.FindAncestorOfType<TreeDataGridRow>()!;
        var inspection = runspace.SelectedInspectorTarget;
        var detail = runspace.ProviderSelectionDetailText;
        var status = vm.StatusText;
        var load = alias.LoadRequestVersion;
        var children = runspace.ProviderChildren.ToArray();

        var point = WindowPoint(aliasLabel);
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Right);
        AssertUnchanged();
        window.MouseUp(point, MouseButton.Right);
        var menu = await OpenMenuAsync(tree);
        Assert.Same(menu, aliasRow.ContextMenu);
        AssertUnchanged();
        await CopyFromMenuAsync(menu, "Copy Path", window.Clipboard!, AliasPath);
        AssertUnchanged();

        Assert.True(aliasRow.TryGetCell(0)!.Focus(NavigationMethod.Tab));
        Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        menu = await OpenMenuAsync(tree);
        await window.Clipboard!.SetTextAsync("keyboard");
        var item = Assert.Single(menu.Items.OfType<MenuItem>());
        Assert.True(item.Focus());
        Press((TopLevel)TopLevel.GetTopLevel(item)!, Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => !menu.IsOpen);
        Assert.Equal(AliasPath, await window.Clipboard!.TryGetTextAsync());
        AssertUnchanged();

        var driveLabel = await TreeLabelAsync(tree, drive);
        var drivePath = Assert.IsType<string>(drive.LiteralProviderPath);
        Assert.StartsWith(FileSystemPrefix, drivePath, StringComparison.Ordinal);
        Assert.Equal(folder.Root, Path.TrimEndingDirectorySeparator(drivePath[FileSystemPrefix.Length..]));
        Assert.True(driveLabel.FindAncestorOfType<TreeDataGridRow>()!.TryGetCell(0)!.Focus());
        Press(window, Key.C, PhysicalKey.C, RawInputModifiers.Control);
        Assert.Equal(drivePath, await window.Clipboard!.TryGetTextAsync());
        AssertUnchanged();

        RightClick(driveLabel);
        var retired = await OpenMenuAsync(tree);
        var retiredAction = Assert.Single(retired.Items.OfType<MenuItem>());
        await vm.RefreshProvidersCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !retired.IsOpen && !ReferenceEquals(runspace.ProviderTreeSource, source));
        await AssertRetiredAsync(window.Clipboard!, retiredAction);

        void AssertUnchanged()
        {
            Assert.Same(drive, source.RowSelection!.SelectedItem);
            Assert.Same(drive, runspace.SelectedProvider);
            Assert.Same(inspection, runspace.SelectedInspectorTarget);
            Assert.Equal(detail, runspace.ProviderSelectionDetailText);
            Assert.Equal(status, vm.StatusText);
            Assert.Equal(load, alias.LoadRequestVersion);
            Assert.False(alias.IsExpanded || alias.HasLoadedChildren);
            Assert.Equal(children, runspace.ProviderChildren);
            Assert.Single(vm.Documents);
        }
    }

    [AvaloniaFact]
    public async Task ChildrenCopiesExactLiteralPathAndCapturedTsvAtTheMinimumDetailsClamp()
    {
        using var folder = new TemporaryProviderFolder();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var (runspace, drive, workspace) = await MountAsync(shell, folder);
        var pane = workspace.FindControl<Grid>("ProviderExplorerPane")!;
        var splitter = workspace.FindControl<GridSplitter>("ProviderExplorerSplitter")!;
        var tabs = workspace.FindControl<TabControl>("ProviderDetailsTabs")!;
        var tree = workspace.FindControl<TreeDataGrid>("ProviderTreeGrid")!;
        var grid = workspace.FindControl<DataGrid>("ProviderChildGrid")!;
        var alpha = Assert.Single(runspace.ProviderChildren, item => item.Name == "Alpha.ps1");
        var exact = Assert.Single(runspace.ProviderChildren, item => item.Name == folder.ExactName);
        var grip = WindowPoint(splitter);
        window.MouseMove(grip);
        window.MouseDown(grip, MouseButton.Left);
        window.MouseMove(grip + new Vector(100, 0), RawInputModifiers.LeftMouseButton);
        window.MouseUp(grip + new Vector(100, 0), MouseButton.Left);
        await UiTestHost.WaitForAsync(() => Math.Abs(pane.ColumnDefinitions[2].ActualWidth - 120) <= 0.5);
        Click(Assert.IsType<TabItem>(tabs.Items[1]));
        var alphaLabel = await ChildLabelAsync(grid, alpha);
        Click(alphaLabel);
        await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedProviderChild, alpha) &&
            runspace.SelectedInspectorTarget?.DetailText == alpha.DisplayPath);
        var inspection = runspace.SelectedInspectorTarget;
        var status = runspace.ProviderChildrenStatusText;
        var load = drive.LoadRequestVersion;
        var exactLabel = await ChildLabelAsync(grid, exact);
        var exactPath = FileSystemPrefix + Path.Combine(folder.Root, folder.ExactName);

        RightClick(exactLabel);
        var menu = await OpenMenuAsync(grid);
        Assert.Same(menu, exactLabel.FindAncestorOfType<DataGridRow>()!.ContextMenu);
        AssertUnchanged();
        await CopyFromMenuAsync(menu, "Copy Path", window.Clipboard!, exactPath);
        AssertUnchanged();

        var changedPath = Path.Combine(folder.Root, folder.ExactName);
        await File.AppendAllTextAsync(changedPath, " updated after capture", TestContext.Current.CancellationToken);
        var changedLength = new FileInfo(changedPath).Length;
        RightClick(exactLabel);
        menu = await OpenMenuAsync(grid);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "provider-children-row-copy-700x560.png", shell.ContentRoot)));
        var escapedName = folder.ExactName.Contains('"') ? "\"" + folder.ExactName.Replace("\"", "\"\"") + "\"" : folder.ExactName;
        var date = folder.Stamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture);
        await CopyFromMenuAsync(menu, "Copy Row", window.Clipboard!, $"{escapedName}\t10\t{date}\tLeaf");
        AssertUnchanged();

        Click(alphaLabel);
        Press(window, Key.C, PhysicalKey.C, RawInputModifiers.Meta);
        Assert.Equal($"Alpha.ps1\t3\t{date}\tLeaf", await window.Clipboard!.TryGetTextAsync());
        Press(window, Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        menu = await OpenMenuAsync(grid);
        await CopyFromMenuAsync(menu, "Copy Path", window.Clipboard!, FileSystemPrefix + Path.Combine(folder.Root, alpha.Name));
        AssertUnchanged();

        RightClick(exactLabel);
        var previousTab = await OpenMenuAsync(grid);
        var previousTabAction = FindAction(previousTab, "Copy Row");
        tabs.SelectedIndex = 0;
        tabs.SelectedIndex = 1;
        await UiTestHost.WaitForAsync(() => !previousTab.IsOpen && grid.IsEffectivelyVisible);
        await AssertRetiredAsync(window.Clipboard!, previousTabAction);
        AssertUnchanged();

        exactLabel = await ChildLabelAsync(grid, exact);
        RightClick(exactLabel);
        var retired = await OpenMenuAsync(grid);
        var retiredAction = FindAction(retired, "Copy Path");
        await vm.ReloadSelectedProviderCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !retired.IsOpen && runspace.ProviderChildren.Count == 2 &&
            !runspace.ProviderChildren.Contains(exact));
        Assert.Equal(changedLength, Assert.Single(runspace.ProviderChildren, child => child.Name == exact.Name).SizeBytes);
        await AssertRetiredAsync(window.Clipboard!, retiredAction);

        void AssertUnchanged()
        {
            Assert.Same(drive, tree.RowSelection!.SelectedItem);
            Assert.Same(drive, runspace.SelectedProvider);
            Assert.Same(alpha, runspace.SelectedProviderChild);
            Assert.Same(alpha, grid.SelectedItem);
            Assert.Same(inspection, runspace.SelectedInspectorTarget);
            Assert.Equal(status, runspace.ProviderChildrenStatusText);
            Assert.Equal(load, drive.LoadRequestVersion);
            Assert.False(drive.IsExpanded);
            Assert.Equal(new[] { alpha, exact }, runspace.ProviderChildren);
            Assert.Single(vm.Documents);
        }
    }

    private static async Task<(RunspaceTabViewModel Runspace, ProviderItemViewModel Drive, RunspaceWorkspaceView Workspace)>
        MountAsync(UiShellHandle shell, TemporaryProviderFolder folder)
    {
        var vm = shell.ViewModel;
        var window = shell.Window;
        var runspace = Assert.Single(vm.Runspaces);
        window.Width = 700;
        window.Height = 560;
        window.SetSidebarPaneWidth(180);
        window.SetInspectorPaneWidth(220);
        runspace.CommandText = $"New-PSDrive -Name {DriveName} -PSProvider FileSystem -Root '{folder.Root.Replace("'", "''")}' -Scope Global | Out-Null";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        await vm.RefreshProvidersCommand.ExecuteAsync(null);
        var drive = Assert.Single(runspace.ProviderItems, item => item.Name == DriveName);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ProviderExplorer;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var tree = workspace.FindControl<TreeDataGrid>("ProviderTreeGrid")!;
        await UiTestHost.WaitForAsync(() => window.ClientSize == new Size(700, 560) && tree.IsEffectivelyVisible);
        Click(await TreeLabelAsync(tree, drive));
        await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedProvider, drive) &&
            runspace.ProviderChildren.Count == 2 && runspace.SelectedInspectorTarget is not null);
        return (runspace, drive, workspace);
    }

    private static async Task<TextBlock> TreeLabelAsync(TreeDataGrid tree, ProviderItemViewModel item)
    {
        TextBlock? label = null;
        await UiTestHost.WaitForAsync(() => (label = tree.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text =>
            text.IsEffectivelyVisible && text.Bounds.Width > 0 && text.Text == item.Name &&
            ReferenceEquals(text.FindAncestorOfType<TreeDataGridRow>()?.Model, item))) is not null);
        return label!;
    }

    private static async Task<TextBlock> ChildLabelAsync(DataGrid grid, ProviderItemViewModel item)
    {
        TextBlock? label = null;
        await UiTestHost.WaitForAsync(() => (label = grid.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(text =>
            text.IsEffectivelyVisible && text.Bounds.Width > 0 && text.Text == item.Name &&
            ReferenceEquals(text.FindAncestorOfType<DataGridRow>()?.DataContext, item))) is not null);
        return label!;
    }

    private static async Task<ContextMenu> OpenMenuAsync(Control grid)
    {
        ContextMenu? menu = null;
        await UiTestHost.WaitForAsync(() => (menu = grid.GetSelfAndVisualDescendants().OfType<Control>()
            .Select(control => control.ContextMenu).FirstOrDefault(candidate => candidate?.IsOpen == true)) is not null);
        return menu!;
    }

    private static MenuItem FindAction(ContextMenu menu, string label) =>
        Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, label));

    private static async Task CopyFromMenuAsync(ContextMenu menu, string label, IClipboard clipboard, string expected)
    {
        await clipboard.SetTextAsync("before copy");
        var action = FindAction(menu, label);
        await UiTestHost.WaitForAsync(() => action.Bounds.Width > 0);
        Click(action);
        await UiTestHost.WaitForAsync(() => !menu.IsOpen);
        Assert.Equal(expected, await clipboard.TryGetTextAsync());
    }

    private static async Task AssertRetiredAsync(IClipboard clipboard, MenuItem retiredAction)
    {
        await clipboard.SetTextAsync("not replaced");
        retiredAction.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal("not replaced", await clipboard.TryGetTextAsync());
    }

    private static Point WindowPoint(Control control)
    {
        var host = TopLevel.GetTopLevel(control)!;
        return control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), host)!.Value;
    }

    private static void RightClick(Control control) => Click(control, MouseButton.Right);

    private static void Click(Control control, MouseButton button = MouseButton.Left)
    {
        var host = TopLevel.GetTopLevel(control)!;
        var point = WindowPoint(control);
        host.MouseMove(point);
        host.MouseDown(point, button);
        host.MouseUp(point, button);
    }

    private static void Press(TopLevel host, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        host.KeyPress(key, modifiers, physicalKey, null);
        host.KeyRelease(key, modifiers, physicalKey, null);
    }

    private sealed class TemporaryProviderFolder : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-provider-copy-[root]'-");
        public string Root => _directory.FullName;
        public string ExactName { get; } = OperatingSystem.IsWindows() ? "B[1]'.ps1" : "B[1]'\".ps1";
        public DateTime Stamp { get; } = new(2024, 4, 16, 12, 34, 0, DateTimeKind.Utc);

        public TemporaryProviderFolder()
        {
            Create("Alpha.ps1", "123");
            Create(ExactName, "1234567890");
        }

        private void Create(string name, string text)
        {
            var path = Path.Combine(Root, name);
            File.WriteAllText(path, text);
            File.SetLastWriteTimeUtc(path, Stamp);
        }

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
