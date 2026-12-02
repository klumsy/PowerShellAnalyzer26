using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class ProviderChildrenGridUiTests
{
    [AvaloniaFact]
    public async Task ChildrenRowsRemainUsableAtTheMinimumWindowAndDetailsClamp()
    {
        var root = Directory.CreateTempSubdirectory("psa-provider-compact-");
        try
        {
            root.CreateSubdirectory("Nested");
            var sibling = root.CreateSubdirectory("Sibling");
            var filePath = Path.Combine(sibling.FullName, "child.ps1");
            await File.WriteAllTextAsync(filePath, "# sibling child", TestContext.Current.CancellationToken);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var window = shell.Window;
            var vm = shell.ViewModel;
            var runspace = Assert.Single(vm.Runspaces);
            window.Width = 700;
            window.Height = 560;
            vm.IsFileExplorerVisible = true;
            vm.IsPropertyPaneVisible = true;
            window.SetSidebarPaneWidth(180);
            window.SetInspectorPaneWidth(220);
            runspace.CommandText = $"New-PSDrive -Name Compact -PSProvider FileSystem -Root '{root.FullName.Replace("'", "''", StringComparison.Ordinal)}' -Scope Global | Out-Null";
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
            await vm.RefreshProvidersCommand.ExecuteAsync(null);
            var drive = Assert.Single(runspace.ProviderItems, item => item.Name == "Compact");
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ProviderExplorer;
            var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
            var pane = workspace.FindControl<Grid>("ProviderExplorerPane")!;
            var splitter = workspace.FindControl<GridSplitter>("ProviderExplorerSplitter")!;
            var details = workspace.FindControl<Grid>("ProviderDetailsPane")!;
            var tabs = workspace.FindControl<TabControl>("ProviderDetailsTabs")!;
            var grid = workspace.FindControl<DataGrid>("ProviderChildGrid")!;
            var tree = workspace.FindControl<TreeDataGrid>("ProviderTreeGrid")!;
            var reload = workspace.FindControl<Button>("ProviderReloadButton")!;
            var open = workspace.FindControl<Button>("ProviderOpenInEditorButton")!;
            var setLocation = workspace.FindControl<Button>("ProviderSetLocationButton")!;
            var heading = workspace.FindControl<TextBlock>("ProviderDetailsHeading")!;
            var source = runspace.ProviderTreeSource!;
            source.RowSelection!.Select(runspace.ProviderItems.IndexOf(drive));
            await UiTestHost.WaitForAsync(() => window.ClientSize == new Size(700, 560) &&
                splitter.Bounds.Width == 6 && runspace.ProviderChildren.Count == 2);
            var nestedItem = Assert.Single(runspace.ProviderChildren, item => item.Name == "Nested");
            var siblingItem = Assert.Single(runspace.ProviderChildren, item => item.Name == "Sibling");

            var grip = BoundsInWindow(splitter).Center;
            window.MouseMove(grip);
            window.MouseDown(grip, MouseButton.Left);
            window.MouseMove(grip + new Vector(100, 0), RawInputModifiers.LeftMouseButton);
            window.MouseUp(grip + new Vector(100, 0), MouseButton.Left);
            await UiTestHost.WaitForAsync(() => Math.Abs(pane.ColumnDefinitions[2].ActualWidth - 120) <= 0.5);
            Assert.True(details.Bounds.Width >= 115 && details.Bounds.Width <= 117);
            Assert.True(tree.Bounds.Right <= splitter.Bounds.Left + 0.5);
            Assert.True(splitter.Bounds.Right <= details.Bounds.Left + 0.5);

            Assert.True(splitter.Focus());
            Press(Key.Left, PhysicalKey.ArrowLeft);
            await UiTestHost.WaitForAsync(() => pane.ColumnDefinitions[2].ActualWidth >= 120 + splitter.KeyboardIncrement - 0.5);
            Press(Key.Right, PhysicalKey.ArrowRight);
            await UiTestHost.WaitForAsync(() => Math.Abs(pane.ColumnDefinitions[2].ActualWidth - 120) <= 0.5);
            Assert.Same(drive, source.RowSelection.SelectedItem);

            Assert.Equal("Item", heading.Text);
            Assert.Equal(runspace.ProviderSummaryText, ToolTip.GetTip(heading));
            Assert.Equal("Reload provider", new ButtonAutomationPeer(reload).GetName());
            var openPeer = new ButtonAutomationPeer(open);
            Assert.Equal("Open in editor", openPeer.GetName());
            Assert.Equal(runspace.ProviderActionSummaryText, openPeer.GetHelpText());
            Assert.Equal(runspace.ProviderActionSummaryText, ToolTip.GetTip(open));
            Assert.False(open.IsEffectivelyEnabled);
            Assert.True(setLocation.IsEffectivelyEnabled);
            Assert.Equal("Set runspace location", new ButtonAutomationPeer(setLocation).GetName());
            var reloadBounds = BoundsInWindow(reload);
            var openBounds = BoundsInWindow(open);
            var setLocationBounds = BoundsInWindow(setLocation);
            Assert.All(new[] { reload, open, setLocation }, button =>
            {
                var bounds = BoundsInWindow(button);
                Assert.True(bounds.Width >= 24 && bounds.Height >= 22 && BoundsInWindow(details).Contains(bounds));
                Assert.Contains(button.GetVisualDescendants().OfType<PathIcon>(), icon => icon.IsEffectivelyVisible);
            });
            Assert.Equal(reloadBounds.Top, openBounds.Top);
            Assert.Equal(openBounds.Top, setLocationBounds.Top);
            Assert.True(BoundsInWindow(heading).Right <= reloadBounds.Left && reloadBounds.Right <= openBounds.Left);
            Assert.True(openBounds.Right <= setLocationBounds.Left);
            Assert.Contains(reload, ((Visual)window.InputHitTest(reloadBounds.Center)!).GetSelfAndVisualAncestors());
            Press(Key.Tab, PhysicalKey.Tab);
            Assert.True(reload.IsFocused);
            Press(Key.Tab, PhysicalKey.Tab);
            Assert.True(setLocation.IsFocused);

            var propertiesTab = BoundsInWindow(Assert.IsType<TabItem>(tabs.Items[0]));
            var childrenTab = BoundsInWindow(Assert.IsType<TabItem>(tabs.Items[1]));
            Assert.Equal(propertiesTab.Top, childrenTab.Top);
            Assert.True(propertiesTab.Right <= childrenTab.Left && BoundsInWindow(tabs).Contains(childrenTab));
            Click(childrenTab.Center);
            await UiTestHost.WaitForAsync(() => grid.IsEffectivelyVisible && grid.Bounds.Height > 0);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
            var scrollBar = UiTestHost.FindRequiredDescendant<ScrollBar>(grid, "PART_HorizontalScrollbar");
            var track = BoundsInWindow(scrollBar);
            var viewport = BoundsInWindow(UiTestHost.FindRequiredDescendant<DataGridRowsPresenter>(grid));
            Assert.True(scrollBar.IsEffectivelyVisible && scrollBar.Maximum > 0);
            Assert.True(viewport.Bottom <= track.Top + 0.5, $"Rows viewport {viewport} overlaps the horizontal track {track}.");
            window.MouseMove(track.Center);
            Click(FullChildRowPoint("Nested"));
            await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedProviderChild, nestedItem) &&
                runspace.SelectedInspectorTarget?.DetailText == nestedItem.DisplayPath);
            Assert.Same(drive, runspace.SelectedProvider);
            Assert.Same(drive, source.RowSelection.SelectedItem);
            Assert.True(grid.IsKeyboardFocusWithin);

            Press(Key.Down, PhysicalKey.ArrowDown);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedProviderChild, siblingItem) &&
                runspace.SelectedInspectorTarget?.DetailText == siblingItem.DisplayPath);
            Assert.Same(drive, runspace.SelectedProvider);
            FullChildRowPoint("Sibling");
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "provider-children-minimum-700x560.png", shell.ContentRoot)));

            Press(Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedProvider, siblingItem) &&
                ReferenceEquals(source.RowSelection.SelectedItem, runspace.SelectedProvider) &&
                runspace.ProviderChildren is [{ Name: "child.ps1" }]);
            Assert.True(drive.IsExpanded);
            Assert.Single(vm.Documents);

            Click(FullChildRowPoint("child.ps1"));
            var file = Assert.Single(runspace.ProviderChildren);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedProviderChild, file) && open.IsEffectivelyEnabled);
            Assert.False(setLocation.IsEffectivelyEnabled);
            Assert.Contains(open, ((Visual)window.InputHitTest(BoundsInWindow(open).Center)!).GetSelfAndVisualAncestors());
            Assert.True(reload.Focus());
            Press(Key.Tab, PhysicalKey.Tab);
            Assert.True(open.IsFocused);
            window.Width = 950;
            await UiTestHost.WaitForAsync(() => heading.Text == "Provider Details" &&
                open.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible && text.Text == "Open In Editor"));
            Assert.True(open.IsFocused);
            Assert.Same(file, runspace.SelectedProviderChild);
            Assert.Same(siblingItem, source.RowSelection.SelectedItem);
            Press(Key.Space, PhysicalKey.Space);
            await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.SourcePath == filePath);

            Point FullChildRowPoint(string name)
            {
                var rowsBounds = BoundsInWindow(UiTestHost.FindRequiredDescendant<DataGridRowsPresenter>(grid));
                var row = grid.GetVisualDescendants().OfType<DataGridRow>().FirstOrDefault(candidate =>
                    candidate is { IsEffectivelyVisible: true, DataContext: ProviderItemViewModel item } && item.Name == name);
                Assert.True(row is not null, $"No '{name}' row was realized in the {rowsBounds.Height:0.##}-DIP rows viewport.");
                var rowBounds = BoundsInWindow(row!);
                Assert.True(rowBounds.Height >= 20 && rowBounds.Top >= rowsBounds.Top - 0.5 &&
                    rowBounds.Bottom <= rowsBounds.Bottom + 0.5, $"Child row {rowBounds} is clipped by viewport {rowsBounds}.");
                var label = row!.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == name);
                var labelBounds = BoundsInWindow(label);
                Assert.True(rowsBounds.Contains(labelBounds));
                Assert.False(Assert.Single(label.TextLayout.TextLines).HasCollapsed);
                var point = new Point(labelBounds.Center.X, rowBounds.Center.Y);
                var hit = window.InputHitTest(point) as Visual;
                Assert.True(ReferenceEquals(row, hit?.FindAncestorOfType<DataGridRow>(includeSelf: true)),
                    $"Expected '{name}' at {point} in {rowsBounds}; hit {string.Join(" > ",
                        hit?.GetSelfAndVisualAncestors().Select(visual => $"{visual.GetType().Name}#{(visual as Control)?.Name}") ?? [])}.");
                return point;
            }

            Rect BoundsInWindow(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);

            void Click(Point click)
            {
                window.MouseMove(click);
                window.MouseDown(click, MouseButton.Left);
                window.MouseUp(click, MouseButton.Left);
            }

            void Press(Key key, PhysicalKey physicalKey)
            {
                window.KeyPress(key, RawInputModifiers.None, physicalKey, null);
                window.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActivatingChildFolderRevealsAndSelectsItsTreeRowAt800Dip(bool pointer)
    {
        var root = Directory.CreateTempSubdirectory("psa-provider-navigation-");
        try
        {
            var token = TestContext.Current.CancellationToken;
            var nested = root.CreateSubdirectory("Nested");
            var siblingFolder = root.CreateSubdirectory("Sibling");
            await File.WriteAllTextAsync(Path.Combine(nested.FullName, "child.ps1"), "# nested child", token);
            await File.WriteAllTextAsync(Path.Combine(siblingFolder.FullName, "sibling.ps1"), "# sibling child", token);
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var window = shell.Window;
            var vm = shell.ViewModel;
            var runspace = Assert.Single(vm.Runspaces);
            window.Width = 800;
            window.Height = 700;
            runspace.CommandText = $"New-PSDrive -Name Navigation -PSProvider FileSystem -Root '{root.FullName.Replace("'", "''", StringComparison.Ordinal)}' -Scope Global | Out-Null";
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
            await vm.RefreshProvidersCommand.ExecuteAsync(null);
            var drive = Assert.Single(runspace.ProviderItems, item => item.Name == "Navigation");
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ProviderExplorer;
            var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
            var tree = workspace.FindControl<TreeDataGrid>("ProviderTreeGrid")!;
            var childGrid = workspace.FindControl<DataGrid>("ProviderChildGrid")!;
            var source = runspace.ProviderTreeSource!;
            await UiTestHost.WaitForAsync(() => window.ClientSize.Width == 800 && TreeLabel(drive) is not null);
            Click(TreeLabel(drive)!);
            workspace.FindControl<TabControl>("ProviderDetailsTabs")!.SelectedIndex = 1;
            await UiTestHost.WaitForAsync(() => childGrid.IsEffectivelyVisible && ChildLabel("Nested") is not null);
            var child = Assert.Single(runspace.ProviderChildren, item => item.Name == "Nested");
            var sibling = Assert.Single(runspace.ProviderChildren, item => item.Name == "Sibling");
            Assert.Same(drive, runspace.SelectedProvider);
            Assert.Same(drive, source.RowSelection!.SelectedItem);
            Assert.False(drive.IsExpanded);
            Assert.Null(TreeLabel(child));

            if (pointer)
            {
                var label = ChildLabel("Nested")!;
                Click(label);
                Click(label);
            }
            else
            {
                Click(ChildLabel("Nested")!);
                Assert.Same(child, runspace.SelectedProviderChild);
                Assert.Same(drive, runspace.SelectedProvider);
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            }

            await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedProvider, child) && ChildLabel("child.ps1") is not null);
            Assert.Same(child, source.RowSelection.SelectedItem);
            Assert.True(drive.IsExpanded);
            await UiTestHost.WaitForAsync(() => TreeRow(child) is { IsSelected: true, IsEffectivelyVisible: true } &&
                TreeLabel(child) is not null);
            Assert.False(TreeRow(drive)!.IsSelected);
            Assert.Single(vm.Documents);
            if (!pointer)
            {
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "provider-child-navigation-800.png", shell.ContentRoot)));
            }

            Click(TreeLabel(drive)!);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedProvider, drive) &&
                ReferenceEquals(source.RowSelection.SelectedItem, drive) && ChildLabel("Nested") is not null);

            Click(ChildLabel("Nested")!);
            Assert.Same(child, runspace.SelectedProviderChild);
            var inspection = runspace.SelectedInspectorTarget;
            var currentDetails = runspace.ProviderSelectionDetailText;
            Assert.False(sibling.HasLoadedChildren);
            await UiTestHost.WaitForAsync(() => Chevron(sibling) is not null);
            var viewer = UiTestHost.FindRequiredDescendant<ScrollViewer>(tree, "PART_ScrollViewer");
            var viewport = UiTestHost.FindRequiredDescendant<ScrollContentPresenter>(viewer, "PART_ContentPresenter");
            var scrollbar = UiTestHost.FindRequiredDescendant<ScrollBar>(viewer, "PART_HorizontalScrollBar");
            await UiTestHost.WaitForAsync(() => scrollbar.IsEffectivelyVisible && scrollbar.Bounds.Height > 0);
            var viewportBottom = viewport.TranslatePoint(new Point(0, viewport.Bounds.Height), window)!.Value.Y;
            var scrollbarTop = scrollbar.TranslatePoint(default, window)!.Value.Y;
            Assert.True(viewportBottom <= scrollbarTop, $"Provider rows end at {viewportBottom}, scrollbar starts at {scrollbarTop}.");
            var headerViewer = UiTestHost.FindRequiredDescendant<ScrollViewer>(tree, "PART_HeaderScrollViewer");
            Assert.Equal(0, viewer.Offset.X);
            Assert.Equal(0, headerViewer.Offset.X);
            Click(Chevron(sibling)!);
            await UiTestHost.WaitForAsync(() => sibling.IsExpanded && sibling.HasLoadedChildren);
            Assert.Equal("sibling.ps1", Assert.Single(sibling.Children).Name);
            Assert.Same(drive, source.RowSelection.SelectedItem);
            Assert.Same(drive, runspace.SelectedProvider);
            Assert.Same(child, runspace.SelectedProviderChild);
            Assert.Same(inspection, runspace.SelectedInspectorTarget);
            Assert.Equal(currentDetails, runspace.ProviderSelectionDetailText);
            Assert.Equal(2, runspace.ProviderChildren.Count);
            Assert.Contains(child, runspace.ProviderChildren);
            Assert.Contains(sibling, runspace.ProviderChildren);
            Assert.Equal(0, viewer.Offset.X);
            if (!pointer)
            {
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "provider-chevron-scroll-track-800.png", shell.ContentRoot)));
            }
            Click(Chevron(sibling)!);
            Assert.False(sibling.IsExpanded);
            Assert.Same(drive, runspace.SelectedProvider);

            var drivePath = source.RowSelection.SelectedIndex;
            source.Collapse(drivePath);
            Assert.False(drive.IsExpanded);
            source.Expand(drivePath);
            await UiTestHost.WaitForAsync(() => drive.IsExpanded);
            Assert.Same(drive, source.RowSelection.SelectedItem);
            Assert.Same(drive, runspace.SelectedProvider);
            Assert.Same(child, runspace.SelectedProviderChild);
            Assert.Same(inspection, runspace.SelectedInspectorTarget);

            window.MouseMove(default);
            var thumb = Assert.Single(scrollbar.GetVisualDescendants().OfType<Thumb>(), item => item.IsEffectivelyVisible);
            var thumbCenter = thumb.TranslatePoint(new Point(thumb.Bounds.Width / 2, thumb.Bounds.Height / 2), window)!.Value;
            window.MouseDown(thumbCenter, MouseButton.Left);
            window.MouseMove(thumbCenter + new Vector(8, 0), RawInputModifiers.LeftMouseButton);
            window.MouseUp(thumbCenter + new Vector(8, 0), MouseButton.Left);
            await UiTestHost.WaitForAsync(() => viewer.Offset.X > 0 && viewer.Offset.X == headerViewer.Offset.X);
            var userOffset = viewer.Offset.X;
            Assert.True(TreeRow(drive)!.TryGetCell(0)!.Focus());
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            window.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            await UiTestHost.WaitForAsync(() => ReferenceEquals(source.RowSelection.SelectedItem, child));
            Assert.Equal(userOffset, viewer.Offset.X);
            Assert.Equal(userOffset, headerViewer.Offset.X);

            TreeDataGridRow? TreeRow(ProviderItemViewModel model) => tree.GetVisualDescendants().OfType<TreeDataGridRow>()
                .FirstOrDefault(row => ReferenceEquals(row.Model, model) && row.IsEffectivelyVisible && row.Bounds.Height > 0);

            ToggleButton? Chevron(ProviderItemViewModel model) => TreeRow(model)?.GetVisualDescendants()
                .OfType<TreeDataGridExpanderCell>().SelectMany(cell => cell.GetVisualDescendants().OfType<ToggleButton>())
                .SingleOrDefault(button => button.IsEffectivelyVisible && button.Bounds.Width > 0);

            TextBlock? TreeLabel(ProviderItemViewModel model) => TreeRow(model)?.GetVisualDescendants().OfType<TextBlock>()
                .FirstOrDefault(label => label.Text == model.Name && label.IsEffectivelyVisible && label.Bounds.Width > 0);

            TextBlock? ChildLabel(string name) => childGrid.GetVisualDescendants().OfType<TextBlock>()
                .FirstOrDefault(label => label.Text == name && label.IsEffectivelyVisible && label.Bounds.Width > 0);

            void Click(Control control)
            {
                var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task FilesSortByTypedMetadataAndSelectingSiblingsDoesNotNavigate()
    {
        using var temporary = new TemporaryProviderFolder();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        runspace.CommandText = $"New-PSDrive -Name Observatory -PSProvider FileSystem -Root '{temporary.Path.Replace("'", "''", StringComparison.Ordinal)}' -Scope Global | Out-Null";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
        await vm.RefreshProvidersCommand.ExecuteAsync(null);
        var folder = Assert.Single(runspace.ProviderItems, item => item.Name == "Observatory");
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ProviderExplorer;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var tree = workspace.FindControl<TreeDataGrid>("ProviderTreeGrid")!;
        await UiTestHost.WaitForAsync(() => FolderCell() is not null);
        Click(FolderCell()!);
        var details = workspace.FindControl<TabControl>("ProviderDetailsTabs")!;
        details.SelectedIndex = 1;
        var grid = workspace.FindControl<DataGrid>("ProviderChildGrid")!;
        await UiTestHost.WaitForAsync(() => TopLevel.GetTopLevel(grid) == window && Rows().Length == 3 && folder.HasLoadedChildren);
        Assert.Equal(new long?[] { 2, 10, 100 }, runspace.ProviderChildren.Select(file => file.SizeBytes).Order());

        Click(Header("Bytes"));
        await UiTestHost.WaitForAsync(() => Rows().Select(FileName).SequenceEqual(["Zeta.ps1", "Alpha.ps1", "Middle.ps1"]));
        Click(Header("Modified"));
        await UiTestHost.WaitForAsync(() => Rows().Select(FileName).SequenceEqual(["Middle.ps1", "Zeta.ps1", "Alpha.ps1"]));
        foreach (var row in Rows())
        {
            var entry = Assert.IsType<ProviderItemViewModel>(row.DataContext);
            Assert.NotNull(entry.LastModifiedUtc);
            Assert.NotEmpty(entry.LastModifiedDisplay);
            Assert.Contains(row.GetVisualDescendants().OfType<TextBlock>(), text =>
                text.IsEffectivelyVisible && text.Text == entry.LastModifiedDisplay);
        }

        Click(Rows()[0]);
        await AssertInspectionAsync("Middle.ps1");
        Press(Key.Down, PhysicalKey.ArrowDown);
        await AssertInspectionAsync("Zeta.ps1");
        Assert.Single(vm.Documents);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "provider-children-sort-and-inspect.png", shell.ContentRoot)));

        window.Width = 800;
        await UiTestHost.WaitForAsync(() => window.ClientSize.Width == 800 && grid.Bounds.Width < 300 && Rows().Length == 3);
        var detailsPane = workspace.FindControl<Grid>("ProviderDetailsPane")!;
        var origin = grid.TranslatePoint(default, detailsPane)!.Value;
        Assert.InRange(origin.X + grid.Bounds.Width, grid.Bounds.Width, detailsPane.Bounds.Width + 1);
        Assert.Contains(grid.GetVisualDescendants().OfType<ScrollBar>(), bar =>
            bar.IsEffectivelyVisible && bar.Orientation == Avalonia.Layout.Orientation.Horizontal && bar.Maximum > 0);
        Assert.Equal("Zeta.ps1", runspace.SelectedProviderChild?.Name);
        Press(Key.Enter, PhysicalKey.Enter);
        await UiTestHost.WaitForAsync(() => vm.SelectedDocument?.SourcePath == System.IO.Path.Combine(temporary.Path, "Zeta.ps1"));
        Assert.Same(folder, runspace.SelectedProvider);
        Assert.Equal(3, runspace.ProviderChildren.Count);

        async Task AssertInspectionAsync(string file)
        {
            var path = System.IO.Path.Combine(temporary.Path, file);
            await UiTestHost.WaitForAsync(() => runspace.SelectedProviderChild?.DisplayPath == path &&
                runspace.SelectedInspectorTarget?.DetailText == path);
            Assert.Same(folder, runspace.SelectedProvider);
            Assert.Equal(3, runspace.ProviderChildren.Count);
            Assert.Contains(temporary.Path, runspace.ProviderSelectionDetailText, StringComparison.Ordinal);
        }

        DataGridRow[] Rows() => grid.GetVisualDescendants().OfType<DataGridRow>()
            .Where(row => row.IsEffectivelyVisible && row.DataContext is ProviderItemViewModel)
            .OrderBy(row => row.TranslatePoint(default, grid)?.Y).ToArray();

        static string FileName(DataGridRow row) => ((ProviderItemViewModel)row.DataContext!).Name;

        TextBlock? FolderCell() => tree.GetVisualDescendants().OfType<TextBlock>()
            .FirstOrDefault(text => text.IsEffectivelyVisible && text.Text == folder.Name);

        DataGridColumnHeader Header(string label) => grid.GetVisualDescendants().OfType<DataGridColumnHeader>()
            .Single(header => header.IsEffectivelyVisible && Equals(header.Content, label));

        void Press(Key key, PhysicalKey physicalKey)
        {
            window.KeyPress(key, RawInputModifiers.None, physicalKey, null);
            window.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
        }

        void Click(Control control)
        {
            var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }
    }

    private sealed class TemporaryProviderFolder : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("psa-provider-grid-");

        public TemporaryProviderFolder()
        {
            Path = _root.CreateSubdirectory("Observatory [files]").FullName;
            Write("Zeta.ps1", 2, 2);
            Write("Alpha.ps1", 10, 3);
            Write("Middle.ps1", 100, 1);
        }

        public string Path { get; }

        private void Write(string name, int size, int day)
        {
            var file = System.IO.Path.Combine(Path, name);
            File.WriteAllText(file, "#" + new string('x', size - 1));
            File.SetLastWriteTimeUtc(file, new DateTime(2025, 5, day, 12, 0, 0, DateTimeKind.Utc));
        }

        public void Dispose() => _root.Delete(recursive: true);
    }
}
