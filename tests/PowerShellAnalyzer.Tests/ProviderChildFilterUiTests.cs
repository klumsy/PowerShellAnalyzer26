using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ProviderChildFilterUiTests
{
    [AvaloniaFact]
    public async Task FilterKeepsSortAndProviderLocationAndSurvivesRunspaceSwitchAndReload()
    {
        var folder = Directory.CreateTempSubdirectory("psa-provider-child-filter-");
        try
        {
            var token = TestContext.Current.CancellationToken;
            folder.CreateSubdirectory("Harbor Stations");
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "Harbor-Beacon.ps1"), "# relay survey", token);
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "Harbor-Zulu.ps1"), "# signal checks", token);
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "West-Logs.ps1"), "# weekly logs", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var window = shell.Window;
            window.Width = 1200;
            window.Height = 915;
            var vm = shell.ViewModel;
            var runspace = vm.SelectedRunspace!;
            var drive = await MountAsync(vm, runspace, folder, 4);
            var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
            var tabs = workspace.FindControl<TabControl>("ProviderDetailsTabs")!;
            var tree = workspace.FindControl<TreeDataGrid>("ProviderTreeGrid")!;
            var grid = workspace.FindControl<DataGrid>("ProviderChildGrid")!;
            var button = workspace.FindControl<Button>("ProviderChildFilterButton")!;
            var input = workspace.FindControl<TextBox>("ProviderChildFilterInput")!;
            var count = workspace.FindControl<TextBlock>("ProviderChildFilterCount")!;
            var originalLocation = runspace.CurrentLocationPath;
            var transcriptCount = runspace.TranscriptBlocks.Count;

            await UiTestHost.WaitForAsync(() => button.IsEffectivelyVisible && button.Bounds.Width > 0);
            var childrenTab = Assert.IsType<TabItem>(tabs.Items[1]);
            Assert.True(BoundsInWindow(childrenTab, window).Right <= BoundsInWindow(button, window).Left);
            Click(window, button);
            await UiTestHost.WaitForAsync(() => input.IsFocused && grid.IsEffectivelyVisible);
            Assert.Equal("4/4", count.Text);
            Assert.Same(runspace.ProviderChildrenView, grid.ItemsSource);
            var header = grid.GetVisualDescendants().OfType<DataGridColumnHeader>().First(cell => Equals(cell.Content, "Name"));
            Click(window, header);
            Click(window, header);
            await UiTestHost.WaitForAsync(() => VisibleNames(runspace).FirstOrDefault() == "West-Logs.ps1");
            Click(window, await FindChildAsync(grid, "West-Logs.ps1"));
            Assert.Equal("West-Logs.ps1", runspace.SelectedProviderChild?.Name);

            Press(window, Key.F, PhysicalKey.F, RawInputModifiers.Control);
            await UiTestHost.WaitForAsync(() => input.IsFocused);
            window.KeyTextInput("harbor");
            await UiTestHost.WaitForAsync(() => count.Text == "3/4" && runspace.SelectedProviderChild is null);
            Assert.Equal(["Harbor-Zulu.ps1", "Harbor-Beacon.ps1", "Harbor Stations"], VisibleNames(runspace));
            Assert.Equal(4, runspace.ProviderChildren.Count);
            Assert.Same(drive, runspace.SelectedProvider);
            Assert.Same(drive, runspace.ProviderTreeSource!.RowSelection!.SelectedItem);
            Assert.Equal(originalLocation, runspace.CurrentLocationPath);
            Assert.Equal(transcriptCount, runspace.TranscriptBlocks.Count);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "provider-filter-children.png", shell.ContentRoot)));

            Press(window, Key.Down, PhysicalKey.ArrowDown);
            await UiTestHost.WaitForAsync(() => grid.IsKeyboardFocusWithin && runspace.SelectedProviderChild?.Name == "Harbor-Zulu.ps1");
            Assert.Single(vm.Documents);

            var captured = runspace.ProviderChildrenView;
            await vm.NewRunspaceCommand.ExecuteAsync(null);
            var peer = vm.SelectedRunspace!;
            Assert.NotSame(captured, peer.ProviderChildrenView);
            Assert.False(peer.IsProviderChildFilterOpen);
            Assert.Equal(string.Empty, peer.ProviderChildFilterText);
            vm.SelectedRunspace = runspace;
            await UiTestHost.WaitForAsync(() => input.IsEffectivelyVisible && ReferenceEquals(grid.ItemsSource, captured));
            Assert.Equal("harbor", input.Text);
            Assert.Equal("3/4", count.Text);

            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "Harbor-Aster.ps1"), "# fresh relay", token);
            await vm.ReloadSelectedProviderCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => count.Text == "4/5");
            Assert.Equal(["Harbor-Zulu.ps1", "Harbor-Beacon.ps1", "Harbor-Aster.ps1", "Harbor Stations"], VisibleNames(runspace));

            var folderItem = Assert.Single(runspace.ProviderChildren, item => item.Name == "Harbor Stations");
            grid.ScrollIntoView(folderItem, null);
            var folderRow = await FindChildAsync(grid, "Harbor Stations");
            var folderLabel = folderRow.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == "Harbor Stations");
            await UiTestHost.WaitForAsync(() => ReferenceEquals(folderRow,
                (window.InputHitTest(BoundsInWindow(folderLabel, window).Center) as Visual)?.FindAncestorOfType<DataGridRow>()));
            Click(window, folderLabel);
            Assert.Same(folderItem, runspace.SelectedProviderChild);
            Assert.True(grid.IsKeyboardFocusWithin);
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.Same(folderItem, runspace.SelectedProvider);
            await UiTestHost.WaitForAsync(() => !input.IsEffectivelyVisible);
            Assert.Equal(string.Empty, runspace.ProviderChildFilterText);
            Assert.Equal(originalLocation, runspace.CurrentLocationPath);
            Assert.Same(runspace.SelectedProvider, runspace.ProviderTreeSource!.RowSelection!.SelectedItem);
            Assert.True(tree.IsEffectivelyVisible);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task NarrowFilterOpensFromTheRowMenuAndRetiresActionsWhenARowIsHidden()
    {
        var folder = Directory.CreateTempSubdirectory("psa-provider-filter-narrow-");
        try
        {
            folder.CreateSubdirectory("Alpine");
            folder.CreateSubdirectory("Bay");
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var (window, vm) = (shell.Window, shell.ViewModel);
            window.Width = 700;
            window.Height = 630;
            vm.IsFileExplorerVisible = true;
            vm.IsPropertyPaneVisible = true;
            window.SetSidebarPaneWidth(180);
            window.SetInspectorPaneWidth(220);
            var runspace = vm.SelectedRunspace!;
            await MountAsync(vm, runspace, folder, 2);
            var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
            var tabs = workspace.FindControl<TabControl>("ProviderDetailsTabs")!;
            var grid = workspace.FindControl<DataGrid>("ProviderChildGrid")!;
            var input = workspace.FindControl<TextBox>("ProviderChildFilterInput")!;
            var count = workspace.FindControl<TextBlock>("ProviderChildFilterCount")!;
            tabs.SelectedIndex = 1;
            var alpine = await FindChildAsync(grid, "Alpine");
            Click(window, alpine, MouseButton.Right);
            await UiTestHost.WaitForAsync(() => alpine.ContextMenu?.IsOpen == true);
            var filter = Assert.Single(alpine.ContextMenu!.Items.OfType<MenuItem>(), item => Equals(item.Header, "Filter Children"));
            await UiTestHost.WaitForAsync(() => filter.Bounds.Width > 0);
            Click(TopLevel.GetTopLevel(filter)!, filter);
            await UiTestHost.WaitForAsync(() => input.IsFocused);
            Assert.True(BoundsInWindow(input, window).Right <= BoundsInWindow(count, window).Left);
            window.KeyTextInput("alpine");
            await UiTestHost.WaitForAsync(() => count.Text == "1/2");
            alpine = await FindChildAsync(grid, "Alpine");
            Click(window, alpine, MouseButton.Right);
            await UiTestHost.WaitForAsync(() => alpine.ContextMenu?.IsOpen == true);
            var menu = alpine.ContextMenu!;
            var retiredCopy = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Copy Path"));
            var clipboard = window.Clipboard!;
            await clipboard.SetTextAsync("before");
            runspace.ProviderChildFilterText = "not found";
            await UiTestHost.WaitForAsync(() => count.Text == "0/2" && !menu.IsOpen);
            retiredCopy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal("before", await clipboard.TryGetTextAsync());
            Assert.Null(runspace.SelectedProviderChild);

            Assert.True(input.Focus());
            Press(window, Key.Escape, PhysicalKey.Escape);
            await UiTestHost.WaitForAsync(() => !input.IsEffectivelyVisible && grid.IsKeyboardFocusWithin);
            Assert.Equal(["Alpine", "Bay"], VisibleNames(runspace).Order(StringComparer.Ordinal));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static async Task<ProviderItemViewModel> MountAsync(MainWindowViewModel vm, RunspaceTabViewModel runspace,
        DirectoryInfo folder, int count)
    {
        runspace.CommandText = $"New-PSDrive -Name Survey -PSProvider FileSystem -Root '{folder.FullName.Replace("'", "''", StringComparison.Ordinal)}' -Scope Global | Out-Null";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        await vm.RefreshProvidersCommand.ExecuteAsync(null);
        var drive = Assert.Single(runspace.ProviderItems, item => item.Name == "Survey");
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ProviderExplorer;
        runspace.ProviderTreeSource!.RowSelection!.Select(runspace.ProviderItems.IndexOf(drive));
        await UiTestHost.WaitForAsync(() => runspace.ProviderChildren.Count == count);
        return drive;
    }

    private static IEnumerable<string> VisibleNames(RunspaceTabViewModel runspace) =>
        runspace.ProviderChildrenView.OfType<ProviderItemViewModel>().Select(item => item.Name);

    private static async Task<DataGridRow> FindChildAsync(DataGrid grid, string name)
    {
        DataGridRow? row = null;
        await UiTestHost.WaitForAsync(() => (row = grid.GetVisualDescendants().OfType<DataGridRow>().FirstOrDefault(
            item => item.IsEffectivelyVisible && item.Bounds.Height > 0 && item.DataContext is ProviderItemViewModel child &&
                child.Name == name)) is not null);
        return row!;
    }

    private static Rect BoundsInWindow(Control control, TopLevel window) =>
        new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);

    private static void Click(TopLevel window, Control control, MouseButton button = MouseButton.Left)
    {
        var bounds = BoundsInWindow(control, window);
        var point = new Point(bounds.Left + Math.Min(bounds.Width / 2, 34), bounds.Center.Y);
        window.MouseDown(point, button);
        window.MouseUp(point, button);
    }

    private static void Press(TopLevel window, Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physical, null);
        window.KeyRelease(key, modifiers, physical, null);
    }
}
