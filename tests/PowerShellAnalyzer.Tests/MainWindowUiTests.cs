using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using AvaloniaEdit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Text.RegularExpressions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.Tests;

public sealed class MainWindowUiTests
{
    [AvaloniaFact]
    public async Task ShellBootsAndProducesSnapshotArtifact()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();

        Assert.NotNull(shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace"));
        Assert.NotNull(shell.Window.FindControl<DocumentAreaView>("DocumentArea"));
        Assert.NotNull(shell.Window.FindControl<WorkbenchSidebarView>("WorkbenchSidebar"));
        var runspaceWorkspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace");
        Assert.NotNull(runspaceWorkspace);
        Assert.NotNull(shell.Window.FindControl<Border>("MainToolbar"));
        Assert.NotNull(UiTestHost.FindRequiredDescendant<GridSplitter>(shell.Window, "SidebarSplitter"));
        Assert.NotNull(shell.Window.FindControl<Border>("InspectorPane"));
        Assert.NotEmpty(shell.ViewModel.Runspaces);
        Assert.NotEmpty(shell.ViewModel.Documents);

        var screenshotPath = await UiTestHost.CaptureAsync(shell.Window, "main-shell.png", shell.ContentRoot);
        Assert.True(File.Exists(screenshotPath));
    }

    [AvaloniaFact]
    public async Task WorkbenchUsesWideTreeGridsAndInspectorSheetControls()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspaceWorkspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace");
        Assert.NotNull(runspaceWorkspace);

        var resultsTree = runspaceWorkspace.FindControl<TreeDataGrid>("ResultsTreeGrid");
        var hierarchicalResultsTree = runspaceWorkspace.FindControl<TreeDataGrid>("HierarchicalResultsTreeGrid");
        var providerTree = runspaceWorkspace.FindControl<TreeDataGrid>("ProviderTreeGrid");
        Assert.NotNull(resultsTree);
        Assert.NotNull(hierarchicalResultsTree);
        Assert.NotNull(providerTree);
        Assert.NotNull(Assert.Single(shell.ViewModel.Runspaces).GroupedResultsTreeSource);
        Assert.NotNull(Assert.Single(shell.ViewModel.Runspaces).HierarchicalResultsTreeSource);
        Assert.NotNull(Assert.Single(shell.ViewModel.Runspaces).ProviderTreeSource);

        var toolbar = shell.Window.FindControl<Border>("MainToolbar");
        var sidebar = shell.Window.FindControl<WorkbenchSidebarView>("WorkbenchSidebar");
        var inspector = shell.Window.FindControl<Border>("InspectorPane");
        var runspaceStrip = runspaceWorkspace.FindControl<ListBox>("RunspaceStrip");
        var inspectorPropertiesButton = shell.Window.FindControl<ToggleButton>("InspectorPropertiesModeButton");
        var inspectorDebuggerButton = shell.Window.FindControl<ToggleButton>("InspectorDebuggerModeButton");
        Assert.NotNull(toolbar);
        Assert.NotNull(sidebar);
        Assert.NotNull(inspector);
        Assert.NotNull(runspaceStrip);
        Assert.NotNull(inspectorPropertiesButton);
        Assert.NotNull(inspectorDebuggerButton);

        await UiTestHost.WaitForAsync(() =>
            toolbar.Bounds.Height > 0 &&
            sidebar.Bounds.Width > 0 &&
            runspaceStrip.Bounds.Height > 0 &&
            inspectorPropertiesButton.IsVisible &&
            inspectorDebuggerButton.IsVisible);

        Assert.True(toolbar.Bounds.Height <= 36, $"Toolbar too tall: {toolbar.Bounds.Height}");
        Assert.True(sidebar.Bounds.Width <= 270, $"Sidebar too wide: {sidebar.Bounds.Width}");
        Assert.True(inspector.Bounds.Width <= 280, $"Inspector too wide: {inspector.Bounds.Width}");
        Assert.True(runspaceStrip.Bounds.Height <= 28, $"Runspace strip too tall: {runspaceStrip.Bounds.Height}");

        var consoleTab = runspaceWorkspace.GetVisualDescendants()
            .OfType<TabItem>()
            .FirstOrDefault(tab => string.Equals(tab.Header?.ToString(), "Console", StringComparison.Ordinal));
        Assert.NotNull(consoleTab);
        Assert.True(consoleTab.Bounds.Height <= 32, $"Result tab header too tall: {consoleTab.Bounds.Height}");
    }

    [AvaloniaFact]
    public async Task SidebarCollapseAndRestoreReclaimsWorkbenchWidth()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var sidebar = shell.Window.FindControl<WorkbenchSidebarView>("WorkbenchSidebar");
        var window = shell.Window;
        var rootGrid = shell.Window.FindControl<Grid>("RootWorkbenchGrid");
        Assert.NotNull(sidebar);
        Assert.NotNull(rootGrid);
        var sidebarColumn = rootGrid.ColumnDefinitions[Grid.GetColumn(sidebar)];
        var splitter = window.FindControl<GridSplitter>("SidebarSplitter")!;
        var splitterColumn = rootGrid.ColumnDefinitions[Grid.GetColumn(splitter)];

        await UiTestHost.WaitForAsync(() => sidebar.Bounds.Width > 0);
        var originalWidth = sidebar.Bounds.Width;

        await Dispatcher.UIThread.InvokeAsync(() => shell.ViewModel.ToggleFileExplorerCommand.Execute(null));
        await UiTestHost.WaitForAsync(() =>
            !shell.ViewModel.IsFileExplorerVisible &&
            sidebarColumn.Width.Value == 0 &&
            splitterColumn.Width.Value == 0);

        await Dispatcher.UIThread.InvokeAsync(() => shell.ViewModel.ToggleFileExplorerCommand.Execute(null));
        await UiTestHost.WaitForAsync(() =>
            shell.ViewModel.IsFileExplorerVisible &&
            sidebarColumn.Width.Value >= 180 &&
            sidebarColumn.Width.Value <= originalWidth + 2);

        await Dispatcher.UIThread.InvokeAsync(() => window.SetSidebarPaneWidth(420));
        await UiTestHost.WaitForAsync(() =>
            sidebarColumn.Width.Value >= 420 &&
            sidebar.Bounds.Width >= originalWidth + 120);
    }

    [AvaloniaFact]
    public async Task RegionMenuUsesExplicitCtrlDigitLabels()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();

        var menuItem = shell.Window.FindControl<MenuItem>("RegionRun1MenuItem");
        Assert.NotNull(menuItem);
        Assert.Null(menuItem.InputGesture);

        var headerGrid = Assert.IsType<Grid>(menuItem.Header);
        var text = headerGrid.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text).ToArray();

        Assert.Contains("Run @1", text);
        Assert.Contains("Ctrl+1", text);
        Assert.DoesNotContain(text, value => (value ?? string.Empty).Contains("Cancel", StringComparison.Ordinal) ||
                                             (value ?? string.Empty).Contains("LineFeed", StringComparison.Ordinal) ||
                                             (value ?? string.Empty).Contains("Clear", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task InspectorUsesCompactPropertyGridAndCompactDetailsToggle()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);

        runspace.CommandText = "Get-ChildItem | Select-Object -First 1";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() =>
            !runspace.IsBusy &&
            runspace.InspectorTargets.Count > 0 &&
            runspace.InspectorEntries.Count > 0 &&
            runspace.CurrentInspectorRawValue is not null);

        var inspector = shell.Window.FindControl<Border>("InspectorPane");
        Assert.NotNull(inspector);

        await UiTestHost.WaitForAsync(() =>
            shell.Window.GetVisualDescendants().OfType<InspectorToolView>().Any());

        var inspectorView = shell.Window.GetVisualDescendants()
            .OfType<InspectorToolView>()
            .First();

        await UiTestHost.WaitForAsync(() =>
            inspectorView.GetVisualDescendants().OfType<ListBox>().Any());

        var detailsToggle = inspectorView.FindControl<ToggleButton>("InspectorDetailsToggle");
        var detailsPanel = inspectorView.GetVisualDescendants()
            .OfType<Border>()
            .First(border => string.Equals(border.Name, "InspectorDetailsPanel", StringComparison.Ordinal));
        var propertySheetHost = inspectorView.FindControl<Border>("InspectorPropertyGridHost");
        Assert.NotNull(detailsToggle);
        Assert.NotNull(propertySheetHost);

        await UiTestHost.WaitForAsync(() =>
            inspector.Bounds.Width > 0 &&
            detailsToggle.Bounds.Height > 0 &&
            propertySheetHost.Bounds.Width > 0);

        await Dispatcher.UIThread.InvokeAsync(() => shell.Window.SetInspectorPaneWidth(240));
        await UiTestHost.WaitForAsync(() => Math.Abs(inspector.Bounds.Width - 240) < 1);
        var narrowScreenshotPath = await UiTestHost.CaptureAsync(shell.Window, "inspector-narrow.png", shell.ContentRoot);
        Assert.True(File.Exists(narrowScreenshotPath));

        Assert.True(detailsToggle.Bounds.Height <= 26, $"Details toggle too tall: {detailsToggle.Bounds.Height}");
        Assert.True(propertySheetHost.Bounds.Width >= inspector.Bounds.Width - 20,
            $"Inspector sheet is not using the inspector width well: host={propertySheetHost.Bounds.Width}, inspector={inspector.Bounds.Width}");
        Assert.False(detailsPanel.IsVisible);

        var originalSheetWidth = propertySheetHost.Bounds.Width;
        await Dispatcher.UIThread.InvokeAsync(() => shell.Window.SetInspectorPaneWidth(320));
        await UiTestHost.WaitForAsync(() => propertySheetHost.Bounds.Width > originalSheetWidth);
        var mediumScreenshotPath = await UiTestHost.CaptureAsync(shell.Window, "inspector-medium.png", shell.ContentRoot);
        Assert.True(File.Exists(mediumScreenshotPath));
        Assert.True(propertySheetHost.Bounds.Width > originalSheetWidth,
            $"Inspector sheet width did not grow with inspector width: original={originalSheetWidth}, current={propertySheetHost.Bounds.Width}");

        var mediumSheetWidth = propertySheetHost.Bounds.Width;
        await Dispatcher.UIThread.InvokeAsync(() => shell.Window.SetInspectorPaneWidth(420));
        await UiTestHost.WaitForAsync(() => propertySheetHost.Bounds.Width > mediumSheetWidth);
        var wideScreenshotPath = await UiTestHost.CaptureAsync(shell.Window, "inspector-wide.png", shell.ContentRoot);
        Assert.True(File.Exists(wideScreenshotPath));

        await Dispatcher.UIThread.InvokeAsync(() => detailsToggle.IsChecked = true);
        await UiTestHost.WaitForAsync(() => detailsPanel.IsVisible && detailsPanel.Bounds.Width > 0);
        var detailsScreenshotPath = await UiTestHost.CaptureAsync(shell.Window, "inspector-details-expanded.png", shell.ContentRoot);
        Assert.True(File.Exists(detailsScreenshotPath));

        Assert.True(detailsPanel.Bounds.Width >= inspector.Bounds.Width - 24,
            $"Expanded details are not using the inspector width well: details={detailsPanel.Bounds.Width}, inspector={inspector.Bounds.Width}");
    }

    [AvaloniaFact]
    public async Task InspectorTargetsUsePowerShellFriendlyIdentityLabels()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);

        runspace.CommandText = "Get-Item .";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() =>
            !runspace.IsBusy &&
            runspace.InspectorTargets.Count > 0);

        var target = runspace.InspectorTargets[0];
        Assert.DoesNotContain(": DirectoryInfo", target.DisplayName, StringComparison.Ordinal);
        Assert.Contains(new DirectoryInfo(shell.ContentRoot).Name, target.DisplayName, StringComparison.Ordinal);
        Assert.Contains("System.IO.DirectoryInfo", target.TypeName, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task RunningCommandUpdatesConsoleGridAndChartSurfaces()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);

        runspace.CommandText = """
            [ordered]@{ Name = 'alpha'; Count = 3 }
            [ordered]@{ Name = 'beta'; Count = 7 }
            """;

        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count >= 2 &&
            runspace.VisibleResultRows.Count >= 2 && runspace.ChartDataRows.Count >= 2);

        Assert.Contains("alpha", runspace.ConsoleTranscript, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Name", runspace.VisibleResultColumns);
        Assert.Contains("Count", runspace.VisibleResultColumns);
        Assert.True(runspace.VisibleResultRows.Count >= 2);
        Assert.Equal(2, runspace.ChartDataRows.Count);
        Assert.Equal(10d, runspace.ChartTotal);
        Assert.Equal(5d, runspace.ChartAverage);
        Assert.NotEmpty(runspace.ChartSeries);
        Assert.NotEmpty(runspace.ChartCartesianSeries);
        Assert.Empty(runspace.ChartPieSeries);
        Assert.Contains(nameof(ChartKind.Pie), runspace.ChartTypeOptions);
        Assert.Contains(nameof(ChartKind.Line), runspace.ChartTypeOptions);

        var screenshotPath = await UiTestHost.CaptureAsync(shell.Window, "results-surface.png", shell.ContentRoot);
        Assert.True(File.Exists(screenshotPath));

        runspace.SelectedChartType = nameof(ChartKind.Pie);
        Assert.True(runspace.IsPieChartSelected);
        Assert.NotEmpty(runspace.ChartSeries);
        Assert.Empty(runspace.ChartCartesianSeries);
        Assert.NotEmpty(runspace.ChartPieSeries);

        runspace.SelectedChartType = nameof(ChartKind.Line);
        Assert.True(runspace.IsCartesianChartSelected);
        Assert.NotEmpty(runspace.ChartCartesianSeries);
        Assert.Empty(runspace.ChartPieSeries);

        await shell.ViewModel.ExportChartCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.ChartExportStatus.Contains("Exported chart data", StringComparison.Ordinal));
        Assert.True(Directory.GetFiles(Path.Combine(shell.ContentRoot, "Agentworking", "Exports"), "chart-*.csv").Length > 0);
    }

    [AvaloniaFact]
    public async Task ResultsExplorerSupportsGroupingAndSortingControls()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        runspace.CommandText = """
            [pscustomobject]@{ Name = 'alpha'; Status = 'Ready'; Count = 2 }
            [pscustomobject]@{ Name = 'zeta'; Status = 'Ready'; Count = 9 }
            [pscustomobject]@{ Name = 'beta'; Status = 'Blocked'; Count = 4 }
            """;

        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 3);

        var runspaceWorkspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace");
        Assert.NotNull(runspaceWorkspace);
        var tabs = runspaceWorkspace.FindControl<TabControl>("ResultTabControl");
        var hierarchicalToggle = runspaceWorkspace.FindControl<ToggleButton>("ResultHierarchicalToggle");
        var resultsTree = runspaceWorkspace.FindControl<TreeDataGrid>("ResultsTreeGrid");
        var hierarchicalResultsTree = runspaceWorkspace.FindControl<TreeDataGrid>("HierarchicalResultsTreeGrid");
        var resultsTreeHost = runspaceWorkspace.FindControl<Border>("ResultsTreeHost");
        var hierarchicalResultsTreeHost = runspaceWorkspace.FindControl<Border>("HierarchicalResultsTreeHost");
        Assert.NotNull(tabs);
        Assert.NotNull(hierarchicalToggle);
        Assert.NotNull(resultsTree);
        Assert.NotNull(hierarchicalResultsTree);
        Assert.NotNull(resultsTreeHost);
        Assert.NotNull(hierarchicalResultsTreeHost);
        await Dispatcher.UIThread.InvokeAsync(() => tabs.SelectedIndex = 2);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            runspace.SelectedResultGrouping = "Status";
            runspace.SelectedResultSortColumn = "Name";
            runspace.IsResultSortDescending = true;
            runspace.IsHierarchicalResultsMode = false;
        });

        await UiTestHost.WaitForAsync(() =>
            runspace.ResultGroups.Any(group => group.Name == "Ready") &&
            runspace.ResultGroups.Any(group => group.Name == "Blocked"));

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            runspace.GroupedResultsTreeSource!.RowSelection!.Select(0);
        });

        await UiTestHost.WaitForAsync(() =>
            runspace.SelectedResultGroup is not null &&
            runspace.ResultSummaryText.Contains(runspace.SelectedResultGroup.Name, StringComparison.Ordinal));

        await UiTestHost.WaitForAsync(() =>
            resultsTreeHost.Bounds.Width > 0 &&
            resultsTree.Bounds.Width > 0);

        Assert.True(resultsTree.Bounds.Width >= resultsTreeHost.Bounds.Width - 6,
            $"Results grid is not using the host width well: grid={resultsTree.Bounds.Width}, host={resultsTreeHost.Bounds.Width}");
        Assert.Null(runspaceWorkspace.FindControl<ListBox>("ResultGroupList"));

        var groupedCollapsedScreenshotPath = await UiTestHost.CaptureAsync(shell.Window, "grouped-results-collapsed.png", shell.ContentRoot);
        Assert.True(File.Exists(groupedCollapsedScreenshotPath));

        await Dispatcher.UIThread.InvokeAsync(() => runspace.GroupedResultsTreeSource!.Expand(0));

        await Dispatcher.UIThread.InvokeAsync(() => hierarchicalToggle.IsChecked = true);
        await UiTestHost.WaitForAsync(() =>
            runspace.SelectedResultExplorerMode == ResultExplorerMode.Hierarchical &&
            hierarchicalResultsTreeHost.Bounds.Width > 0 &&
            hierarchicalResultsTree.Bounds.Width > 0);

        var hierarchy = runspace.HierarchicalResultsTreeSource!;
        var childPath = new IndexPath(0, 0);
        await Dispatcher.UIThread.InvokeAsync(() => hierarchy.Expand(0));
        await UiTestHost.WaitForAsync(() => hierarchy.TryGetModelAt(childPath, out var child) && !child.IsPlaceholder);
        await Dispatcher.UIThread.InvokeAsync(() => hierarchy.RowSelection!.Select(childPath));

        await UiTestHost.WaitForAsync(() =>
            runspace.SelectedHierarchicalResultNode is not null &&
            runspace.SelectedResultSummaryText.Contains("Selected", StringComparison.Ordinal));

        Assert.True(hierarchicalResultsTree.Bounds.Width >= hierarchicalResultsTreeHost.Bounds.Width - 6,
            $"Hierarchical results grid is not using the host width well: grid={hierarchicalResultsTree.Bounds.Width}, host={hierarchicalResultsTreeHost.Bounds.Width}");

        var hierarchicalScreenshotPath = await UiTestHost.CaptureAsync(shell.Window, "hierarchical-results-surface.png", shell.ContentRoot);
        Assert.True(File.Exists(hierarchicalScreenshotPath));
    }

    [AvaloniaFact]
    public async Task XmlOutputIsFormattedAndCapturableInXmlTab()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        runspace.CommandText = "[xml]'<root><item id=\"1\">value</item></root>'";

        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() =>
            !runspace.IsBusy &&
            runspace.XmlText.Contains("<root>", StringComparison.Ordinal) &&
            runspace.XmlText.Contains("  <item", StringComparison.Ordinal));

        var runspaceWorkspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace");
        Assert.NotNull(runspaceWorkspace);
        var tabs = runspaceWorkspace.FindControl<TabControl>("ResultTabControl");
        Assert.NotNull(tabs);
        await Dispatcher.UIThread.InvokeAsync(() => tabs.SelectedIndex = 1);

        var xmlScreenshotPath = await UiTestHost.CaptureAsync(shell.Window, "xml-surface.png", shell.ContentRoot);
        Assert.True(File.Exists(xmlScreenshotPath));
    }

    [AvaloniaFact]
    public async Task HtmlOutputRendersStructuredPreviewAndCapturableInHtmlTab()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        runspace.CommandText = """
            @(
                [pscustomobject]@{ Service = 'Orders API'; Region = 'West'; Status = 'Healthy' }
                [pscustomobject]@{ Service = 'Inventory Worker'; Region = 'Central'; Status = 'Draining' }
            ) | Out-PSAhtml
            """;

        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() =>
            !runspace.IsBusy &&
            runspace.HtmlBlocks.Count > 0 &&
            runspace.HtmlDocumentContent.Contains("<table", StringComparison.OrdinalIgnoreCase));

        Assert.Contains(runspace.HtmlBlocks, static block => block is HtmlTableBlockViewModel);
        Assert.Contains("<!DOCTYPE html>", runspace.HtmlDocumentContent, StringComparison.OrdinalIgnoreCase);
        Assert.Single(Regex.Matches(runspace.HtmlDocumentContent, "<html", RegexOptions.IgnoreCase).Cast<Match>());

        var runspaceWorkspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace");
        Assert.NotNull(runspaceWorkspace);
        var tabs = runspaceWorkspace.FindControl<TabControl>("ResultTabControl");
        Assert.NotNull(tabs);
        await Dispatcher.UIThread.InvokeAsync(() => tabs.SelectedIndex = 5);

        var htmlPaneHost = runspaceWorkspace.FindControl<ContentControl>("HtmlPaneHost");
        Assert.NotNull(htmlPaneHost);
        var inlineHtml = runspaceWorkspace.FindControl<TabControl>("InlineHtmlFallback");
        Assert.NotNull(inlineHtml);
        await UiTestHost.WaitForAsync(() => runspace.ShowInlineHtmlFallback && inlineHtml.IsEffectivelyVisible);
        Assert.Null(htmlPaneHost.Content);

        Assert.DoesNotContain(
            runspaceWorkspace.GetVisualDescendants().OfType<Expander>(),
            expander => string.Equals(expander.Header?.ToString(), "Fallback", StringComparison.Ordinal));

        string[] expected = ["Service", "Region", "Status", "Orders API", "West", "Healthy", "Inventory Worker", "Central", "Draining"];
        await UiTestHost.WaitForAsync(() => expected.All(VisibleHtmlText().Contains));
        var table = UiTestHost.FindRequiredDescendant<InlineHtmlTable>(inlineHtml);
        var grid = UiTestHost.FindRequiredDescendant<DataGrid>(table);
        foreach (var column in new[] { new[] { "Service", "Orders API", "Inventory Worker" }, new[] { "Region", "West", "Central" } })
        {
            var offsets = column.Select(text => FindLabel(text).TranslatePoint(default, grid)!.Value.X).ToArray();
            Assert.All(offsets, offset => Assert.InRange(Math.Abs(offset - offsets[0]), 0, 2));
        }
        AssertNoMissingViews();
        var htmlScreenshotPath = await UiTestHost.CaptureAsync(shell.Window, "html-surface.png", shell.ContentRoot);
        Assert.True(File.Exists(htmlScreenshotPath));

        runspace.CommandText = "'<ul><li>Quota monitored</li></ul><ol><li>Check logs</li><li>Notify on-call</li></ol>' | Out-PSAhtml";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        string[] listLabels = ["Quota monitored", "Check logs", "Notify on-call", "1.", "2."];
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && listLabels.All(VisibleHtmlText().Contains));
        AssertNoMissingViews();
        Assert.DoesNotContain("Orders API", VisibleHtmlText());

        IEnumerable<TextBlock> VisibleLabels() => inlineHtml.GetVisualDescendants().OfType<TextBlock>()
            .Where(block => block.IsEffectivelyVisible);
        string?[] VisibleHtmlText() => VisibleLabels().Select(block => block.Text).ToArray();
        TextBlock FindLabel(string text) => Assert.Single(VisibleLabels(), block => block.Text == text);
        void AssertNoMissingViews() => Assert.DoesNotContain(VisibleHtmlText(),
            text => text?.StartsWith("Not Found: ", StringComparison.Ordinal) == true);
    }

    [AvaloniaFact]
    public async Task RepeatedHtmlOutputStillRefreshesHtmlSurface()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        const string command = "Get-Process | Select-Object -First 2 ProcessName, Id | Out-PSAhtml";

        runspace.CommandText = command;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.HtmlDocumentContent.Contains("<table", StringComparison.OrdinalIgnoreCase));
        var firstVersion = runspace.HtmlSurfaceVersion;

        runspace.CommandText = command;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.HtmlSurfaceVersion > firstVersion &&
            runspace.HtmlDocumentContent.Contains("<table", StringComparison.OrdinalIgnoreCase));

        Assert.Contains("<table", runspace.HtmlDocumentContent, StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async Task HelpTabShowsPowerShellHelpSurfaceWithoutAppShortcutReference()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var runspaceWorkspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace");
        Assert.NotNull(runspaceWorkspace);
        var tabs = runspaceWorkspace.FindControl<TabControl>("ResultTabControl");
        Assert.NotNull(tabs);

        await Dispatcher.UIThread.InvokeAsync(() => tabs.SelectedIndex = 4);

        await UiTestHost.WaitForAsync(() => string.Equals(runspace.HelpStatusText, "Load help for a command or press F1 on a cmdlet to populate this surface.", StringComparison.Ordinal));

        Assert.NotNull(runspaceWorkspace.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(box =>
            string.Equals(box.PlaceholderText?.ToString(), "Command or topic, e.g. Get-Process or about_Profiles", StringComparison.Ordinal)));
        Assert.NotNull(runspaceWorkspace.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
            string.Equals(button.Content?.ToString(), "Load Help", StringComparison.Ordinal)));
        Assert.NotNull(runspaceWorkspace.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
            string.Equals(button.Content?.ToString(), "Open Web Help", StringComparison.Ordinal)));

        var textBlocks = runspaceWorkspace.GetVisualDescendants().OfType<TextBlock>().Select(static block => block.Text).ToArray();
        Assert.DoesNotContain("App Help", textBlocks);
        Assert.DoesNotContain(textBlocks, static text => text?.Contains("Ctrl+1..Ctrl+9", StringComparison.Ordinal) == true);
    }

    [AvaloniaFact]
    public async Task F1OnEditorTokenLoadsStructuredHelpAndActivatesHelpTab()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var document = shell.ViewModel.SelectedDocument;
        Assert.NotNull(document);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            document.Text = "Get-Process";
            document.CaretOffset = 2;
            document.CaretLine = 1;
            document.CaretColumn = 3;
            editorView.FocusEditor();
        });

        shell.Window.KeyPress(Key.F1, RawInputModifiers.None, PhysicalKey.F1, null);

        await UiTestHost.WaitForAsync(() =>
            runspace.HelpContent is not null &&
            string.Equals(runspace.HelpContent.CommandName, "Get-Process", StringComparison.OrdinalIgnoreCase));

        Assert.Equal(RunspaceWorkspaceTab.Help, runspace.SelectedWorkspaceTab);
        Assert.Equal("Get-Process", runspace.HelpQuery);
        Assert.NotEmpty(runspace.HelpContent!.SyntaxItems);
    }

    [AvaloniaFact]
    public async Task HelpMenuOpensSingleReusableAppHelpWindow()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();

        await Dispatcher.UIThread.InvokeAsync(() => shell.Window.ShowOrActivateAppHelpWindow());
        await UiTestHost.WaitForAsync(() =>
            shell.Window.OwnedWindows.OfType<AppHelpWindow>().Count() == 1);

        var appHelpWindow = Assert.Single(shell.Window.OwnedWindows.OfType<AppHelpWindow>());
        var texts = appHelpWindow.GetVisualDescendants().OfType<TextBlock>().Select(static block => block.Text).ToArray();
        Assert.Contains("App Help", texts);
        Assert.Contains(texts, static text => text?.Contains("Ctrl+1..Ctrl+9", StringComparison.Ordinal) == true);
        Assert.Contains(texts, static text => text?.Contains("F12 opens Avalonia Developer Tools", StringComparison.Ordinal) == true);

        await Dispatcher.UIThread.InvokeAsync(() => shell.Window.ShowOrActivateAppHelpWindow());
        Assert.Single(shell.Window.OwnedWindows.OfType<AppHelpWindow>());

        await Dispatcher.UIThread.InvokeAsync(appHelpWindow.Close);
        await UiTestHost.WaitForAsync(() => !shell.Window.OwnedWindows.OfType<AppHelpWindow>().Any());
    }

    [AvaloniaFact]
    public async Task SelectingProviderPopulatesInspectorFromRealProviderObject()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);

        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        var runspaceWorkspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace");
        Assert.NotNull(runspaceWorkspace);
        var tabs = runspaceWorkspace.FindControl<TabControl>("ResultTabControl");
        Assert.NotNull(tabs);
        await Dispatcher.UIThread.InvokeAsync(() => tabs.SelectedIndex = 3);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            runspace.SelectedProvider = runspace.ProviderItems.First();
        });

        await UiTestHost.WaitForAsync(() =>
            runspace.InspectorEntries.Count > 0 &&
            !string.IsNullOrWhiteSpace(runspace.DetailsText) &&
            !string.IsNullOrWhiteSpace(runspace.ProviderSummaryText));

        var providerScreenshotPath = await UiTestHost.CaptureAsync(shell.Window, "provider-explorer-surface.png", shell.ContentRoot);
        Assert.True(File.Exists(providerScreenshotPath));
    }

    [AvaloniaFact]
    public async Task ExpandingProviderTreeLoadsChildrenAndClearsPlaceholder()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);

        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        var provider = runspace.ProviderItems.FirstOrDefault(item => string.Equals(item.ProviderName, "FileSystem", StringComparison.OrdinalIgnoreCase))
            ?? runspace.ProviderItems.First();

        var runspaceWorkspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace");
        Assert.NotNull(runspaceWorkspace);
        var tabs = runspaceWorkspace.FindControl<TabControl>("ResultTabControl");
        Assert.NotNull(tabs);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            tabs.SelectedIndex = 3;
            runspace.SelectedProvider = provider;
            provider.IsExpanded = true;
        });

        await UiTestHost.WaitForAsync(() =>
            provider.IsExpanded &&
            provider.HasLoadedChildren &&
            provider.Children.Any(child => !child.IsPlaceholder) &&
            runspace.ProviderChildren.Any());

        Assert.DoesNotContain(provider.Children, static child => child.IsPlaceholder);
        Assert.DoesNotContain("Loading", runspace.ProviderChildrenStatusText, StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async Task ExpandingNonFileSystemProviderLoadsChildrenAndClearsPlaceholder()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);

        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        var provider = runspace.ProviderItems.FirstOrDefault(item => string.Equals(item.ProviderName, "Alias", StringComparison.OrdinalIgnoreCase))
            ?? runspace.ProviderItems.FirstOrDefault(item => string.Equals(item.ProviderName, "Environment", StringComparison.OrdinalIgnoreCase))
            ?? runspace.ProviderItems.First(item => !string.Equals(item.ProviderName, "FileSystem", StringComparison.OrdinalIgnoreCase));

        var runspaceWorkspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace");
        Assert.NotNull(runspaceWorkspace);
        var tabs = runspaceWorkspace.FindControl<TabControl>("ResultTabControl");
        Assert.NotNull(tabs);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            tabs.SelectedIndex = (int)RunspaceWorkspaceTab.ProviderExplorer;
            runspace.SelectedProvider = provider;
            provider.IsExpanded = true;
        });

        await UiTestHost.WaitForAsync(() =>
            provider.IsExpanded &&
            provider.HasLoadedChildren &&
            provider.Children.Any(child => !child.IsPlaceholder) &&
            runspace.ProviderChildren.Any(),
            timeoutMs: 12000);

        Assert.DoesNotContain(provider.Children, static child => child.IsPlaceholder);
        Assert.DoesNotContain("Loading", runspace.ProviderChildrenStatusText, StringComparison.OrdinalIgnoreCase);
        Assert.False(string.IsNullOrWhiteSpace(provider.DisplayPath));
    }

    [AvaloniaFact]
    public async Task SwitchingRunspacesDuringProviderLoadDoesNotLeaveProviderExplorerStuck()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspaceOne = Assert.Single(shell.ViewModel.Runspaces);

        await UiTestHost.WaitForAsync(() => runspaceOne.ProviderItems.Count > 0);
        var providerOne = runspaceOne.ProviderItems.FirstOrDefault(item => string.Equals(item.ProviderName, "FileSystem", StringComparison.OrdinalIgnoreCase))
            ?? runspaceOne.ProviderItems.First();

        var runspaceWorkspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace");
        Assert.NotNull(runspaceWorkspace);
        var tabs = runspaceWorkspace.FindControl<TabControl>("ResultTabControl");
        Assert.NotNull(tabs);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            tabs.SelectedIndex = (int)RunspaceWorkspaceTab.ProviderExplorer;
            shell.ViewModel.SelectedRunspace = runspaceOne;
            runspaceOne.SelectedProvider = providerOne;
            providerOne.IsExpanded = true;
        });

        await shell.ViewModel.NewRunspaceCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => shell.ViewModel.Runspaces.Count == 2);
        var runspaceTwo = shell.ViewModel.Runspaces[1];
        await UiTestHost.WaitForAsync(() => runspaceTwo.ProviderItems.Count > 0);
        var providerTwo = runspaceTwo.ProviderItems.FirstOrDefault(item => string.Equals(item.ProviderName, "FileSystem", StringComparison.OrdinalIgnoreCase))
            ?? runspaceTwo.ProviderItems.First();

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            shell.ViewModel.SelectedRunspace = runspaceTwo;
            tabs.SelectedIndex = (int)RunspaceWorkspaceTab.ProviderExplorer;
            runspaceTwo.SelectedProvider = providerTwo;
            providerTwo.IsExpanded = true;
        });

        await UiTestHost.WaitForAsync(() =>
            providerOne.LoadState is not ProviderLoadState.Loading &&
            providerTwo.LoadState is not ProviderLoadState.Loading,
            timeoutMs: 12000);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            shell.ViewModel.SelectedRunspace = runspaceOne;
            tabs.SelectedIndex = (int)RunspaceWorkspaceTab.ProviderExplorer;
            runspaceOne.SelectedProvider = providerOne;
        });

        await UiTestHost.WaitForAsync(() =>
            ReferenceEquals(shell.ViewModel.SelectedRunspace, runspaceOne) &&
            !runspaceOne.ProviderChildrenStatusText.Contains("Loading", StringComparison.OrdinalIgnoreCase) &&
            runspaceOne.ProviderSummaryText.Contains(providerOne.DisplayPath, StringComparison.Ordinal));

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            shell.ViewModel.SelectedRunspace = runspaceTwo;
            tabs.SelectedIndex = (int)RunspaceWorkspaceTab.ProviderExplorer;
            runspaceTwo.SelectedProvider = providerTwo;
        });

        await UiTestHost.WaitForAsync(() =>
            ReferenceEquals(shell.ViewModel.SelectedRunspace, runspaceTwo) &&
            !runspaceTwo.ProviderChildrenStatusText.Contains("Loading", StringComparison.OrdinalIgnoreCase) &&
            runspaceTwo.ProviderSummaryText.Contains(providerTwo.DisplayPath, StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task FileSystemProviderItemCanOpenIntoEditor()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var root = Directory.CreateTempSubdirectory("psa-provider-open");

        try
        {
            var filePath = Path.Combine(root.FullName, "provider-open.ps1");
            await File.WriteAllTextAsync(filePath, "'provider-open'");

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                runspace.SelectedProvider = new ProviderItemViewModel(
                    "provider-open.ps1",
                    filePath,
                    "FileSystem",
                    false,
                    root.FullName,
                    "Temporary provider-backed file");
            });

            await shell.ViewModel.OpenSelectedProviderItemCommand.ExecuteAsync(null);

            await UiTestHost.WaitForAsync(() =>
                shell.ViewModel.Documents.Any(document =>
                    string.Equals(document.SourcePath, filePath, StringComparison.Ordinal)));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task ProviderChildEnterOpensFileIntoEditor()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var root = Directory.CreateTempSubdirectory("psa-provider-enter");
        try
        {
            var filePath = Path.Combine(root.FullName, "provider-enter.ps1");
            await File.WriteAllTextAsync(filePath, "'provider-enter'");

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var provider = new ProviderItemViewModel(
                    "provider-enter.ps1",
                    filePath,
                    "FileSystem",
                    false,
                    root.FullName,
                    "Temporary provider-backed file");

                runspace.ProviderChildren.Clear();
                runspace.ProviderChildren.Add(provider);
                runspace.SelectedProviderChild = provider;
                runspace.SelectedProvider = provider;
            });

            await shell.ViewModel.OpenSelectedProviderItemCommand.ExecuteAsync(null);

            await UiTestHost.WaitForAsync(() =>
                shell.ViewModel.Documents.Any(document =>
                    string.Equals(document.SourcePath, filePath, StringComparison.Ordinal)));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task ProviderSelectionShowsDetailAndActionSummary()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);

        await UiTestHost.WaitForAsync(() => runspace.ProviderItems.Count > 0);
        var provider = runspace.ProviderItems.First(item => !string.IsNullOrWhiteSpace(item.DisplayPath));

        await Dispatcher.UIThread.InvokeAsync(() => runspace.SelectedProvider = provider);
        await UiTestHost.WaitForAsync(() =>
            runspace.ProviderSummaryText.Contains(provider.ProviderName, StringComparison.Ordinal) &&
            runspace.ProviderSelectionDetailText.Contains(provider.DisplayPath, StringComparison.Ordinal));

        Assert.False(string.IsNullOrWhiteSpace(runspace.ProviderActionSummaryText));
    }

    [AvaloniaFact]
    public async Task InspectorSupportsFilteringAndSelectedPropertyDetails()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        runspace.CommandText = """
            [pscustomobject]@{
                Name = 'alpha'
                Meta = [pscustomobject]@{
                    City = 'Oslo'
                    Count = 5
                }
            }
            """;

        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() =>
            !runspace.IsBusy &&
            runspace.InspectorEntries.Count > 0 &&
            runspace.PropertyTree.Count > 0);

        await Dispatcher.UIThread.InvokeAsync(() => runspace.InspectorSearchText = "City");
        await UiTestHost.WaitForAsync(() =>
            runspace.PropertyTree.Any(node => ContainsPropertyNode(node, "City")));

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var cityNode = FindPropertyNode(runspace.PropertyTree, "City");
            Assert.NotNull(cityNode);
            runspace.SelectedPropertyNode = cityNode;
        });

        await UiTestHost.WaitForAsync(() =>
            string.Equals(runspace.SelectedPropertyName, "City", StringComparison.Ordinal) &&
            runspace.SelectedPropertyValue.Contains("Oslo", StringComparison.Ordinal));

        Assert.Contains("PSCustomObject", runspace.InspectorTypeName, StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async Task ResultsExplorerUpdatesSummaryForVisibleAndSelectedRows()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace");
        Assert.NotNull(workspace);
        var tabs = workspace.FindControl<TabControl>("ResultTabControl");
        var hierarchicalToggle = workspace.FindControl<ToggleButton>("ResultHierarchicalToggle");
        Assert.NotNull(tabs);
        Assert.NotNull(hierarchicalToggle);

        runspace.CommandText = """
            1..5 | ForEach-Object {
                [pscustomobject]@{
                    Name = "item$_"
                    Id = $_
                }
            }
            """;

        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() =>
            !runspace.IsBusy &&
            runspace.VisibleResultRows.Count == 5);
        Assert.Null(runspace.SelectedResultRow);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            tabs.SelectedIndex = (int)RunspaceWorkspaceTab.ResultsExplorer;
            hierarchicalToggle.IsChecked = false;
        });

        await UiTestHost.WaitForAsync(() =>
            runspace.ResultGroups.Count > 0 &&
            runspace.GroupedResultsTreeSource is not null);

        var fileInfoGroup = runspace.ResultGroups.FirstOrDefault(group => group.Name.Contains("FileInfo", StringComparison.OrdinalIgnoreCase));
        if (fileInfoGroup is not null)
        {
            var index = runspace.ResultGroups.ToList().IndexOf(fileInfoGroup);
            await Dispatcher.UIThread.InvokeAsync(() => runspace.GroupedResultsTreeSource!.RowSelection!.Select(index));
            await UiTestHost.WaitForAsync(() => runspace.ResultSummaryText.Contains(fileInfoGroup.Name, StringComparison.Ordinal));
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            runspace.GroupedResultsTreeSource!.Expand(0);
            runspace.GroupedResultsTreeSource.RowSelection!.Select(new IndexPath(0, 0));
        });

        await UiTestHost.WaitForAsync(() => runspace.SelectedResultRow is not null);

        Assert.True(
            runspace.ResultSummaryText.Contains("row", StringComparison.OrdinalIgnoreCase) ||
            runspace.ResultSummaryText.Contains("group", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("Selected", runspace.SelectedResultSummaryText, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(runspace.SelectedResultSummaryText));
    }

    [AvaloniaFact]
    public async Task DocumentAreaShowsTabsWithoutSeparateHeaderBand()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var documentArea = shell.Window.FindControl<DocumentAreaView>("DocumentArea");
        Assert.NotNull(documentArea);

        Assert.Null(documentArea.FindControl<Button>("SaveAllDocumentsButton"));
        Assert.Null(documentArea.FindControl<Button>("NewDocumentHeaderButton"));

        var texts = documentArea.GetVisualDescendants().OfType<TextBlock>().Select(static block => block.Text).ToArray();
        Assert.DoesNotContain("Documents", texts);
        Assert.Contains("Workspace.ps1", texts);
    }

    [AvaloniaFact]
    public async Task InspectorSummarySelectionUpdatesPropertyDetailsAndSourceMetadata()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        runspace.CommandText = """
            [pscustomobject]@{
                Name = 'alpha'
                Count = 5
            }
            """;

        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() =>
            !runspace.IsBusy &&
            runspace.InspectorEntries.Count > 0 &&
            !string.IsNullOrWhiteSpace(runspace.InspectorSourceLabel) &&
            !string.IsNullOrWhiteSpace(runspace.InspectorStatsText));

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            runspace.SelectedInspectorEntry = runspace.InspectorEntries.First(entry =>
                string.Equals(entry.Name, "Name", StringComparison.Ordinal));
        });

        await UiTestHost.WaitForAsync(() =>
            string.Equals(runspace.SelectedPropertyName, "Name", StringComparison.Ordinal) &&
            runspace.SelectedPropertyValue.Contains("alpha", StringComparison.Ordinal) &&
            runspace.InspectorSourceLabel.Contains("Output", StringComparison.OrdinalIgnoreCase));

        Assert.Contains("summary entries", runspace.InspectorStatsText, StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async Task EditorSurfaceLoadsHighlightingAndParseFeedback()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        document.Text = "Get-Process | ForEach-Object {";

        shell.Window.Focus();
        shell.Window.KeyPress(Key.F8, RawInputModifiers.None, PhysicalKey.F8, null);
        await UiTestHost.WaitForAsync(() => document.ParseIssues.Count > 0);

        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window);
        await UiTestHost.WaitForAsync(() =>
            editor.Bounds.Height > 220 &&
            editor.Text.Contains("Get-Process", StringComparison.Ordinal));

        Assert.NotNull(editor.SyntaxHighlighting);
        Assert.True(editor.TextArea.LeftMargins.Count >= 2);
        Assert.True(editor.Bounds.Height > 220);
        Assert.True(document.HasParseIssues);
        Assert.Contains("issue", document.ParseSummary, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(document.ActiveParseIssue);

        var screenshotPath = await UiTestHost.CaptureAsync(shell.Window, "editor-surface.png", shell.ContentRoot);
        Assert.True(File.Exists(screenshotPath));
    }

    [AvaloniaFact]
    public async Task ParseIssueSelectionMovesCaretAndShowsInlineIssueContext()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        document.Text = """
            Get-Process |
            ForEach-Object {
            """;

        shell.Window.Focus();
        shell.Window.KeyPress(Key.F8, RawInputModifiers.None, PhysicalKey.F8, null);
        await UiTestHost.WaitForAsync(() => document.ParseIssues.Count > 0);

        var parseIssueList = UiTestHost.FindRequiredDescendant<ListBox>(shell.Window, "ParseIssueList");
        var nextIssueButton = UiTestHost.FindRequiredDescendant<Button>(shell.Window, "NextParseIssueButton");

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            parseIssueList.SelectedItem = document.ParseIssues[0];
        });

        await UiTestHost.WaitForAsync(() =>
            document.ActiveParseIssue is not null &&
            document.CaretLine == document.ParseIssues[0].Line &&
            document.CaretColumn == document.ParseIssues[0].Column);

        Assert.Contains(document.ParseIssues[0].Message, document.ActiveParseIssueSummary, StringComparison.OrdinalIgnoreCase);

        await Dispatcher.UIThread.InvokeAsync(() => nextIssueButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)));
        await UiTestHost.WaitForAsync(() => document.ActiveParseIssue is not null);

        var screenshotPath = await UiTestHost.CaptureAsync(shell.Window, "editor-parse-markers.png", shell.ContentRoot);
        Assert.True(File.Exists(screenshotPath));
    }

    [AvaloniaFact]
    public async Task DocumentTabHeaderReflectsParseBreakpointsBookmarksAndStopState()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);

        document.Text = """
            Write-Output "alpha"
            Write-Output "beta"
            Write-Output "gamma"
            {
            """;

        document.CaretLine = 2;
        document.CaretColumn = 1;
        document.CaretOffset = document.Text.IndexOf("Write-Output \"beta\"", StringComparison.Ordinal);

        shell.Window.Focus();
        shell.Window.KeyPress(Key.F9, RawInputModifiers.None, PhysicalKey.F9, null);
        await UiTestHost.WaitForAsync(() => document.BreakpointLines.Contains(2));

        shell.Window.KeyPress(Key.F2, RawInputModifiers.Control, PhysicalKey.F2, null);
        await UiTestHost.WaitForAsync(() => document.BookmarkLines.Contains(2));

        shell.Window.KeyPress(Key.F8, RawInputModifiers.None, PhysicalKey.F8, null);
        await UiTestHost.WaitForAsync(() => document.HasParseIssues);

        document.CurrentExecutionLine = 2;

        Assert.Contains("parse issue", document.StateSummary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("breakpoint", document.StateSummary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("bookmark", document.StateSummary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Stopped on line 2", document.StateSummary, StringComparison.Ordinal);

        var textValues = shell.Window.GetVisualDescendants().OfType<TextBlock>().Select(static block => block.Text).ToArray();
        Assert.Contains("!", textValues);
        Assert.Contains("●", textValues);
        Assert.Contains("◆", textValues);
        Assert.Contains("▶", textValues);

        runspace.IsDebuggerStopped = false;
    }

    [AvaloniaFact]
    public async Task EditorShowsCaretSummaryAndDebugBannerForStoppedLine()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            document.CaretLine = 4;
            document.CaretColumn = 7;
            document.CurrentExecutionLine = 4;
        });

        await UiTestHost.WaitForAsync(() =>
            shell.Window.GetVisualDescendants()
                .OfType<TextBlock>()
                .Any(block => string.Equals(block.Text, "Ln 4, Col 7", StringComparison.Ordinal)));

        Assert.Contains(
            shell.Window.GetVisualDescendants().OfType<TextBlock>().Select(static block => block.Text),
            static text => text?.Contains("Debugger stopped at line 4", StringComparison.Ordinal) == true);
    }

    [AvaloniaFact]
    public async Task StartupEditorShowsInitialDocumentAndLineNumbers()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window);

        await UiTestHost.WaitForAsync(() =>
            editor.Bounds.Height > 220 &&
            editor.Text.Contains("#region @1 Chart", StringComparison.Ordinal) &&
            editor.TextArea.LeftMargins.Count >= 2);

        Assert.Contains("Get-Process", editor.Text, StringComparison.Ordinal);
        Assert.True(editor.Options.HighlightCurrentLine);
        Assert.True(editor.TextArea.LeftMargins.Count >= 2);
    }

    [AvaloniaFact]
    public async Task ConsoleTranscriptShowsPowerShellPromptAfterCommandCompletion()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);

        await UiTestHost.WaitForAsync(() => !string.IsNullOrWhiteSpace(runspace.ConsoleTranscript));

        runspace.CommandText = "'prompt-check'";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() =>
            !runspace.IsBusy &&
            runspace.ConsoleTranscript.Contains("prompt-check", StringComparison.Ordinal) &&
            string.Equals(LastNonEmptyTranscriptLine(runspace.ConsoleTranscript), "PSA26>", StringComparison.Ordinal));

        var lastLine = LastNonEmptyTranscriptLine(runspace.ConsoleTranscript);
        Assert.Equal("PSA26>", lastLine);

        var screenshotPath = await UiTestHost.CaptureAsync(shell.Window, "console-prompt-surface.png", shell.ContentRoot);
        Assert.True(File.Exists(screenshotPath));
    }

    [AvaloniaFact]
    public async Task ClearHostClearsVisibleConsoleHistoryForActiveRunspace()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);

        runspace.CommandText = "'history-one'";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() =>
            !runspace.IsBusy &&
            runspace.TranscriptBlocks.Any(block => block.OutputTranscriptText.Contains("history-one", StringComparison.Ordinal)));

        runspace.CommandText = "cls";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() =>
            !runspace.IsBusy &&
            string.Equals(LastNonEmptyTranscriptLine(runspace.ConsoleTranscript), "PSA26>", StringComparison.Ordinal));

        Assert.DoesNotContain("history-one", runspace.ConsoleTranscript, StringComparison.Ordinal);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block =>
            block.HeaderPreview.Contains("cls", StringComparison.OrdinalIgnoreCase) ||
            block.OutputTranscriptText.Contains("history-one", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task SwitchingRunspacesRestoresPerRunspaceSelectedWorkspaceTabAndSurfaceContent()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspaceOne = Assert.Single(shell.ViewModel.Runspaces);
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace");
        Assert.NotNull(workspace);
        var tabs = workspace.FindControl<TabControl>("ResultTabControl");
        Assert.NotNull(tabs);

        runspaceOne.CommandText = "[xml]'<root><item>one</item></root>'";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspaceOne.IsBusy && runspaceOne.XmlText.Contains("<root>", StringComparison.Ordinal));
        await Dispatcher.UIThread.InvokeAsync(() => tabs.SelectedIndex = (int)RunspaceWorkspaceTab.Xml);
        await UiTestHost.WaitForAsync(() => runspaceOne.SelectedWorkspaceTab == RunspaceWorkspaceTab.Xml);

        await shell.ViewModel.NewRunspaceCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => shell.ViewModel.Runspaces.Count == 2);

        var runspaceTwo = shell.ViewModel.Runspaces[1];
        shell.ViewModel.SelectedRunspace = runspaceTwo;
        runspaceTwo.CommandText = """
            1..3 | ForEach-Object {
                [pscustomobject]@{ Label = "item$($_)"; Value = $_ * 2 }
            } | Out-PSAchart
            """;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspaceTwo.IsBusy && runspaceTwo.ChartDataRows.Count == 3);
        await Dispatcher.UIThread.InvokeAsync(() => tabs.SelectedIndex = (int)RunspaceWorkspaceTab.Chart);
        await UiTestHost.WaitForAsync(() => runspaceTwo.SelectedWorkspaceTab == RunspaceWorkspaceTab.Chart);

        shell.ViewModel.SelectedRunspace = runspaceOne;
        await UiTestHost.WaitForAsync(() =>
            ReferenceEquals(shell.ViewModel.SelectedRunspace, runspaceOne) &&
            tabs.SelectedIndex == (int)RunspaceWorkspaceTab.Xml &&
            runspaceOne.XmlText.Contains("<root>", StringComparison.Ordinal));

        shell.ViewModel.SelectedRunspace = runspaceTwo;
        await UiTestHost.WaitForAsync(() =>
            ReferenceEquals(shell.ViewModel.SelectedRunspace, runspaceTwo) &&
            tabs.SelectedIndex == (int)RunspaceWorkspaceTab.Chart &&
            runspaceTwo.ChartDataRows.Count == 3);
    }

    [AvaloniaFact]
    public async Task ConsoleTranscriptAutoSelectsNewestOutputBlock()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var transcriptList = UiTestHost.FindRequiredDescendant<ListBox>(shell.Window, "TranscriptHistoryList");

        runspace.CommandText = "1..40 | ForEach-Object { \"line-$($_)\" }";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() =>
            !runspace.IsBusy &&
            runspace.ConsoleTranscript.Contains("line-40", StringComparison.Ordinal));

        await UiTestHost.WaitForAsync(() =>
            runspace.SelectedTranscriptBlock is not null &&
            ReferenceEquals(runspace.SelectedTranscriptBlock, runspace.TranscriptBlocks.LastOrDefault()) &&
            ReferenceEquals(transcriptList.SelectedItem, runspace.SelectedTranscriptBlock));
    }

    [AvaloniaFact]
    public async Task TranscriptOutputDoesNotShowConsoleCategoryLabels()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var transcriptList = UiTestHost.FindRequiredDescendant<ListBox>(shell.Window, "TranscriptHistoryList");

        runspace.CommandText = "Get-Module | Select-Object -First 5 Name, Version";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() =>
            !runspace.IsBusy &&
            runspace.TranscriptBlocks.Any(block => block.HasCommandText && block.Entries.Count > 0));

        await Dispatcher.UIThread.InvokeAsync(() => shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!.FocusTranscriptHistory(latest: true));
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var visibleConsoleLabels = transcriptList
                .GetVisualDescendants()
                .OfType<TextBlock>()
                .Select(text => text.Text)
                .Where(text => string.Equals(text, "console", StringComparison.OrdinalIgnoreCase))
                .ToArray();

            Assert.Empty(visibleConsoleLabels);
        });
    }

    [AvaloniaFact]
    public async Task TranscriptHistoryHotkeysNavigateAndToggleExpansion()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace");
        Assert.NotNull(workspace);

        foreach (var command in new[] { "'alpha'", "'beta'", "'gamma'" })
        {
            runspace.CommandText = command;
            await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ConsoleTranscript.Contains(command.Trim('\''), StringComparison.Ordinal));
        }

        await UiTestHost.WaitForAsync(() => runspace.TranscriptBlocks.Count(block => block.HasCommandText) >= 3);
        await Dispatcher.UIThread.InvokeAsync(() => workspace.FocusTranscriptHistory(latest: true));

        shell.Window.KeyPress(Key.OemOpenBrackets, RawInputModifiers.Control, PhysicalKey.BracketLeft, null);
        await UiTestHost.WaitForAsync(() =>
            runspace.SelectedTranscriptBlock is not null &&
            runspace.SelectedTranscriptBlock.HeaderPreview.Contains("'beta'", StringComparison.Ordinal));

        shell.Window.KeyPress(Key.OemOpenBrackets, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.BracketLeft, null);
        await UiTestHost.WaitForAsync(() => runspace.SelectedTranscriptBlock is not null && !runspace.SelectedTranscriptBlock.IsExpanded);

        shell.Window.KeyPress(Key.OemCloseBrackets, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.BracketRight, null);
        await UiTestHost.WaitForAsync(() => runspace.SelectedTranscriptBlock is not null && runspace.SelectedTranscriptBlock.IsExpanded);

        await Dispatcher.UIThread.InvokeAsync(() => workspace.FocusTranscriptHistory(latest: true));
        shell.Window.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
        await UiTestHost.WaitForAsync(() =>
            runspace.SelectedTranscriptBlock is not null &&
            runspace.SelectedTranscriptBlock.HeaderPreview.Contains("'beta'", StringComparison.Ordinal));

        shell.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await UiTestHost.WaitForAsync(() => runspace.SelectedTranscriptBlock is not null && !runspace.SelectedTranscriptBlock.IsExpanded);

        shell.Window.KeyPress(Key.OemBackslash, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.Backslash, null);
        await UiTestHost.WaitForAsync(() =>
            runspace.SelectedTranscriptBlock is not null &&
            runspace.SelectedTranscriptBlock.HeaderPreview.Contains("'gamma'", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task BurstOutputKeepsUiResponsiveWhileSwitchingTabs()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace");
        Assert.NotNull(workspace);
        var tabs = workspace.FindControl<TabControl>("ResultTabControl");
        Assert.NotNull(tabs);

        runspace.CommandText = """
            1..150 | ForEach-Object {
                [pscustomobject]@{ Name = "proc$($_)"; Id = $_ }
                Start-Sleep -Milliseconds 5
            }
            """;

        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => runspace.IsBusy && runspace.ConsoleEntries.Count > 0, timeoutMs: 12000);

        await Dispatcher.UIThread.InvokeAsync(() => tabs.SelectedIndex = 2);
        await UiTestHost.WaitForAsync(() => tabs.SelectedIndex == 2, timeoutMs: 4000);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ResultRows.Count >= 150, timeoutMs: 12000);
    }

    [AvaloniaFact]
    public async Task EditorCompletionPopupShowsDotNetMemberCompletions()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);

        const string prefix = "[string]::IsNullOrE";
        const string suffix = " | Out-String";
        document.Text = "'unchanged'\n" + prefix + suffix;
        document.CaretOffset = document.Text.Length - suffix.Length;

        await UiTestHost.WaitForAsync(() =>
        {
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window);
            return string.Equals(editor.Text, document.Text, StringComparison.Ordinal);
        });

        await Dispatcher.UIThread.InvokeAsync(() => editorView.FocusEditor());
        shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);

        await UiTestHost.WaitForAsync(() => editorView.VisibleCompletionItems.Contains("IsNullOrEmpty("));

        var screenshotPath = await UiTestHost.CaptureAsync(shell.Window, "editor-intellisense-surface.png", shell.ContentRoot);
        Assert.True(File.Exists(screenshotPath));
        shell.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.Equal("'unchanged'\n[string]::IsNullOrEmpty(" + suffix, document.Text);
    }

    [AvaloniaFact]
    public async Task CompletionExposesAllLiveMembersOnBothSurfaces()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window);
        var commandBox = UiTestHost.FindRequiredDescendant<TextBox>(shell.Window, "CommandBox");
        var properties = string.Join("; ", Enumerable.Range(1, 32).Select(i => $"Member{i:D2} = {i}"));
        runspace.CommandText = $"$completionRow = [pscustomobject]@{{ {properties} }}";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);

        const string prefix = "$completionRow.";
        const string suffix = " | Out-String";
        commandBox.Text = prefix + suffix;
        commandBox.CaretIndex = prefix.Length;
        commandBox.Focus();
        shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => runspace.CommandSuggestions.Any(item => item.CompletionText == "Member32"));

        document.Text = prefix + suffix;
        document.CaretOffset = prefix.Length;
        editorView.FocusEditor();
        shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);

        await UiTestHost.WaitForAsync(() => editorView.IsCompletionWindowOpen);
        Assert.Contains("Member32", editorView.VisibleCompletionItems);
        for (var i = 1; i < 32; i++)
        {
            shell.Window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        }

        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);

        Assert.Equal(prefix + "Member32" + suffix, document.Text);
        Assert.Equal((prefix + "Member32").Length, editor.CaretOffset);
        Assert.False(editorView.IsCompletionWindowOpen);
    }

    [AvaloniaFact]
    public async Task EditorCompletionDoesNotCommitWhenTypingMemberOperator()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        runspace.CommandText = "$completionRow = [pscustomobject]@{ UniqueMember = 42 }";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);

        document.Text = "$completionRow";
        document.CaretOffset = document.Text.Length;
        editorView.FocusEditor();
        shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => editorView.IsCompletionWindowOpen);

        shell.Window.KeyTextInput(".");

        await UiTestHost.WaitForAsync(() => editorView.VisibleCompletionItems.Contains("UniqueMember"));
        Assert.Equal("$completionRow.", document.Text);
        shell.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.Equal("$completionRow.UniqueMember", document.Text);
    }

    [AvaloniaFact]
    public async Task EditorCompletionDoesNotReopenAfterEditingWhileRunspaceIsBusy()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        document.Text = "[string]::IsNullOrE";
        document.CaretOffset = document.Text.Length;
        editorView.FocusEditor();

        runspace.CommandText = "Start-Sleep -Seconds 30";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        var pendingCompletion = editorView.ShowCompletionForTestingAsync();
        try
        {
            Assert.False(pendingCompletion.IsCompleted);
            document.Text = "'new input'";
        }
        finally
        {
            await shell.ViewModel.StopCommand.ExecuteAsync(null);
        }

        await pendingCompletion;
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy);

        Assert.False(editorView.IsCompletionWindowOpen);
        Assert.Equal("'new input'", document.Text);
    }

    [AvaloniaFact]
    public async Task CommandCompletionDiscardsOldCaretAndInsertsLiveAliasParameterWithTab()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var commandBox = UiTestHost.FindRequiredDescendant<TextBox>(shell.Window, "CommandBox");
        runspace.CommandText = "function Get-PsaCompletionProbe { param([string]$Temperature) }; Set-Alias psaprobe Get-PsaCompletionProbe";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);

        const string prefix = "psaprobe -Tem";
        const string suffix = " | Sort-Object -Des";
        commandBox.Text = prefix + suffix;
        commandBox.CaretIndex = (prefix + suffix).Length;
        commandBox.Focus();
        shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => runspace.CommandSuggestions.Any(item => item.CompletionText == "-Descending"));

        commandBox.CaretIndex = prefix.Length;
        Assert.Null(shell.ViewModel.ApplySelectedCommandSuggestion(commandBox.CaretIndex));
        Assert.Equal(prefix + suffix, commandBox.Text);
        shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => runspace.CommandSuggestions.Any(item => item.CompletionText == "-Temperature"));
        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);

        Assert.Equal("psaprobe -Temperature" + suffix, commandBox.Text);
        Assert.Equal("psaprobe -Temperature".Length, commandBox.CaretIndex);
    }

    [AvaloniaFact]
    public async Task CommandBoxCompletionUsesCaretAwareReplacementSpan()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace");
        Assert.NotNull(workspace);
        var commandBox = workspace.FindControl<TextBox>("CommandBox");
        Assert.NotNull(commandBox);

        const string script = "Get-Process -Na | Select-Object";
        var caretIndex = "Get-Process -Na".Length;

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            runspace.CommandText = script;
            runspace.CommandCaretIndex = caretIndex;
            commandBox.Text = script;
            commandBox.CaretIndex = caretIndex;
            commandBox.Focus();
        });

        await shell.ViewModel.ForceRefreshCommandSuggestionsAsync();
        await UiTestHost.WaitForAsync(() =>
            runspace.CommandSuggestions.Any(suggestion => string.Equals(suggestion.CompletionText, "-Name", StringComparison.Ordinal)));

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            runspace.SelectedCommandSuggestion = runspace.CommandSuggestions.First(suggestion =>
                string.Equals(suggestion.CompletionText, "-Name", StringComparison.Ordinal));
            var result = shell.ViewModel.ApplySelectedCommandSuggestion(commandBox.CaretIndex);
            Assert.NotNull(result);
            commandBox.CaretIndex = result.CaretIndex;
        });

        await UiTestHost.WaitForAsync(() =>
            string.Equals(runspace.CommandText, "Get-Process -Name | Select-Object", StringComparison.Ordinal) &&
            commandBox.CaretIndex == "Get-Process -Name".Length);
    }

    [AvaloniaFact]
    public async Task BookmarkHotkeysToggleAndNavigateBookmarks()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        document.Text = """
            'alpha'
            'beta'
            'gamma'
            """;

        document.CaretLine = 1;
        document.CaretColumn = 1;
        document.CaretOffset = 0;

        shell.Window.Focus();
        shell.Window.KeyPress(Key.F2, RawInputModifiers.Control, PhysicalKey.F2, null);
        await UiTestHost.WaitForAsync(() => document.BookmarkLines.Contains(1));

        document.CaretLine = 3;
        document.CaretColumn = 1;
        document.CaretOffset = document.Text.LastIndexOf("'gamma'", StringComparison.Ordinal);

        shell.Window.KeyPress(Key.F2, RawInputModifiers.Control, PhysicalKey.F2, null);
        await UiTestHost.WaitForAsync(() => document.BookmarkLines.Contains(3));

        document.CaretLine = 1;
        document.CaretColumn = 1;
        document.CaretOffset = 0;
        shell.Window.KeyPress(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null);
        await UiTestHost.WaitForAsync(() => document.CaretLine == 3);

        shell.Window.KeyPress(Key.F2, RawInputModifiers.Shift, PhysicalKey.F2, null);
        await UiTestHost.WaitForAsync(() => document.CaretLine == 1);
    }

    [AvaloniaFact]
    public async Task KeyboardToggleCanHideAndShowPropertyPane()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        Assert.True(shell.ViewModel.IsPropertyPaneVisible);

        shell.Window.Focus();
        shell.Window.KeyPress(Key.F4, RawInputModifiers.None, PhysicalKey.F4, null);
        await UiTestHost.WaitForAsync(() => !shell.ViewModel.IsPropertyPaneVisible);

        shell.Window.KeyPress(Key.F4, RawInputModifiers.None, PhysicalKey.F4, null);
        await UiTestHost.WaitForAsync(() => shell.ViewModel.IsPropertyPaneVisible);
    }

    [AvaloniaFact]
    public async Task F6RunsCurrentParagraphFromActiveDocument()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);

        document.Text = """
            'para-one'
            'para-two'

            'outside'
            """;
        document.CaretLine = 2;
        document.CaretColumn = 1;
        document.CaretOffset = document.Text.IndexOf("'para-two'", StringComparison.Ordinal);

        shell.Window.Focus();
        shell.Window.KeyPress(Key.F6, RawInputModifiers.None, PhysicalKey.F6, null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ConsoleTranscript.Contains("para-one", StringComparison.Ordinal));

        Assert.Contains("para-two", runspace.ConsoleTranscript, StringComparison.Ordinal);
        Assert.DoesNotContain("outside", runspace.ConsoleTranscript, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task FocusedEditorTypingAdvancesCaretToTheRight()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);

        document.Text = "alpha";
        document.CaretLine = 1;
        document.CaretColumn = 3;
        document.CaretOffset = 2;

        await UiTestHost.WaitForAsync(() =>
        {
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window);
            return string.Equals(editor.Text, "alpha", StringComparison.Ordinal) && editor.CaretOffset == 2;
        });

        await Dispatcher.UIThread.InvokeAsync(() => editorView.FocusEditor());
        shell.Window.KeyTextInput("X");
        await UiTestHost.WaitForAsync(() =>
            string.Equals(document.Text, "alXpha", StringComparison.Ordinal) &&
            document.CaretOffset == 3 &&
            document.CaretColumn == 4);

        shell.Window.KeyTextInput("Y");
        await UiTestHost.WaitForAsync(() =>
            string.Equals(document.Text, "alXYpha", StringComparison.Ordinal) &&
            document.CaretOffset == 4 &&
            document.CaretColumn == 5);
    }

    [AvaloniaFact]
    public async Task FocusedEditorEnterCreatesNewLineAndMovesCaretDown()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);

        document.Text = "alpha";
        document.CaretLine = 1;
        document.CaretColumn = 6;
        document.CaretOffset = 5;

        await UiTestHost.WaitForAsync(() =>
        {
            var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window);
            return string.Equals(editor.Text, "alpha", StringComparison.Ordinal) && editor.CaretOffset == 5;
        });

        await Dispatcher.UIThread.InvokeAsync(() => editorView.FocusEditor());
        shell.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");

        await UiTestHost.WaitForAsync(() =>
            string.Equals(document.Text, $"alpha{Environment.NewLine}", StringComparison.Ordinal) &&
            document.CaretLine == 2 &&
            document.CaretColumn == 1);
    }

    [AvaloniaFact]
    public async Task EditorFindReplaceAndGotoPanelsOperateOnActiveDocument()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window);

        document.Text = """
            alpha beta
            beta gamma
            gamma delta
            """;
        document.CaretLine = 1;
        document.CaretColumn = 1;
        document.CaretOffset = 0;

        await UiTestHost.WaitForAsync(() => string.Equals(editor.Text, document.Text, StringComparison.Ordinal));
        await Dispatcher.UIThread.InvokeAsync(() => editorView.FocusEditor());

        shell.Window.KeyPress(Key.H, RawInputModifiers.Control, PhysicalKey.H, null);
        var findPanel = UiTestHost.FindRequiredDescendant<Border>(shell.Window, "FindReplacePanel");
        var findBox = UiTestHost.FindRequiredDescendant<TextBox>(shell.Window, "FindTextBox");
        var replaceBox = UiTestHost.FindRequiredDescendant<TextBox>(shell.Window, "ReplaceTextBox");
        var replaceAllButton = UiTestHost.FindRequiredDescendant<Button>(shell.Window, "ReplaceAllButton");

        await UiTestHost.WaitForAsync(() => findPanel.IsVisible);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            findBox.Text = "beta";
            replaceBox.Text = "BETA";
            replaceAllButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        });

        await UiTestHost.WaitForAsync(() =>
            document.Text.Contains("BETA", StringComparison.Ordinal) &&
            !document.Text.Contains("beta", StringComparison.Ordinal));

        shell.Window.KeyPress(Key.G, RawInputModifiers.Control, PhysicalKey.G, null);
        var gotoPanel = UiTestHost.FindRequiredDescendant<Border>(shell.Window, "GotoLinePanel");
        var gotoBox = UiTestHost.FindRequiredDescendant<TextBox>(shell.Window, "GotoLineTextBox");
        var gotoButton = UiTestHost.FindRequiredDescendant<Button>(shell.Window, "GotoLineButton");

        await UiTestHost.WaitForAsync(() => gotoPanel.IsVisible);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            gotoBox.Text = "3";
            gotoButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        });

        await UiTestHost.WaitForAsync(() => document.CaretLine == 3);
    }

    [AvaloniaFact]
    public async Task EditorIndentCommentAndUncommentTransformSelection()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(shell.Window);

        document.Text = """
            Get-Process
            Get-Service
            """;

        await UiTestHost.WaitForAsync(() => string.Equals(editor.Text, document.Text, StringComparison.Ordinal));
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            editor.Select(0, editor.Text.Length);
            editorView.IndentSelection();
        });

        await UiTestHost.WaitForAsync(() =>
            document.Text.StartsWith("    Get-Process", StringComparison.Ordinal) &&
            document.Text.Contains($"{Environment.NewLine}    Get-Service", StringComparison.Ordinal));

        await Dispatcher.UIThread.InvokeAsync(editorView.CommentSelection);
        await UiTestHost.WaitForAsync(() =>
            document.Text.StartsWith("    #Get-Process", StringComparison.Ordinal) &&
            document.Text.Contains($"{Environment.NewLine}    #Get-Service", StringComparison.Ordinal));

        await Dispatcher.UIThread.InvokeAsync(editorView.UncommentSelection);
        await UiTestHost.WaitForAsync(() =>
            document.Text.StartsWith("    Get-Process", StringComparison.Ordinal) &&
            document.Text.Contains($"{Environment.NewLine}    Get-Service", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task SnippetMenuPopulatesAndInsertsSnippetIntoActiveDocument()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        await UiTestHost.WaitForAsync(() => shell.ViewModel.Snippets.Count > 0);

        await Dispatcher.UIThread.InvokeAsync(() => shell.ViewModel.NewDocumentCommand.Execute(null));
        var document = shell.ViewModel.SelectedDocument;
        Assert.NotNull(document);

        var snippetMenu = shell.Window.FindControl<MenuItem>("InsertSnippetMenuItem");
        Assert.NotNull(snippetMenu);
        await UiTestHost.WaitForAsync(() => snippetMenu.Items.OfType<MenuItem>().Any());

        var snippet = shell.ViewModel.Snippets[0];
        var snippetItem = snippetMenu.Items.OfType<MenuItem>()
            .FirstOrDefault(item => Equals(item.Tag, snippet));
        Assert.NotNull(snippetItem);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            snippetItem.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        });

        await UiTestHost.WaitForAsync(() => document.Text.Contains(snippet.ScriptText, StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task CommandBarEnterAndHistoryNavigationWork()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var commandBox = UiTestHost.FindRequiredDescendant<TextBox>(shell.Window, "CommandBox");
        var runspace = Assert.Single(shell.ViewModel.Runspaces);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            commandBox.Focus();
            commandBox.Text = "'history-one'";
        });

        shell.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ConsoleTranscript.Contains("history-one", StringComparison.Ordinal));

        shell.Window.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
        await UiTestHost.WaitForAsync(() => string.Equals(runspace.CommandText, "'history-one'", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task SaveAllRevertAndOpenContainingFolderSupportDocumentLifecycle()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var root = Directory.CreateTempSubdirectory("psa-doc-lifecycle");

        try
        {
            var fileA = Path.Combine(root.FullName, "alpha.ps1");
            var fileB = Path.Combine(root.FullName, "beta.ps1");
            await File.WriteAllTextAsync(fileA, "'alpha'");
            await File.WriteAllTextAsync(fileB, "'beta'");

            await shell.ViewModel.OpenDocumentFromPathAsync(fileA);
            await shell.ViewModel.OpenDocumentFromPathAsync(fileB);

            var alpha = shell.ViewModel.Documents.First(document => string.Equals(document.SourcePath, fileA, StringComparison.Ordinal));
            var beta = shell.ViewModel.Documents.First(document => string.Equals(document.SourcePath, fileB, StringComparison.Ordinal));

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                alpha.Text = "'alpha-updated'";
                beta.Text = "'beta-updated'";
                shell.ViewModel.SelectedDocument = alpha;
            });

            await shell.ViewModel.SaveAllDocumentsAsync();
            Assert.Equal("'alpha-updated'", await File.ReadAllTextAsync(fileA));
            Assert.Equal("'beta-updated'", await File.ReadAllTextAsync(fileB));

            await File.WriteAllTextAsync(fileA, "'alpha-from-disk'");
            await shell.ViewModel.RevertSelectedDocumentAsync();
            await UiTestHost.WaitForAsync(() =>
                string.Equals(alpha.Text, "'alpha-from-disk'", StringComparison.Ordinal) &&
                !alpha.IsDirty);

            await shell.ViewModel.OpenContainingFolderForSelectedDocumentAsync();
            await UiTestHost.WaitForAsync(() =>
                string.Equals(shell.ViewModel.WorkspaceFolderPath, root.FullName, StringComparison.Ordinal) &&
                shell.ViewModel.FileExplorerItems.Count > 0);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task CloseOtherDocumentsLeavesOnlySelectedDocument()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            shell.ViewModel.NewDocumentCommand.Execute(null);
            shell.ViewModel.NewDocumentCommand.Execute(null);
        });

        Assert.True(shell.ViewModel.Documents.Count >= 3);
        var keep = shell.ViewModel.Documents[1];

        await Dispatcher.UIThread.InvokeAsync(() => shell.ViewModel.SelectedDocument = keep);
        await shell.ViewModel.CloseOtherDocumentsCommand.ExecuteAsync(keep);

        Assert.Single(shell.ViewModel.Documents);
        Assert.Same(keep, shell.ViewModel.SelectedDocument);
    }

    [AvaloniaFact]
    public async Task F7RunsCurrentLineFromActiveDocument()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);

        document.Text = """
            'line-one'
            'line-two'
            """;
        document.CaretLine = 2;
        document.CaretColumn = 1;
        document.CaretOffset = document.Text.IndexOf("'line-two'", StringComparison.Ordinal);

        shell.Window.Focus();
        shell.Window.KeyPress(Key.F7, RawInputModifiers.None, PhysicalKey.F7, null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ConsoleTranscript.Contains("line-two", StringComparison.Ordinal));

        Assert.DoesNotContain("line-one", runspace.ConsoleTranscript, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task DebugHotkeysMarkStoppedExecutionLineInEditor()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);

        document.Text = """
            param(
                [string]$Name = "Debugger"
            )

            $greeting = "hello-$Name"
            Write-Output "pre-break"
            Write-Output $greeting
            Write-Output "post-break"
            """;
        document.CaretLine = 6;
        document.CaretColumn = 1;
        document.CaretOffset = document.Text.IndexOf("Write-Output \"pre-break\"", StringComparison.Ordinal);

        shell.Window.Focus();
        shell.Window.KeyPress(Key.F9, RawInputModifiers.None, PhysicalKey.F9, null);
        await UiTestHost.WaitForAsync(() => document.BreakpointLines.Contains(6));

        shell.Window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        await UiTestHost.WaitForAsync(() =>
            runspace.IsDebuggerStopped &&
            document.CurrentExecutionLine == 6,
            timeoutMs: 12000);

        shell.Window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        await UiTestHost.WaitForAsync(() =>
            !runspace.IsBusy &&
            !runspace.IsDebuggerStopped &&
            document.CurrentExecutionLine is null,
            timeoutMs: 12000);
    }

    [AvaloniaFact]
    public async Task BreakpointManagerNavigatesAndDisablesBreakpointsWhilePaused()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var path = TestPaths.GetFixturePath("debug-script.ps1");
        await shell.ViewModel.OpenDocumentFromPathAsync(path);
        var document = Assert.IsType<DocumentTabViewModel>(shell.ViewModel.SelectedDocument);

        shell.Window.Focus();
        foreach (var line in new[] { 6, 7 })
        {
            document.CaretLine = line;
            shell.Window.KeyPress(Key.F9, RawInputModifiers.None, PhysicalKey.F9, null);
            await UiTestHost.WaitForAsync(() => document.BreakpointLines.Contains(line));
        }

        shell.Window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 6);

        var menuItem = shell.Window.FindControl<MenuItem>("BreakpointsMenuItem");
        Assert.NotNull(menuItem);
        menuItem.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        var manager = Assert.Single(shell.Window.OwnedWindows.OfType<BreakpointsWindow>());
        var grid = Assert.IsType<DataGrid>(manager.FindControl<DataGrid>("BreakpointGrid"));
        var toggle = Assert.IsType<Button>(manager.FindControl<Button>("ToggleBreakpointEnabledButton"));
        var navigate = Assert.IsType<Button>(manager.FindControl<Button>("GoToBreakpointButton"));
        var remove = Assert.IsType<Button>(manager.FindControl<Button>("RemoveBreakpointButton"));
        var second = runspace.Breakpoints.Single(breakpoint => breakpoint.Line == 7);
        grid.SelectedItem = second;
        Assert.Equal("Disable", toggle.Content);
        Invoke(navigate);
        await UiTestHost.WaitForAsync(() => document.CaretLine == 7);
        Assert.Equal(6, document.CurrentExecutionLine);

        Invoke(toggle);
        await UiTestHost.WaitForAsync(() => document.DisabledBreakpointLines.SequenceEqual([7]));
        Assert.Same(second, grid.SelectedItem);
        Assert.Equal("Enable", toggle.Content);
        Assert.Equal([6, 7], document.BreakpointLines.ToArray());
        await UiTestHost.WaitForAsync(() => grid.GetVisualDescendants()
            .OfType<TextBlock>().Any(static text => text.Text == "Disabled"));
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(manager, "breakpoint-manager.png", shell.ContentRoot)));

        shell.Window.Focus();
        shell.Window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && !runspace.IsDebuggerStopped);
        Assert.Contains("post-break", runspace.ConsoleTranscript, StringComparison.Ordinal);

        await shell.ViewModel.NewRunspaceCommand.ExecuteAsync(null);
        Assert.NotSame(runspace, shell.ViewModel.SelectedRunspace);
        Assert.Empty(document.BreakpointLines);
        Assert.Null(grid.SelectedItem);
        shell.ViewModel.SelectedRunspace = runspace;
        Assert.Equal([6, 7], document.BreakpointLines.ToArray());
        Assert.Equal([7], document.DisabledBreakpointLines.ToArray());
        grid.SelectedItem = second;
        Invoke(remove);
        await UiTestHost.WaitForAsync(() => document.BreakpointLines.SequenceEqual([6]));
        Assert.Empty(document.DisabledBreakpointLines);
        Assert.Single(runspace.Breakpoints);

        shell.ViewModel.CloseSelectedDocumentCommand.Execute(null);
        Assert.DoesNotContain(document, shell.ViewModel.Documents);
        grid.SelectedItem = Assert.Single(runspace.Breakpoints);
        Invoke(navigate);
        await UiTestHost.WaitForAsync(() =>
            shell.ViewModel.SelectedDocument is { CaretLine: 6 } opened && opened.SourcePath == path);

        static void Invoke(Button button)
        {
            Assert.True(button.IsEnabled);
            ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
        }
    }

    [AvaloniaFact]
    public async Task DebuggingUnsavedEditsDoesNotOverwriteSavedSource()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var ct = TestContext.Current.CancellationToken;
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var directory = Path.Combine(shell.ContentRoot, "Agentworking", "DebugTests");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{Guid.NewGuid():N}.ps1");
        const string saved = "'line-one'\n'line-two'\n'original'\n$PSCommandPath";
        await File.WriteAllTextAsync(path, saved, ct);

        try
        {
            await shell.ViewModel.OpenDocumentFromPathAsync(path, ct);
            var document = Assert.IsType<DocumentTabViewModel>(shell.ViewModel.SelectedDocument);
            document.CaretLine = 2;
            await shell.ViewModel.ToggleBreakpointCommand.ExecuteAsync(null);

            document.Text = saved.Replace("original", "unsaved-edit", StringComparison.Ordinal);
            document.CaretLine = 3;
            await shell.ViewModel.ToggleBreakpointCommand.ExecuteAsync(null);
            Assert.Equal(saved, await File.ReadAllTextAsync(path, ct));
            Assert.All(runspace.Breakpoints, breakpoint => Assert.Equal(path, breakpoint.Path));

            await shell.ViewModel.DebugDocumentCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 2);
            await shell.ViewModel.ContinueDebugCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 3);
            Assert.Equal(saved, await File.ReadAllTextAsync(path, ct));
            await shell.ViewModel.ContinueDebugCommand.ExecuteAsync(null);
            await UiTestHost.WaitForAsync(() => !runspace.IsBusy);
            Assert.Contains("unsaved-edit", runspace.ConsoleTranscript, StringComparison.Ordinal);
            Assert.Contains(path, runspace.ResultRows.OfType<string>());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [AvaloniaFact]
    public async Task DebuggerPaneShowsFramesLocalsAndFrameScopedWatches()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);

        document.Text = """
            function Invoke-Outer {
                $outerValue = 'outer-value'
                Invoke-Inner
            }

            function Invoke-Inner {
                $innerValue = 'inner-value'
                Write-Output $innerValue
            }

            Invoke-Outer
            """;
        document.CaretLine = 8;
        document.CaretColumn = 1;
        document.CaretOffset = document.Text.IndexOf("Write-Output $innerValue", StringComparison.Ordinal);

        shell.Window.Focus();
        shell.Window.KeyPress(Key.F9, RawInputModifiers.None, PhysicalKey.F9, null);
        await UiTestHost.WaitForAsync(() => document.BreakpointLines.Contains(8));

        shell.Window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        await UiTestHost.WaitForAsync(() =>
            runspace.IsDebuggerStopped &&
            runspace.CallStackFrames.Count >= 2,
            timeoutMs: 12000);

        await UiTestHost.WaitForAsync(() =>
            runspace.DebuggerLocals.Any(local => string.Equals(local.Name, "innerValue", StringComparison.Ordinal)));

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            runspace.SelectedCallStackFrame = runspace.CallStackFrames.First(frame =>
                frame.FrameInfo.Locals.Any(local => string.Equals(local.Name, "outerValue", StringComparison.Ordinal)));
        });

        await UiTestHost.WaitForAsync(() =>
            runspace.DebuggerLocals.Any(local => string.Equals(local.Name, "outerValue", StringComparison.Ordinal)));

        runspace.WatchExpressionInput = "$outerValue";
        await shell.ViewModel.EvaluateWatchExpressionCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() =>
            runspace.WatchEntries.Any(entry =>
                string.Equals(entry.Expression, "$outerValue", StringComparison.Ordinal) &&
                entry.DisplayValue.Contains("outer-value", StringComparison.Ordinal)));

        var debuggerScreenshotPath = await UiTestHost.CaptureAsync(shell.Window, "debugger-surface.png", shell.ContentRoot);
        Assert.True(File.Exists(debuggerScreenshotPath));
    }

    [AvaloniaFact]
    public async Task DebuggerWatchInputEnterEvaluatesAndSelectedWatchRepopulatesEditor()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);

        document.Text = """
            function Invoke-Outer {
                $outerValue = 'outer-value'
                Invoke-Inner
            }

            function Invoke-Inner {
                $innerValue = 'inner-value'
                Write-Output $innerValue
            }

            Invoke-Outer
            """;
        document.CaretLine = 8;
        document.CaretColumn = 1;
        document.CaretOffset = document.Text.IndexOf("Write-Output $innerValue", StringComparison.Ordinal);

        shell.Window.Focus();
        shell.Window.KeyPress(Key.F9, RawInputModifiers.None, PhysicalKey.F9, null);
        await UiTestHost.WaitForAsync(() => document.BreakpointLines.Contains(8));

        shell.Window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && runspace.CallStackFrames.Count >= 2, timeoutMs: 12000);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            runspace.SelectedCallStackFrame = runspace.CallStackFrames.First(frame =>
                frame.FrameInfo.Locals.Any(local => string.Equals(local.Name, "outerValue", StringComparison.Ordinal)));
        });

        await UiTestHost.WaitForAsync(() =>
            runspace.DebuggerFrameSummary.Contains("Invoke-Outer", StringComparison.Ordinal) &&
            runspace.DebuggerLocals.Any(local => string.Equals(local.Name, "outerValue", StringComparison.Ordinal)));

        var debuggerModeButton = shell.Window.FindControl<ToggleButton>("InspectorDebuggerModeButton");
        Assert.NotNull(debuggerModeButton);
        await Dispatcher.UIThread.InvokeAsync(() =>
            debuggerModeButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)));
        var debuggerView = shell.Window.FindControl<DebuggerToolView>("InspectorDebuggerView");
        Assert.NotNull(debuggerView);
        await UiTestHost.WaitForAsync(() => debuggerView.IsVisible);
        var watchInput = debuggerView.FindControl<TextBox>("WatchExpressionInputBox");
        Assert.NotNull(watchInput);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            watchInput.Focus();
            watchInput.Text = "$outerValue";
        });

        shell.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
        await UiTestHost.WaitForAsync(() =>
            runspace.WatchEntries.Any(entry =>
                string.Equals(entry.Expression, "$outerValue", StringComparison.Ordinal) &&
                entry.DisplayValue.Contains("outer-value", StringComparison.Ordinal)));

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            runspace.SelectedWatchEntry = runspace.WatchEntries.First(entry => string.Equals(entry.Expression, "$outerValue", StringComparison.Ordinal));
        });

        Assert.Empty(runspace.WatchExpressionInput);
    }

    [AvaloniaFact]
    public async Task IdleDebuggerAllowsDeferredWatchAddAndLiveEvaluation()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);

        runspace.CommandText = "$script:a = 'alpha'";
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && string.Equals(runspace.StatusText, "Completed with 0 outputs and 0 errors.", StringComparison.Ordinal));

        runspace.WatchExpressionInput = "$script:a";
        Assert.True(shell.ViewModel.EvaluateWatchExpressionCommand.CanExecute(null));
        Assert.True(shell.ViewModel.EvaluateWatchNowCommand.CanExecute(null));

        await shell.ViewModel.EvaluateWatchExpressionCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() =>
            runspace.WatchEntries.Any(entry =>
                string.Equals(entry.Expression, "$script:a", StringComparison.Ordinal) &&
                string.Equals(entry.StateText, "Deferred", StringComparison.Ordinal) &&
                entry.DisplayValue.Contains("deferred", StringComparison.OrdinalIgnoreCase)));

        await shell.ViewModel.EvaluateWatchNowCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() =>
            runspace.WatchEntries.Any(entry =>
                string.Equals(entry.Expression, "$script:a", StringComparison.Ordinal) &&
                string.Equals(entry.StateText, "Ready", StringComparison.Ordinal) &&
                string.Equals(entry.SourceText, "Live runspace", StringComparison.Ordinal) &&
                entry.DisplayValue.Contains("alpha", StringComparison.Ordinal)));
    }

    [AvaloniaFact]
    public async Task DebuggerPinnedCommandWatchRetainsItsFrameValueUntilRefresh()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);

        document.Text = """
            function Invoke-Outer {
                $outerValue = 'outer-value'
                Invoke-Inner
            }

            function Invoke-Inner {
                $innerValue = 'inner-value'
                Write-Output $innerValue
            }

            Invoke-Outer
            """;
        document.CaretLine = 8;
        document.CaretColumn = 1;
        document.CaretOffset = document.Text.IndexOf("Write-Output $innerValue", StringComparison.Ordinal);

        shell.Window.Focus();
        shell.Window.KeyPress(Key.F9, RawInputModifiers.None, PhysicalKey.F9, null);
        await UiTestHost.WaitForAsync(() => document.BreakpointLines.Contains(8));

        shell.Window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && runspace.CallStackFrames.Count >= 2, timeoutMs: 12000);

        await Dispatcher.UIThread.InvokeAsync(() =>
            runspace.SelectedCallStackFrame = runspace.CallStackFrames.First(frame =>
                frame.FrameInfo.Locals.Any(local => string.Equals(local.Name, "outerValue", StringComparison.Ordinal))));

        await UiTestHost.WaitForAsync(() =>
            runspace.DebuggerLocals.Any(local => string.Equals(local.Name, "outerValue", StringComparison.Ordinal)));

        // Explicit caller evaluation uses an isolated child scope. Unqualified lookup inherits caller locals.
        const string expression = "Get-Variable outerValue -ValueOnly -ErrorAction SilentlyContinue";
        runspace.WatchExpressionInput = expression;
        await shell.ViewModel.EvaluateWatchExpressionCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() =>
            runspace.WatchEntries.Any(entry =>
                string.Equals(entry.Expression, expression, StringComparison.Ordinal) &&
                entry.DisplayValue.Contains("outer-value", StringComparison.Ordinal)));

        var watchEntry = runspace.WatchEntries.Single(entry =>
            string.Equals(entry.Expression, expression, StringComparison.Ordinal));
        var capturedFrame = watchEntry.LastUpdatedFrame;

        await Dispatcher.UIThread.InvokeAsync(() =>
            shell.ViewModel.TogglePinWatchEntryCommand.Execute(watchEntry));
        await UiTestHost.WaitForAsync(() =>
            runspace.PinnedWatchEntries.Count == 1 &&
            runspace.PinnedWatchEntries[0].IsPinned &&
            string.Equals(runspace.PinnedWatchEntries[0].Expression, watchEntry.Expression, StringComparison.Ordinal));

        await Dispatcher.UIThread.InvokeAsync(() =>
            runspace.SelectedCallStackFrame = runspace.CallStackFrames.First(frame =>
                frame.FrameInfo.Locals.Any(local => string.Equals(local.Name, "innerValue", StringComparison.Ordinal))));

        await UiTestHost.WaitForAsync(() =>
            watchEntry.EvaluationState == DebuggerWatchEvaluationState.ManualOnly &&
            watchEntry.IsStale &&
            watchEntry.DisplayValue.Contains("outer-value", StringComparison.Ordinal));
        Assert.Equal(capturedFrame, watchEntry.LastUpdatedFrame);
        Assert.Equal($"Last frame value • {capturedFrame}", watchEntry.SourceText);
        Assert.Null(watchEntry.RawValue);

        await Dispatcher.UIThread.InvokeAsync(() =>
            runspace.SelectedCallStackFrame = runspace.CallStackFrames.First(frame =>
                frame.FrameInfo.Locals.Any(local => string.Equals(local.Name, "outerValue", StringComparison.Ordinal))));

        await shell.ViewModel.RefreshWatchEntryCommand.ExecuteAsync(watchEntry);
        await UiTestHost.WaitForAsync(() =>
            string.Equals(watchEntry.Status, "Ready", StringComparison.Ordinal) &&
            !watchEntry.IsStale &&
            watchEntry.DisplayValue.Contains("outer-value", StringComparison.Ordinal) &&
            runspace.PinnedWatchEntries.Count == 1);

        var debuggerView = shell.Window.FindControl<DebuggerToolView>("InspectorDebuggerView");
        Assert.NotNull(debuggerView);
        var pinnedWatchList = debuggerView.FindControl<ListBox>("PinnedWatchList");
        Assert.NotNull(pinnedWatchList);
        Assert.Single(runspace.PinnedWatchEntries);
    }

    [AvaloniaFact]
    public async Task PausedWatchStaysOutOfTranscriptAndResultsWhileDebuggerConsolePublishes()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);

        document.Text = """
            param(
                [string]$Name = "Debugger"
            )

            $greeting = "hello-$Name"
            Write-Output "pre-break"
            Write-Output $greeting
            Write-Output "post-break"
            """;
        document.CaretLine = 6;
        document.CaretColumn = 1;
        document.CaretOffset = document.Text.IndexOf("Write-Output \"pre-break\"", StringComparison.Ordinal);

        shell.Window.Focus();
        shell.Window.KeyPress(Key.F9, RawInputModifiers.None, PhysicalKey.F9, null);
        await UiTestHost.WaitForAsync(() => document.BreakpointLines.Contains(6));

        shell.Window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 6, timeoutMs: 12000);

        const string watchText = "Write-Output 'paused-watch-only'";
        var transcriptBeforeWatch = runspace.ConsoleTranscript;
        var resultsBeforeWatch = runspace.ResultRows.ToArray();
        await Dispatcher.UIThread.InvokeAsync(() => runspace.WatchExpressionInput = watchText);
        await shell.ViewModel.EvaluateWatchExpressionCommand.ExecuteAsync(null);
        Assert.Contains("paused-watch-only", Assert.Single(runspace.WatchEntries).DisplayValue, StringComparison.Ordinal);
        Assert.Equal(transcriptBeforeWatch, runspace.ConsoleTranscript);
        Assert.Equal(resultsBeforeWatch, runspace.ResultRows.ToArray());

        const string consoleCommand = "Write-Output 'debug-console-value'; $Host.UI.WriteLine('debug-console-visible')";
        await Dispatcher.UIThread.InvokeAsync(() => runspace.CommandText = consoleCommand);
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);

        await UiTestHost.WaitForAsync(() => runspace.ResultRows.Contains("debug-console-value"));

        Assert.True(runspace.IsDebuggerStopped);
        Assert.Empty(runspace.CommandText);
        Assert.Contains("Debugger command completed", runspace.StatusText, StringComparison.Ordinal);
        Assert.Contains(runspace.TranscriptBlocks, block => block.HasCommandText && block.CommandText == consoleCommand);
        Assert.Contains(runspace.ConsoleEntries, entry => entry.Text == "debug-console-visible");
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.CommandText.Contains(watchText, StringComparison.Ordinal));
        Assert.DoesNotContain("paused-watch-only", runspace.ConsoleTranscript, StringComparison.Ordinal);
        Assert.DoesNotContain("paused-watch-only", runspace.ResultRows);
    }

    [AvaloniaFact]
    public async Task StepHotkeysMoveStoppedLocationAcrossFrames()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);

        document.Text = """
            function Invoke-Inner {
                Write-Output "inner-start"
                Write-Output "inner-end"
            }

            Write-Output "before"
            Invoke-Inner
            Write-Output "after"
            """;
        document.CaretLine = 7;
        document.CaretColumn = 1;
        document.CaretOffset = document.Text.LastIndexOf("Invoke-Inner", StringComparison.Ordinal);

        shell.Window.Focus();
        shell.Window.KeyPress(Key.F9, RawInputModifiers.None, PhysicalKey.F9, null);
        await UiTestHost.WaitForAsync(() => document.BreakpointLines.Contains(7));

        shell.Window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 7, timeoutMs: 12000);

        shell.Window.KeyPress(Key.F11, RawInputModifiers.None, PhysicalKey.F11, null);
        await UiTestHost.WaitForAsync(() =>
            runspace.IsDebuggerStopped &&
            document.CurrentExecutionLine is >= 1 and <= 3 &&
            runspace.CallStackFrames.Any(frame => frame.FunctionName.Contains("Invoke-Inner", StringComparison.Ordinal)),
            timeoutMs: 12000);

        shell.Window.KeyPress(Key.F11, RawInputModifiers.Shift, PhysicalKey.F11, null);
        await UiTestHost.WaitForAsync(() => runspace.IsDebuggerStopped && document.CurrentExecutionLine == 8, timeoutMs: 12000);
    }

    [AvaloniaFact]
    public async Task RegionCommandRunsFromDocumentInRealUiShell()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);

        document.Text = """
            #region @1 deterministic
            'region-hit'
            #endregion
            """;
        document.CaretLine = 1;
        document.CaretColumn = 1;
        document.CaretOffset = 0;

        await shell.ViewModel.RunRegion1Command.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.ConsoleTranscript.Contains("region-hit", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task FocusedEditorCtrl1RunsMatchingRegionHotkey()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var editorView = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);

        document.Text = """
            #region @1 deterministic
            'region-hit'
            #endregion

            #region @2 ignore
            'region-two'
            #endregion
            """;
        document.CaretLine = 1;
        document.CaretColumn = 1;
        document.CaretOffset = 0;

        await Dispatcher.UIThread.InvokeAsync(() => editorView.FocusEditor());
        shell.Window.KeyPress(Key.D1, RawInputModifiers.Control, PhysicalKey.Digit1, null);

        await UiTestHost.WaitForAsync(() =>
            !runspace.IsBusy &&
            runspace.ConsoleTranscript.Contains("region-hit", StringComparison.Ordinal));

        Assert.DoesNotContain("region-two", runspace.ConsoleTranscript, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task FileExplorerOpensFilesAndTracksDirtySaveState()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var root = Directory.CreateTempSubdirectory("psa-explorer");

        try
        {
            var scriptPath = Path.Combine(root.FullName, "sample.ps1");
            await File.WriteAllTextAsync(scriptPath, "'from-file'");

            await shell.ViewModel.OpenFolderAsync(root.FullName);
            await UiTestHost.WaitForAsync(() => shell.ViewModel.FileExplorerItems.Count == 1);

            var explorerItem = shell.ViewModel.FileExplorerItems[0];
            await shell.ViewModel.ActivateFileExplorerItemAsync(explorerItem);
            await UiTestHost.WaitForAsync(() =>
                shell.ViewModel.SelectedDocument is not null &&
                string.Equals(shell.ViewModel.SelectedDocument.SourcePath, scriptPath, StringComparison.Ordinal));

            Assert.Equal("sample.ps1", shell.ViewModel.SelectedDocument!.DisplayTitle);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                shell.ViewModel.SelectedDocument.Text = "'updated'";
            });

            await UiTestHost.WaitForAsync(() =>
                shell.ViewModel.SelectedDocument.IsDirty &&
                explorerItem.IsDirty &&
                shell.ViewModel.SelectedDocument.DisplayTitle.EndsWith('*'));

            await shell.ViewModel.SaveSelectedDocumentAsync();

            await UiTestHost.WaitForAsync(() =>
                !shell.ViewModel.SelectedDocument.IsDirty &&
                !explorerItem.IsDirty &&
                !shell.ViewModel.SelectedDocument.DisplayTitle.EndsWith('*'));

            Assert.Equal("'updated'", await File.ReadAllTextAsync(scriptPath));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task ExpandingNestedFileExplorerFoldersLoadsChildren()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var root = Directory.CreateTempSubdirectory("psa-explorer-nested");

        try
        {
            var parentPath = Path.Combine(root.FullName, "Parent");
            var nestedPath = Path.Combine(parentPath, "Nested");
            Directory.CreateDirectory(nestedPath);
            await File.WriteAllTextAsync(Path.Combine(nestedPath, "demo.ps1"), "'nested'");

            await shell.ViewModel.OpenFolderAsync(root.FullName);
            await UiTestHost.WaitForAsync(() =>
                shell.ViewModel.FileExplorerItems.Any(item => string.Equals(item.Name, "Parent", StringComparison.Ordinal)));

            var sidebar = shell.Window.FindControl<WorkbenchSidebarView>("WorkbenchSidebar");
            Assert.NotNull(sidebar);

            var parentItem = shell.ViewModel.FileExplorerItems.Single(item => string.Equals(item.Name, "Parent", StringComparison.Ordinal));
            var parentTreeItem = await WaitForTreeViewItemAsync(sidebar, parentItem);

            await Dispatcher.UIThread.InvokeAsync(() => parentTreeItem.IsExpanded = true);

            await UiTestHost.WaitForAsync(() =>
                parentItem.IsExpanded &&
                parentItem.LoadState == FileExplorerLoadState.Loaded &&
                parentItem.Children.Any(child => string.Equals(child.Name, "Nested", StringComparison.Ordinal)) &&
                parentItem.Children.All(child => !child.IsPlaceholder),
                timeoutMs: 12000);

            var nestedItem = parentItem.Children.Single(child => string.Equals(child.Name, "Nested", StringComparison.Ordinal));
            var nestedTreeItem = await WaitForTreeViewItemAsync(sidebar, nestedItem);

            await Dispatcher.UIThread.InvokeAsync(() => nestedTreeItem.IsExpanded = true);

            await UiTestHost.WaitForAsync(() =>
                nestedItem.IsExpanded &&
                nestedItem.LoadState == FileExplorerLoadState.Loaded &&
                nestedItem.Children.Any(child => string.Equals(child.Name, "demo.ps1", StringComparison.Ordinal)) &&
                nestedItem.Children.All(child => !child.IsPlaceholder),
                timeoutMs: 12000);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task NewAndCloseDocumentCommandsManageTabsSafely()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();

        var startingCount = shell.ViewModel.Documents.Count;
        await Dispatcher.UIThread.InvokeAsync(() => shell.ViewModel.NewDocumentCommand.Execute(null));

        await UiTestHost.WaitForAsync(() =>
            shell.ViewModel.Documents.Count == startingCount + 1 &&
            shell.ViewModel.SelectedDocument is not null &&
            shell.ViewModel.SelectedDocument.Title.StartsWith("Untitled", StringComparison.Ordinal));

        var newDocument = shell.ViewModel.SelectedDocument!;
        await Dispatcher.UIThread.InvokeAsync(() => shell.ViewModel.CloseSelectedDocumentCommand.Execute(null));

        await UiTestHost.WaitForAsync(() => shell.ViewModel.Documents.Count == startingCount);

        await Dispatcher.UIThread.InvokeAsync(() => shell.ViewModel.NewDocumentCommand.Execute(null));
        await UiTestHost.WaitForAsync(() => shell.ViewModel.Documents.Count == startingCount + 1);
        var dirtyDocument = shell.ViewModel.SelectedDocument!;
        await Dispatcher.UIThread.InvokeAsync(() => dirtyDocument.Text = "'dirty'");
        await Dispatcher.UIThread.InvokeAsync(() => shell.ViewModel.SelectedDocument = dirtyDocument);
        shell.ViewModel.CloseSelectedDocumentCommand.Execute(null);

        await UiTestHost.WaitForAsync(() => shell.Window.OwnedWindows.OfType<DocumentConfirmationWindow>().Any());
        var dialog = Assert.Single(shell.Window.OwnedWindows.OfType<DocumentConfirmationWindow>());
        dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await UiTestHost.WaitForAsync(() => !shell.ViewModel.CloseSelectedDocumentCommand.IsRunning);
        Assert.Contains(dirtyDocument, shell.ViewModel.Documents);
        Assert.Equal("'dirty'", dirtyDocument.Text);
    }

    [AvaloniaFact]
    public async Task CloseDocumentCommandClosesTheBoundDocument()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();

        await Dispatcher.UIThread.InvokeAsync(() => shell.ViewModel.NewDocumentCommand.Execute(null));
        await UiTestHost.WaitForAsync(() => shell.ViewModel.Documents.Count >= 2 && shell.ViewModel.SelectedDocument is not null);

        var targetDocument = shell.ViewModel.SelectedDocument!;
        await Dispatcher.UIThread.InvokeAsync(() => shell.ViewModel.CloseDocumentCommand.Execute(targetDocument));

        await UiTestHost.WaitForAsync(() => !shell.ViewModel.Documents.Contains(targetDocument));
    }

    private static string LastNonEmptyTranscriptLine(string transcript)
    {
        return transcript
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .LastOrDefault(static line => !string.IsNullOrWhiteSpace(line))
            ?? string.Empty;
    }

    private static async Task<TreeViewItem> WaitForTreeViewItemAsync(Visual root, object dataContext, int timeoutMs = 8000)
    {
        TreeViewItem? result = null;
        await UiTestHost.WaitForAsync(() =>
        {
            result = root.GetVisualDescendants()
                .OfType<TreeViewItem>()
                .FirstOrDefault(item => ReferenceEquals(item.DataContext, dataContext));

            return result is not null;
        }, timeoutMs);

        return result!;
    }

    private static bool ContainsPropertyNode(PropertyNodeViewModel node, string name)
    {
        return string.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase) ||
               node.Children.Any(child => ContainsPropertyNode(child, name));
    }

    private static PropertyNodeViewModel? FindPropertyNode(IEnumerable<PropertyNodeViewModel> nodes, string name)
    {
        foreach (var node in nodes)
        {
            if (string.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return node;
            }

            var nested = FindPropertyNode(node.Children, name);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }
}
