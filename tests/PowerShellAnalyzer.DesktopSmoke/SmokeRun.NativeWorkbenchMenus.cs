using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.DesktopSmoke;

internal sealed partial class SmokeRun
{
    private async Task VerifyNativeWorkbenchMenusAsync(MainWindow window, MainWindowViewModel owner,
        RunspaceTabViewModel runspace, Func<string, int, Task> submit, Func<Key, KeyModifiers, Task> send, string backend)
    {
        Stage("Prepare the captured rows for the keyboard menu replay");
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Console;
        await submit("[pscustomobject]@{ Station = 'Alder'; Signal = -42 }; [pscustomobject]@{ Station = 'Pier'; Signal = -47 }", 2);
        var execution = runspace.LatestExecutionRequestId;
        var history = runspace.ResultHistory;

        Stage("Open and use Explorer and document tab menus with desktop keys");
        window.Height = 670;
        var folder = Directory.CreateDirectory(Path.Combine(scratch, "Keyboard menus")).FullName;
        var file = Path.Combine(folder, "Calibration [readings].ps1");
        const string source = "# Saved calibration\n";
        await File.WriteAllTextAsync(file, source);
        await owner.OpenFolderAsync(folder);
        var explorer = FindByName<TreeView>(window, "SidebarExplorerTree");
        await WaitUntilAsync(() => ExplorerRow() is not null);
        var row = ExplorerRow()!;
        explorer.SelectedItem = row.DataContext;
        await RunActionAsync(row, row, "Open");
        await WaitUntilAsync(() => owner.SelectedDocument?.SourcePath == file && owner.SelectedDocument.Text == source);
        var document = owner.SelectedDocument!;

        var strip = FindByName<ScrollViewer>(window, "DocumentTabViewport");
        await WaitUntilAsync(() => DocumentTab() is not null);
        var tab = DocumentTab()!;
        await RunActionAsync(tab, tab, "Pin Tab", $"{backend}-document-tab-menu.png");
        await WaitUntilAsync(() => document.IsPinned);
        Require(await File.ReadAllTextAsync(file) == source && runspace.LatestExecutionRequestId == execution,
            "Opening and pinning a document changed the file or ran it.");

        Stage("Use grouped Results menus on the exact header and captured row");
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.IsHierarchicalResultsMode = false;
        runspace.GroupedFilter = null;
        runspace.SetResultGroupingKeys([]);
        runspace.SetResultSort([]);
        var results = await GridAsync("ResultsTreeGrid");
        await WaitUntilAsync(() => !runspace.IsGroupedResultsUpdating && results.IsEffectivelyVisible &&
            results.TryGetRow(0)?.Model is ResultTreeNodeViewModel { Row.OutputIndex: 0 } && Header() is not null,
            () => $"Missing fixture row or Station header; {results.Rows?.Count} rows, headers: " +
                string.Join(", ", results.GetVisualDescendants().OfType<TreeDataGridColumnHeader>().Select(item => item.Header)));
        await RunActionAsync(Header()!, results, "Choose Columns...");
        var workspace = FindByName<RunspaceWorkspaceView>(window, "RunspaceWorkspace");
        var chooser = workspace.FindControl<TextBox>("ResultColumnChooserFilter")!;
        var flyout = workspace.FindControl<Button>("ResultColumnChooserButton")!.Flyout!;
        await WaitUntilAsync(() => flyout.IsOpen && chooser.IsFocused);
        await send(Key.Escape, KeyModifiers.None);
        await WaitUntilAsync(() => !flyout.IsOpen);

        var result = results.TryGetRow(0)!;
        results.RowSelection!.SelectedIndex = new IndexPath(0);
        var cell = result.TryGetCell(0)!;
        await RunActionAsync(cell, result, "Open in Hierarchy", $"{backend}-grouped-results-menu.png");
        var hierarchy = await GridAsync("HierarchicalResultsTreeGrid");
        await WaitUntilAsync(() => runspace.IsHierarchicalResultsMode && hierarchy.IsEffectivelyVisible &&
            hierarchy.TryGetRow(0) is { IsSelected: true } selected && selected.TryGetCell(0) is { Bounds.Height: > 0 });
        var root = hierarchy.TryGetRow(0)!;
        var clipboard = window.Clipboard ?? throw new InvalidOperationException("The desktop clipboard is unavailable.");
        var expectedHierarchy = CapturedRowClipboardText.Format(root.Model!, hierarchy.Source!);
        Require(expectedHierarchy.StartsWith("0\t", StringComparison.Ordinal), "Did not reveal the first captured output.");
        await clipboard.SetTextAsync("no hierarchy row copied yet");
        await RunActionAsync(root.TryGetCell(0)!, root, "Copy Row");
        var hierarchyText = await CopiedAsync(text => text == expectedHierarchy);
        Require(ReferenceEquals(history, runspace.ResultHistory) && runspace.LatestExecutionRequestId == execution &&
            hierarchy.RowSelection!.SelectedIndex == new IndexPath(0), "A Results menu changed the capture or selected a different item.");

        Stage("Copy a Provider path through its keyboard menu");
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ProviderExplorer;
        var provider = await GridAsync("ProviderTreeGrid");
        await WaitUntilAsync(() => runspace.ProviderTreeSource is not null && runspace.ProviderItems.Any(item => item.Name == "Env"));
        var drive = runspace.ProviderItems.First(item => item.Name == "Env");
        var drivePath = new IndexPath(runspace.ProviderItems.IndexOf(drive));
        var providerSource = runspace.ProviderTreeSource!;
        providerSource.RowSelection!.SelectedIndex = drivePath;
        await WaitUntilAsync(() => provider.IsEffectivelyVisible && provider.RowsPresenter is not null &&
            ReferenceEquals(provider.Source, providerSource));
        var driveRow = (TreeDataGridRow)provider.RowsPresenter!.BringIntoView(providerSource.Rows.ModelIndexToRowIndex(drivePath))!;
        await WaitUntilAsync(() => driveRow.TryGetCell(0) is { Bounds.Height: > 0 });
        var location = runspace.CurrentLocationPath;
        await clipboard.SetTextAsync("no provider path copied yet");
        await RunActionAsync(driveRow.TryGetCell(0)!, driveRow, "Copy Path", $"{backend}-provider-row-menu.png");
        var providerPath = await CopiedAsync(text => text == drive.LiteralProviderPath);
        Require(runspace.CurrentLocationPath == location && runspace.LatestExecutionRequestId == execution,
            "The Provider menu changed location or ran a command.");
        _report["WorkbenchKeyboardMenus"] = new { Document = document.Title, ExplorerOpened = true, TabPinned = true,
            ColumnChooserFocused = true, GroupedToHierarchy = true, HierarchyClipboard = hierarchyText,
            ProviderClipboard = providerPath, CaptureAndLocationUnchanged = true };

        TreeViewItem? ExplorerRow() => explorer.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(item =>
            item.IsEffectivelyVisible && item.Bounds.Height > 0 && item.DataContext is FileExplorerItemViewModel model && model.FullPath == file);
        TabItem? DocumentTab() => strip.GetVisualDescendants().OfType<TabItem>().FirstOrDefault(item =>
            item.IsEffectivelyVisible && item.Bounds.Width > 0 && ReferenceEquals(item.DataContext, document));
        TreeDataGridColumnHeader? Header() => results.GetVisualDescendants().OfType<TreeDataGridColumnHeader>()
            .FirstOrDefault(item => item.IsEffectivelyVisible && item.Bounds.Width > 0 && Equals(item.Header, "Station"));

        async Task<TreeDataGrid> GridAsync(string name)
        {
            await WaitUntilAsync(() => window.GetVisualDescendants().OfType<TreeDataGrid>().Any(grid => grid.Name == name && grid.IsEffectivelyVisible));
            return FindByName<TreeDataGrid>(window, name);
        }

        async Task RunActionAsync(Control focus, Control anchor, string label, string? screenshot = null)
        {
            Require(focus.Focus(), $"Could not focus the control for {label}.");
            await send(Key.F10, KeyModifiers.Shift);
            await WaitUntilAsync(() => anchor.ContextMenu is { IsOpen: true } current &&
                current.Items.OfType<MenuItem>().Any(item => Equals(item.Header, label) && item.Bounds.Height > 0),
                () => $"{backend} did not open {label}; focused element: {window.FocusManager?.GetFocusedElement()?.GetType().Name}.");
            var menu = anchor.ContextMenu!;
            var options = menu.Items.OfType<MenuItem>().ToArray();
            var action = options.Single(item => Equals(item.Header, label));
            for (var step = 0; step < options.Length && !action.IsSelected; step++)
            {
                var previous = options.FirstOrDefault(item => item.IsSelected);
                await send(Key.Down, KeyModifiers.None);
                await WaitUntilAsync(() => !menu.IsOpen || options.Any(item => item.IsSelected && !ReferenceEquals(item, previous)));
                Require(menu.IsOpen, $"{backend} closed the menu while navigating to {label}.");
            }
            Require(action.IsSelected, $"{backend} could not select {label} using the arrow keys.");
            if (screenshot is not null) await CaptureAsync(window, screenshot);
            await send(Key.Enter, KeyModifiers.None);
        }

        async Task<string> CopiedAsync(Func<string, bool> predicate)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (true)
            {
                if (await clipboard.TryGetTextAsync().WaitAsync(timeout.Token) is { } text && predicate(text)) return text;
                await Task.Delay(30, timeout.Token);
            }
        }
    }
}
