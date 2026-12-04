using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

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
        window.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
        Assert.False(aliasRow.ContextMenu?.IsOpen ?? false);
        window.KeyRelease(Key.F10, RawInputModifiers.None, PhysicalKey.F10, null);
        menu = await OpenMenuAsync(tree);
        await window.Clipboard!.SetTextAsync("keyboard");
        var item = FindAction(menu, "Copy Path");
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
        var retiredAction = FindAction(retired, "Copy Path");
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
    public async Task ContextLocationUsesTheClickedChildWithoutSelectingItOrChangingPeerState()
    {
        var directory = Directory.CreateTempSubdirectory("psa-provider-location-ui-");
        try
        {
            directory.CreateSubdirectory("North Harbor");
            directory.CreateSubdirectory("North Ridge [staging]'");
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var vm = shell.ViewModel;
            var window = shell.Window;
            window.Width = 1120;
            window.Height = 740;
            var owner = Assert.Single(vm.Runspaces);
            await vm.NewRunspaceCommand.ExecuteAsync(null);
            var peer = vm.SelectedRunspace!;
            await UiTestHost.WaitForAsync(() => peer.CurrentLocationPath is not null);
            var peerLocation = peer.CurrentLocationPath;
            peer.CommandText = "'peer draft'";
            vm.SelectedRunspace = owner;
            owner.CommandText = $"New-PSDrive -Name Survey -PSProvider FileSystem -Root '{directory.FullName.Replace("'", "''")}' -Scope Global | Out-Null; [pscustomobject]@{{ Report = 'Relay survey' }}";
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !owner.IsBusy && owner.ResultRows.Count > 0);
            await vm.RefreshProvidersCommand.ExecuteAsync(null);
            owner.SelectedWorkspaceTab = RunspaceWorkspaceTab.ProviderExplorer;
            var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
            var tree = workspace.FindControl<TreeDataGrid>("ProviderTreeGrid")!;
            var tabs = workspace.FindControl<TabControl>("ProviderDetailsTabs")!;
            var grid = workspace.FindControl<DataGrid>("ProviderChildGrid")!;
            var currentLocation = workspace.FindControl<TextBlock>("ProviderCurrentLocation")!;
            var survey = Assert.Single(owner.ProviderItems, item => item.Name == "Survey");
            Click(await TreeLabelAsync(tree, survey));
            await UiTestHost.WaitForAsync(() => owner.ProviderChildren.Count == 2);
            tabs.SelectedIndex = 1;
            var harbor = Assert.Single(owner.ProviderChildren, item => item.Name == "North Harbor");
            var ridge = Assert.Single(owner.ProviderChildren, item => item.Name == "North Ridge [staging]'");
            Click(await ChildLabelAsync(grid, harbor));
            await UiTestHost.WaitForAsync(() => ReferenceEquals(owner.SelectedProviderChild, harbor));
            owner.CommandText = "Get-ChildItem -LiteralPath";
            var before = owner.LatestExecutionRequestId;
            var transcript = owner.TranscriptBlocks.Count;
            var results = owner.ResultRows.ToArray();

            RightClick(await ChildLabelAsync(grid, ridge));
            var menu = await OpenMenuAsync(grid);
            var action = FindAction(menu, "Set as Runspace Location");
            await UiTestHost.WaitForAsync(() => action.Bounds.Width > 0 && action.IsEnabled);
            Click(action);
            await UiTestHost.WaitForAsync(() => !menu.IsOpen && owner.CurrentLocationPath == ridge.LocationPath &&
                currentLocation.Text == $"Location: {ridge.LocationPath}" && owner.StatusText.StartsWith("Location set to", StringComparison.Ordinal));
            Assert.Same(harbor, owner.SelectedProviderChild);
            Assert.Equal("Get-ChildItem -LiteralPath", owner.CommandText);
            Assert.Equal(before, owner.LatestExecutionRequestId);
            Assert.Equal(transcript, owner.TranscriptBlocks.Count);
            Assert.Equal(results, owner.ResultRows);
            Assert.Equal(peerLocation, peer.CurrentLocationPath);
            Assert.Equal("'peer draft'", peer.CommandText);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "provider-location-current.png", shell.ContentRoot)));

            RightClick(await ChildLabelAsync(grid, harbor));
            menu = await OpenMenuAsync(grid);
            var stale = FindAction(menu, "Set as Runspace Location");
            vm.SelectedRunspace = peer;
            await UiTestHost.WaitForAsync(() => !menu.IsOpen);
            stale.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(ridge.LocationPath, owner.CurrentLocationPath);
            Assert.Equal(peerLocation, peer.CurrentLocationPath);
        }
        finally { directory.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public async Task DetailsActionCanSwitchToEnvironmentAndReplUpdatesTheLocationReadout()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var vm = shell.ViewModel;
        var owner = Assert.Single(vm.Runspaces);
        var window = shell.Window;
        owner.SelectedWorkspaceTab = RunspaceWorkspaceTab.ProviderExplorer;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var tree = workspace.FindControl<TreeDataGrid>("ProviderTreeGrid")!;
        var button = workspace.FindControl<Button>("ProviderSetLocationButton")!;
        var current = workspace.FindControl<TextBlock>("ProviderCurrentLocation")!;
        await UiTestHost.WaitForAsync(() => owner.ProviderItems.Any(item => item.Name == "Env"));
        var env = Assert.Single(owner.ProviderItems, item => item.Name == "Env");
        Click(await TreeLabelAsync(tree, env));
        await UiTestHost.WaitForAsync(() => button.IsEnabled && button.Bounds.Width > 0);
        Click(button);
        await UiTestHost.WaitForAsync(() => owner.CurrentLocationPath?.StartsWith("Env:", StringComparison.Ordinal) == true &&
            current.Text == $"Location: {owner.CurrentLocationPath}");
        owner.CommandText = "Set-Location -LiteralPath Variable:/; Get-Location";
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !owner.IsBusy && owner.CurrentLocationPath?.StartsWith("Variable:", StringComparison.Ordinal) == true);
        Assert.Equal($"Location: {owner.CurrentLocationPath}", current.Text);
        Assert.Same(env, owner.SelectedProvider);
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

    [AvaloniaFact]
    public async Task ProviderMenuDraftsTheClickedItemWithoutRunningOrReplacingAnotherDraft()
    {
        using var folder = new TemporaryProviderFolder();
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var (owner, drive, workspace) = await MountAsync(shell, folder);
        await vm.NewRunspaceCommand.ExecuteAsync(null);
        var peer = vm.SelectedRunspace!;
        peer.CommandText = "'peer draft'";
        vm.SelectedRunspace = owner;
        var tabs = workspace.FindControl<TabControl>("ProviderDetailsTabs")!;
        var grid = workspace.FindControl<DataGrid>("ProviderChildGrid")!;
        var commandBox = workspace.FindControl<TextBox>("CommandBox")!;
        tabs.SelectedIndex = 1;
        var alpha = Assert.Single(owner.ProviderChildren, item => item.Name == "Alpha.ps1");
        var exact = Assert.Single(owner.ProviderChildren, item => item.Name == folder.ExactName);
        Click(await ChildLabelAsync(grid, alpha));
        await UiTestHost.WaitForAsync(() => ReferenceEquals(owner.SelectedProviderChild, alpha));
        var execution = owner.LatestExecutionRequestId;
        var transcript = owner.TranscriptBlocks.ToArray();
        var results = owner.ResultRows.ToArray();
        var command = @"Microsoft.PowerShell.Management\Get-Item -LiteralPath '" + FileSystemPrefix +
            Path.Combine(folder.Root, folder.ExactName).Replace("'", "''", StringComparison.Ordinal) + "'";

        owner.CommandText = "Write-Output 'in progress'";
        RightClick(await ChildLabelAsync(grid, exact));
        var menu = await OpenMenuAsync(grid);
        Assert.False(FindAction(menu, "Draft Get-Item in REPL").IsEnabled);
        await CopyFromMenuAsync(menu, "Copy Get-Item Command", window.Clipboard!, command);
        Assert.Equal("Write-Output 'in progress'", owner.CommandText);
        Assert.Same(alpha, owner.SelectedProviderChild);

        owner.CommandText = "";
        RightClick(await ChildLabelAsync(grid, exact));
        menu = await OpenMenuAsync(grid);
        var stale = FindAction(menu, "Draft Get-Item in REPL");
        Assert.True(stale.IsEnabled);
        vm.SelectedRunspace = peer;
        await UiTestHost.WaitForAsync(() => !menu.IsOpen);
        stale.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Empty(owner.CommandText);
        Assert.Equal("'peer draft'", peer.CommandText);

        vm.SelectedRunspace = owner;
        tabs.SelectedIndex = 1;
        Click(await ChildLabelAsync(grid, alpha));
        await UiTestHost.WaitForAsync(() => ReferenceEquals(owner.SelectedProviderChild, alpha) &&
            owner.SelectedInspectorTarget?.DetailText == alpha.DisplayPath);
        var inspector = owner.SelectedInspectorTarget;
        RightClick(await ChildLabelAsync(grid, exact));
        menu = await OpenMenuAsync(grid);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(window, "provider-item-command-menu.png", shell.ContentRoot)));
        var draft = FindAction(menu, "Draft Get-Item in REPL");
        await UiTestHost.WaitForAsync(() => draft.Bounds.Width > 0 && draft.IsEnabled);
        Click(draft);
        await UiTestHost.WaitForAsync(() => !menu.IsOpen && commandBox.IsFocused && commandBox.CaretIndex == command.Length);
        Assert.Equal(command, owner.CommandText);
        Assert.Equal(command, commandBox.Text);
        Assert.Equal(RunspaceWorkspaceTab.ProviderExplorer, owner.SelectedWorkspaceTab);
        Assert.Same(drive, owner.SelectedProvider);
        Assert.Same(alpha, owner.SelectedProviderChild);
        Assert.Same(inspector, owner.SelectedInspectorTarget);
        Assert.Equal(execution, owner.LatestExecutionRequestId);
        Assert.Equal(transcript, owner.TranscriptBlocks);
        Assert.Equal(results, owner.ResultRows);

        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !owner.IsBusy && owner.ResultRows.Any(row =>
            (row is System.Management.Automation.PSObject value ? value.BaseObject : row) is FileInfo file &&
            file.FullName == Path.Combine(folder.Root, folder.ExactName)));
    }

    [Fact]
    public void ProviderCommandRoundTripsLiteralPathsAndBypassesAnUnqualifiedShadow()
    {
        using var folder = new TemporaryProviderFolder();
        var name = "Item[\u2019]'; $(throw 'not code')" + (OperatingSystem.IsWindows() ? "" : "\r\ncontinued") + ".ps1";
        var path = Path.Combine(folder.Root, name);
        File.WriteAllText(path, "test");
        var command = RunspaceWorkspaceView.FormatProviderGetItem(FileSystemPrefix + path);
        Assert.DoesNotContain('\r', command);
        Assert.DoesNotContain('\n', command);

        using var powershell = System.Management.Automation.PowerShell.Create();
        var result = powershell.AddScript("function Get-Item { throw 'shadow' }; " + command).Invoke();
        Assert.False(powershell.HadErrors, string.Join(Environment.NewLine, powershell.Streams.Error));
        Assert.Equal(path, Assert.IsType<FileInfo>(Assert.Single(result).BaseObject).FullName);
    }

    [AvaloniaFact]
    public async Task ProviderMenuShowsTypedStoredDataWithoutChangingTheSelectionDraftOrTranscript()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var window = shell.Window;
        var vm = shell.ViewModel;
        var runspace = Assert.Single(vm.Runspaces);
        runspace.CommandText = """
            $record = [pscustomobject]@{
                Station = 'North Ridge'
                Status = 'Scheduled'
                Survey = [ordered]@{
                    Route = 'Coastal Relay'
                    Readings = @(18, 24, 37)
                }
                Ready = $true
            }
            $record | Add-Member ScriptProperty LiveStatus { throw 'not evaluated' }
            New-Variable -Scope Global -Name 'Aardvark Survey' -Value $record
            New-Variable -Scope Global -Name 'Aardvark Selection' -Value 'an unrelated row'
            """;
        await vm.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.TranscriptBlocks.Count > 0);
        await vm.RefreshProvidersCommand.ExecuteAsync(null);
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ProviderExplorer;
        var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var tree = workspace.FindControl<TreeDataGrid>("ProviderTreeGrid")!;
        var grid = workspace.FindControl<DataGrid>("ProviderChildGrid")!;
        var tabs = workspace.FindControl<TabControl>("ProviderDetailsTabs")!;
        var variableDrive = Assert.Single(runspace.ProviderItems, row => row.Name == "Variable");
        Click(await TreeLabelAsync(tree, variableDrive));
        await UiTestHost.WaitForAsync(() => runspace.ProviderChildren.Any(row => row.Name == "Aardvark Survey"));
        tabs.SelectedIndex = 1;
        var selection = Assert.Single(runspace.ProviderChildren, row => row.Name == "Aardvark Selection");
        var survey = Assert.Single(runspace.ProviderChildren, row => row.Name == "Aardvark Survey");
        Assert.DoesNotContain(runspace.ProviderProperties, row => row.Name == "Value");
        Click(await ChildLabelAsync(grid, selection));
        await UiTestHost.WaitForAsync(() => ReferenceEquals(runspace.SelectedProviderChild, selection));
        var inspector = runspace.SelectedInspectorTarget;
        var execution = runspace.LatestExecutionRequestId;
        var transcript = runspace.TranscriptBlocks.ToArray();
        var results = runspace.ResultRows.ToArray();
        runspace.CommandText = "Get-ChildItem";

        RightClick(await ChildLabelAsync(grid, survey));
        var menu = await OpenMenuAsync(grid);
        var action = FindAction(menu, "Inspect Stored Value");
        await UiTestHost.WaitForAsync(() => action.IsEffectivelyEnabled && action.Bounds.Width > 0);
        Click(action);
        await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<ResultsSnapshotWindow>().Any());
        var viewer = Assert.Single(window.OwnedWindows.OfType<ResultsSnapshotWindow>());
        Assert.Equal("Aardvark Survey", viewer.FindControl<TextBlock>("SnapshotTitle")!.Text);
        Assert.False(viewer.FindControl<Button>("SnapshotCompare")!.IsVisible);
        var snapshotTree = viewer.FindControl<TreeDataGrid>("SnapshotGrid")!;
        var source = Assert.IsType<HierarchicalTreeDataGridSource<ResultSnapshotNode>>(snapshotTree.Source);
        var root = Assert.Single(source.Items);
        Assert.Equal("Value", root.Name);
        Assert.Equal(ResultSnapshotKind.Deferred, Assert.Single(root.Children, node => node.Name == "LiveStatus").Kind);
        source.Expand(new IndexPath(0, 2));
        source.Expand(new IndexPath(0, 2, 1));
        source.RowSelection!.SelectedIndex = new IndexPath(0, 2, 1, 2);
        var value = viewer.FindControl<TextBox>("SnapshotValue")!;
        Assert.Equal("37", value.Text);
        Assert.True(value.IsReadOnly);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(viewer, "provider-stored-variable-inspection.png", shell.ContentRoot)));

        viewer.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await UiTestHost.WaitForAsync(() => !viewer.IsVisible);
        Assert.Same(selection, runspace.SelectedProviderChild);
        Assert.Same(inspector, runspace.SelectedInspectorTarget);
        Assert.Equal(execution, runspace.LatestExecutionRequestId);
        Assert.Equal(transcript, runspace.TranscriptBlocks);
        Assert.Equal(results, runspace.ResultRows);
        Assert.Equal("Get-ChildItem", runspace.CommandText);
    }

    [AvaloniaFact]
    public async Task EnvironmentValuesRequireExplicitRevealAndDefinitionsUseAReadOnlyTextSurface()
    {
        var name = "PSA_PROVIDER_FIXTURE_" + Guid.NewGuid().ToString("N");
        const string fixture = "private demo value";
        Environment.SetEnvironmentVariable(name, fixture);
        try
        {
            await using var shell = await UiTestHost.LaunchMainWindowAsync();
            var window = shell.Window;
            var vm = shell.ViewModel;
            var runspace = Assert.Single(vm.Runspaces);
            runspace.CommandText = """
                function global:Get-RelayStatus {
                    $relay = 'North Ridge'
                    [pscustomobject]@{ Relay = $relay; State = 'Ready'; Readings = @(18, 24, 37) }
                }
                """;
            await vm.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
            runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ProviderExplorer;
            var workspace = window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
            var tree = workspace.FindControl<TreeDataGrid>("ProviderTreeGrid")!;
            await UiTestHost.WaitForAsync(() => runspace.CanBrowseProviderAddress);
            var env = Assert.IsType<ProviderItemViewModel>(await vm.BrowseProviderAddressAsync(runspace, "Env:" + name, null));
            await UiTestHost.WaitForAsync(() => runspace.ProviderProperties.Count > 0);
            Assert.DoesNotContain(runspace.ProviderProperties, row => row.Name == "Value");
            Assert.DoesNotContain(fixture, runspace.ConsoleTranscript, StringComparison.Ordinal);
            Assert.Empty(window.OwnedWindows);
            var viewer = await OpenCaptureAsync(env, "Reveal Environment Value");
            Assert.Equal(fixture, viewer.FindControl<TextBox>("SnapshotValue")!.Text);
            Assert.False(viewer.FindControl<TreeDataGrid>("SnapshotGrid")!.IsEffectivelyVisible);
            viewer.Close();
            await UiTestHost.WaitForAsync(() => !viewer.IsVisible);

            var function = Assert.IsType<ProviderItemViewModel>(
                await vm.BrowseProviderAddressAsync(runspace, "Function:Get-RelayStatus", null));
            var execution = runspace.LatestExecutionRequestId;
            viewer = await OpenCaptureAsync(function, "Inspect Definition");
            var value = viewer.FindControl<TextBox>("SnapshotValue")!;
            Assert.Contains("State = 'Ready'", value.Text, StringComparison.Ordinal);
            Assert.True(value.IsReadOnly);
            await UiTestHost.WaitForAsync(() => value.Bounds.Height > 250);
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(viewer, "provider-function-definition.png", shell.ContentRoot)));
            viewer.Close();
            Assert.Equal(execution, runspace.LatestExecutionRequestId);
            Assert.Empty(runspace.ResultRows);
            Assert.DoesNotContain(fixture, runspace.ConsoleTranscript, StringComparison.Ordinal);

            async Task<ResultsSnapshotWindow> OpenCaptureAsync(ProviderItemViewModel row, string label)
            {
                RightClick(await TreeLabelAsync(tree, row));
                var menu = await OpenMenuAsync(tree);
                var action = FindAction(menu, label);
                await UiTestHost.WaitForAsync(() => action.IsEffectivelyEnabled && action.Bounds.Width > 0);
                Click(action);
                await UiTestHost.WaitForAsync(() => window.OwnedWindows.OfType<ResultsSnapshotWindow>().Any());
                return Assert.Single(window.OwnedWindows.OfType<ResultsSnapshotWindow>());
            }
        }
        finally { Environment.SetEnvironmentVariable(name, null); }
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
