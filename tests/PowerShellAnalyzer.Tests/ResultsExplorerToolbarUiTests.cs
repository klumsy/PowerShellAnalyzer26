using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultsExplorerToolbarUiTests
{
    private const string GroupColumn = "DeploymentTargetEnvironment";
    private const string GroupValue = "North America Operations - Production Cluster With A Long Display Name";

    [AvaloniaTheory]
    [InlineData(0)]
    [InlineData(280)]
    [InlineData(350)]
    [InlineData(700)]
    public async Task ToolbarFitsAndControlsStayDirectAtPaneWidth(int paneWidth)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        var toolbar = workspace.FindControl<Grid>("ResultsExplorerToolbar")!;
        var grid = workspace.FindControl<TreeDataGrid>("ResultsTreeGrid")!;
        var summary = workspace.FindControl<TextBlock>("ResultsExplorerSummary")!;
        var group = workspace.FindControl<ComboBox>("ResultGroupingComboBox")!;
        var sort = workspace.FindControl<ComboBox>("ResultSortComboBox")!;
        var direction = workspace.FindControl<ToggleButton>("ResultSortDirectionToggle")!;
        var sortKeys = workspace.FindControl<Button>("ResultSortKeysButton")!;
        var groupKeys = workspace.FindControl<Button>("ResultGroupKeysButton")!;
        var filter = workspace.FindControl<Button>("ResultFilterButton")!;
        var columnChooser = workspace.FindControl<Button>("ResultColumnChooserButton")!;
        var hierarchy = workspace.FindControl<ToggleButton>("ResultHierarchicalToggle")!;
        var trace = workspace.FindControl<ToggleButton>("TraceResultsToggle")!;
        Control[] controls = [group, sort, direction, sortKeys, groupKeys, hierarchy, trace];
        var minimumWindow = paneWidth == 0;
        if (minimumWindow)
        {
            shell.Window.Width = shell.Window.MinWidth;
            shell.Window.Height = shell.Window.MinHeight;
            await UiTestHost.WaitForAsync(() => toolbar.IsEffectivelyVisible && toolbar.Bounds.Width is > 240 and < 280);
            paneWidth = (int)Math.Round(toolbar.Bounds.Width);
        }
        else
        {
            await SetPaneWidthAsync(shell, toolbar, paneWidth);
        }
        var compact = paneWidth < 320;

        runspace.CommandText = $$"""
            [pscustomobject]@{ {{GroupColumn}} = '{{GroupValue}}'; Name = 'Alpha'; Count = 3 }
            [pscustomobject]@{ {{GroupColumn}} = '{{GroupValue}}'; Name = 'Beta'; Count = 7 }
            [pscustomobject]@{ {{GroupColumn}} = 'Testing'; Name = 'Gamma'; Count = 11 }
            """;
        await shell.ViewModel.RunCommandCommand.ExecuteAsync(null);
        await UiTestHost.WaitForAsync(() => !runspace.IsBusy && runspace.VisibleResultRows.Count == 3);
        Assert.Equal(ResultExplorerMode.Grouped, runspace.SelectedResultExplorerMode);
        Assert.True(grid.IsEffectivelyVisible);
        Assert.Equal(RunspaceTabViewModel.TypeResultGrouping, group.SelectedItem);
        AssertToolbarFits(toolbar, controls);
        if (minimumWindow)
        {
            foreach (var action in controls.Append(filter).Append(columnChooser))
            {
                var hit = shell.Window.InputHitTest(action.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2),
                    shell.Window)!.Value);
                Assert.True(ReferenceEquals(hit, action) || hit is Visual visual && visual.GetVisualAncestors().Contains(action),
                    $"The center of {action.Name} hits {(hit as Control)?.Name ?? hit?.GetType().Name}.");
            }
        }
        if (compact)
        {
            Assert.Contains("compact-actions", toolbar.Classes);
            AssertLabelFits(group, "Class");
            AssertLabelFits(sort, "Class");
            AssertIconFits(group);
            AssertIconFits(sort);
            AssertIconFits(hierarchy);
            AssertIconFits(trace);
        }
        else
        {
            AssertLabelFits(group, "Group");
            AssertLabelFits(sort, "Sort");
            AssertLabelFits(group, ": Class");
            AssertLabelFits(sort, ": Class");
        }
        runspace.SelectedResultGrouping = "Name";
        runspace.SelectedResultSortColumn = "Count";
        await UiTestHost.WaitForAsync(() => ShownLabel(group, compact ? "Name" : ": Name") is not null &&
            ShownLabel(sort, compact ? "Count" : ": Count") is not null);
        AssertLabelFits(group, compact ? "Name" : ": Name");
        AssertLabelFits(sort, compact ? "Count" : ": Count");
        if (minimumWindow)
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "results-toolbar-selected-fields-minimum.png", shell.ContentRoot)));
        }

        runspace.SelectedResultGrouping = GroupColumn;
        runspace.SelectedResultSortColumn = GroupColumn;
        TreeDataGridRow? groupRow = null;
        await UiTestHost.WaitForAsync(() =>
            (groupRow = grid.GetVisualDescendants().OfType<TreeDataGridRow>().FirstOrDefault(row =>
                row.Bounds.Height > 0 && row.Model is ResultTreeNodeViewModel { IsGroup: true, GroupKey: GroupValue })) is not null);
        if (compact)
        {
            var groupField = ShownLabel(group, GroupColumn)!;
            var sortField = ShownLabel(sort, GroupColumn)!;
            Assert.True(Assert.Single(groupField.TextLayout.TextLines).HasCollapsed);
            Assert.True(Assert.Single(sortField.TextLayout.TextLines).HasCollapsed);
            Assert.Equal($"Group by: {GroupColumn}. Drag a column here to make it first.", ToolTip.GetTip(group));
            Assert.Equal($"Sort by: {GroupColumn}", ToolTip.GetTip(sort));
        }
        if (compact)
        {
            await UiTestHost.WaitForAsync(() => FindGroupLabel("Testing") is { Bounds.Width: > 0 } &&
                FindGroupLabel(GroupValue) is { Bounds.Width: > 0 });
            Assert.Null(grid.RowSelection!.SelectedItem);
            var longLabel = FindGroupLabel(GroupValue)!;
            var longCell = longLabel.FindAncestorOfType<TreeDataGridTextCell>()!;
            var longLine = Assert.Single(longLabel.TextLayout.TextLines);
            Assert.True(longLine.HasCollapsed);
            var rendered = string.Concat(longLine.TextRuns.OfType<ShapedTextRun>().Select(run => run.Text.ToString()));
            Assert.StartsWith("North America", rendered);
            AssertLabelFits(grid, "Testing");
            AssertCountFits(longLabel, "2", "2 items");
            AssertCountFits(FindGroupLabel("Testing")!, "1", "1 item");
            Assert.Equal($"{GroupColumn} : {GroupValue} (2 items)", ToolTip.GetTip(longCell));
            if (minimumWindow)
            {
                Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "results-group-counts-minimum.png", shell.ContentRoot)));
            }
        }
        Click(Assert.IsType<TreeDataGridRow>(groupRow), 80);
        await UiTestHost.WaitForAsync(() => runspace.SelectedResultGroup?.Name == GroupValue);

        Assert.True(File.Exists(await UiTestHost.CaptureAsync(
            shell.Window, $"results-toolbar-after-{paneWidth}.png", shell.ContentRoot)));
        AssertToolbarFits(toolbar, controls);
        Assert.InRange(summary.Bounds.Width, paneWidth - 56, paneWidth - 51);
        Assert.True(columnChooser.TranslatePoint(default, toolbar) is { } chooserOrigin &&
            filter.TranslatePoint(default, toolbar) is { } filterOrigin &&
            summary.TranslatePoint(default, toolbar) is { } summaryOrigin &&
            filterOrigin.X >= summaryOrigin.X + summary.Bounds.Width &&
            chooserOrigin.X >= filterOrigin.X + filter.Bounds.Width &&
            chooserOrigin.X + columnChooser.Bounds.Width <= toolbar.Bounds.Width + 1);
        Assert.True(summary.TranslatePoint(default, toolbar)!.Value.Y >= toolbar.Bounds.Height);
        Assert.InRange(summary.TextLayout.TextLines.Count, 1, paneWidth >= 700 ? 1 : 2);
        Assert.StartsWith("Selected group: 2 of 3 rows.", summary.Text);
        Assert.False(summary.TextLayout.TextLines[0].HasCollapsed);
        if (paneWidth >= 350)
        {
            Assert.All(summary.TextLayout.TextLines, line => Assert.False(line.HasCollapsed));
        }

        ToolTip.SetIsOpen(summary, true);
        try
        {
            var summaryTip = Assert.IsType<StackPanel>(ToolTip.GetTip(summary));
            var tipLines = summaryTip.Children.OfType<TextBlock>().ToArray();
            await UiTestHost.WaitForAsync(() => summaryTip.IsEffectivelyVisible &&
                tipLines[0].Text?.Contains(GroupValue, StringComparison.Ordinal) == true);
            Assert.Contains(tipLines, text => text.Text?.Contains("Shift+F10", StringComparison.Ordinal) == true);
        }
        finally
        {
            ToolTip.SetIsOpen(summary, false);
        }
        if (paneWidth == 280)
        {
            Press(Key.Down, PhysicalKey.ArrowDown);
            await UiTestHost.WaitForAsync(() => grid.RowSelection!.SelectedItem is ResultTreeNodeViewModel
                { IsGroup: true, GroupKey: "Testing" });
            Press(Key.C, PhysicalKey.C, modifiers: RawInputModifiers.Control);
            Assert.Equal($"{GroupColumn} : Testing (1 item)", await shell.Window.Clipboard!.TryGetTextAsync());
            Press(Key.Enter, PhysicalKey.Enter);
            await UiTestHost.WaitForAsync(() => grid.GetVisualDescendants().OfType<TreeDataGridRow>().Any(row =>
                row.IsEffectivelyVisible && row.Model is ResultTreeNodeViewModel { Row.OutputIndex: 2 }));
            Press(Key.Down, PhysicalKey.ArrowDown);
            await UiTestHost.WaitForAsync(() => runspace.SelectedResultRow?.OutputIndex == 2 &&
                ReferenceEquals(runspace.ResultRows[2], runspace.CurrentInspectorRawValue) &&
                runspace.InspectorEntries.Any(entry => entry.Name == "Name" && entry.DisplayValue == "Gamma"));
        }
        Assert.Equal("Group results by", new ComboBoxAutomationPeer(group).GetName());
        Assert.Equal($"Group by: {GroupColumn}", new ComboBoxAutomationPeer(group).GetHelpText());
        Assert.Equal("Sort results by", new ComboBoxAutomationPeer(sort).GetName());
        Assert.Equal($"Sort by: {GroupColumn}", new ComboBoxAutomationPeer(sort).GetHelpText());
        var directionPeer = new ToggleButtonAutomationPeer(direction);
        var hierarchyPeer = new ToggleButtonAutomationPeer(hierarchy);
        var tracePeer = new ToggleButtonAutomationPeer(trace);
        Assert.Equal("Descending sort", directionPeer.GetName());
        Assert.Equal("Hierarchy", hierarchyPeer.GetName());
        Assert.Equal(ToggleState.Off, ((IToggleProvider)hierarchyPeer).ToggleState);

        var fullGroupOption = group.SelectedIndex;
        var nextGroupIndex = fullGroupOption + 1;
        var nextGroup = Assert.IsType<string>(group.Items[nextGroupIndex]);
        Click(group);
        await UiTestHost.WaitForAsync(() => group.IsDropDownOpen &&
            group.ContainerFromIndex(nextGroupIndex)?.Bounds.Width > 0);
        AssertLabelFits(group.ContainerFromIndex(fullGroupOption)!, GroupColumn);
        Click(group.ContainerFromIndex(nextGroupIndex)!);
        await UiTestHost.WaitForAsync(() => !group.IsDropDownOpen && runspace.SelectedResultGrouping == nextGroup);
        Assert.True(group.Focus());
        Press(Key.Up, PhysicalKey.ArrowUp);
        await UiTestHost.WaitForAsync(() => runspace.SelectedResultGrouping == GroupColumn);
        await TabToAsync(sort);
        var nextSort = Assert.IsType<string>(sort.Items[sort.SelectedIndex + 1]);
        Press(Key.Down, PhysicalKey.ArrowDown);
        await UiTestHost.WaitForAsync(() => runspace.SelectedResultSortColumn == nextSort);
        await TabToAsync(direction);
        Space();
        await UiTestHost.WaitForAsync(() => runspace.IsResultSortDescending);
        Assert.Equal(ToggleState.On, ((IToggleProvider)directionPeer).ToggleState);
        AssertLabelFits(direction, "Desc");
        await TabToAsync(sortKeys);
        Assert.Equal("Result sort keys", new ButtonAutomationPeer(sortKeys).GetName());
        await TabToAsync(groupKeys);
        Assert.Equal("Result group keys", new ButtonAutomationPeer(groupKeys).GetName());
        await TabToAsync(hierarchy);
        var modeSwitchOrigin = hierarchy.TranslatePoint(default, toolbar)!.Value;
        Space();
        var hierarchyGrid = workspace.FindControl<TreeDataGrid>("HierarchicalResultsTreeGrid")!;
        await UiTestHost.WaitForAsync(() => hierarchyGrid.IsEffectivelyVisible && !grid.IsEffectivelyVisible);
        Assert.Equal(ToggleState.On, ((IToggleProvider)hierarchyPeer).ToggleState);
        Assert.All(controls[..5], control => Assert.False(control.IsEffectivelyVisible));
        var hierarchyOrigin = hierarchy.TranslatePoint(default, toolbar)!.Value;
        Assert.InRange(Math.Abs(hierarchyOrigin.X - modeSwitchOrigin.X), 0, 0.5);
        Assert.InRange(Math.Abs(hierarchyOrigin.Y - modeSwitchOrigin.Y), 0, 0.5);
        Assert.True(hierarchy.IsFocused);
        AssertToolbarFits(toolbar, [hierarchy, trace]);
        var hierarchySummary = workspace.FindControl<TextBlock>("ResultsHierarchyInlineSummary")!;
        Assert.False(summary.IsEffectivelyVisible);
        Assert.True(hierarchySummary.IsEffectivelyVisible);
        Assert.StartsWith("3 output rows.", hierarchySummary.Text);
        Assert.Single(hierarchySummary.TextLayout.TextLines);
        var summaryInToolbar = hierarchySummary.TranslatePoint(default, toolbar)!.Value;
        Assert.InRange(summaryInToolbar.X + hierarchySummary.Bounds.Width, 1, hierarchyOrigin.X);
        var hierarchyGridOrigin = hierarchyGrid.TranslatePoint(default, toolbar)!.Value;
        Assert.InRange(hierarchyGridOrigin.Y - toolbar.Bounds.Height, 0, 8);
        if (minimumWindow)
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "results-hierarchy-toolbar-minimum.png", shell.ContentRoot)));
        }

        runspace.RecordTracepointHit(new TracepointHitEvent(
            new TracepointHit(4, 1, string.Empty, 0, "Toolbar fixture", []), DateTimeOffset.UtcNow));
        await UiTestHost.WaitForAsync(() => tracePeer.GetName() == "Trace (1)");
        await TabToAsync(trace);
        Assert.False(sortKeys.IsEffectivelyVisible);
        Assert.False(groupKeys.IsEffectivelyVisible);
        AssertToolbarFits(toolbar, [hierarchy, trace]);
        AssertLabelFits(trace, compact ? "1" : "Trace (1)");
        if (compact)
        {
            AssertIconFits(trace);
        }
        Space();
        var traceSummary = workspace.FindControl<TextBlock>("TraceExplorerSummary")!;
        await UiTestHost.WaitForAsync(() => traceSummary.IsEffectivelyVisible && !summary.IsEffectivelyVisible);
        Assert.Equal(ToggleState.On, ((IToggleProvider)tracePeer).ToggleState);
        Assert.True(trace.IsFocused);
        Assert.False(hierarchy.IsEffectivelyVisible);
        Assert.False(hierarchyGrid.IsEffectivelyVisible);
        Space();
        await UiTestHost.WaitForAsync(() => hierarchyGrid.IsEffectivelyVisible && !traceSummary.IsEffectivelyVisible);
        Assert.Equal(ToggleState.Off, ((IToggleProvider)tracePeer).ToggleState);
        Assert.True(trace.IsFocused);
        Assert.Equal(GroupColumn, runspace.SelectedResultGrouping);
        Assert.Equal(nextSort, runspace.SelectedResultSortColumn);
        Assert.True(runspace.IsResultSortDescending);
        Assert.Equal(3, runspace.ResultRows.Count);
        Assert.Single(runspace.TraceCaptures);
        Press(Key.Tab, PhysicalKey.Tab, modifiers: RawInputModifiers.Shift);
        await UiTestHost.WaitForAsync(() => hierarchy.IsFocused);
        Space();
        await UiTestHost.WaitForAsync(() => grid.IsEffectivelyVisible && group.IsEffectivelyVisible);
        AssertToolbarFits(toolbar, controls);
        Assert.Equal(GroupColumn, group.SelectedItem);
        Assert.Equal(nextSort, sort.SelectedItem);
        Assert.True(direction.IsChecked);

        void Click(Control control, double? x = null)
        {
            var topLevel = TopLevel.GetTopLevel(control)!;
            var point = control.TranslatePoint(new Point(x ?? control.Bounds.Width / 2, control.Bounds.Height / 2), topLevel)!.Value;
            topLevel.MouseDown(point, MouseButton.Left);
            topLevel.MouseUp(point, MouseButton.Left);
        }

        TextBlock? FindGroupLabel(string text) => grid.GetVisualDescendants().OfType<TextBlock>()
            .FirstOrDefault(label => label.IsEffectivelyVisible && label.Text == text);

        void AssertCountFits(TextBlock caption, string expected, string accessibleName)
        {
            var cell = caption.FindAncestorOfType<TreeDataGridTextCell>()!;
            var count = Assert.Single(cell.GetVisualDescendants().OfType<TextBlock>(),
                block => block is { Name: "ResultGroupCountText", IsEffectivelyVisible: true });
            Assert.Equal(expected, count.Text);
            Assert.Equal(accessibleName, Avalonia.Automation.AutomationProperties.GetName(count));
            Assert.False(Assert.Single(count.TextLayout.TextLines).HasCollapsed);
            var captionRight = caption.TranslatePoint(new Point(caption.Bounds.Width, 0), cell)!.Value.X;
            var countLeft = count.TranslatePoint(default, cell)!.Value.X;
            var countRight = countLeft + count.Bounds.Width;
            Assert.True(captionRight <= countLeft && countRight <= cell.Bounds.Width);
            Assert.InRange(count.TranslatePoint(new Point(count.Bounds.Width, 0), grid)!.Value.X, 0, grid.Bounds.Width);
        }

        void Press(Key key, PhysicalKey physicalKey, string? text = null, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            shell.Window.KeyPress(key, modifiers, physicalKey, text);
            shell.Window.KeyRelease(key, modifiers, physicalKey, text);
        }

        void Space() => Press(Key.Space, PhysicalKey.Space, " ");

        Task TabToAsync(Control control)
        {
            Press(Key.Tab, PhysicalKey.Tab);
            return UiTestHost.WaitForAsync(() => control.IsFocused);
        }
    }

    private static void AssertToolbarFits(Grid toolbar, Control[] controls)
    {
        Assert.InRange(toolbar.Bounds.Height, 22, 28);
        var previousRight = 0d;
        foreach (var control in controls)
        {
            Assert.True(control.IsEffectivelyVisible && control.IsEffectivelyEnabled && control.Focusable);
            var origin = control.TranslatePoint(default, toolbar)!.Value;
            Assert.InRange(origin.X, previousRight - 0.5, toolbar.Bounds.Width);
            Assert.InRange(origin.Y, -0.5, 2);
            Assert.InRange(control.Bounds.Width, 22, toolbar.Bounds.Width);
            Assert.InRange(origin.Y + control.Bounds.Height, 22, toolbar.Bounds.Height + 0.5);
            previousRight = origin.X + control.Bounds.Width;
            Assert.InRange(previousRight, 22, toolbar.Bounds.Width + 0.5);
        }
    }

    private static void AssertLabelFits(Control control, string text)
    {
        var label = Assert.Single(control.GetVisualDescendants().OfType<TextBlock>(),
            block => block.IsEffectivelyVisible && block.Text == text);
        var line = Assert.Single(label.TextLayout.TextLines);
        Assert.False(line.HasCollapsed, $"'{text}' collapsed in {control.Name} at {control.Bounds.Width} DIP.");
        Assert.InRange(line.Width, 1, label.Bounds.Width + 1);
        if (control is ComboBox)
        {
            var glyph = Assert.Single(control.GetVisualDescendants().OfType<PathIcon>(), icon => icon.Name == "DropDownGlyph");
            Assert.True(label.TranslatePoint(new Point(label.Bounds.Width, 0), control)!.Value.X <=
                glyph.TranslatePoint(default, control)!.Value.X + 1, $"'{text}' overlaps the dropdown arrow.");
        }
    }

    private static TextBlock? ShownLabel(Control control, string text) => control.GetVisualDescendants().OfType<TextBlock>()
        .FirstOrDefault(label => label.IsEffectivelyVisible && label.Bounds.Width > 0 && label.Text == text);

    private static void AssertIconFits(Control control)
    {
        var icon = Assert.Single(control.GetVisualDescendants().OfType<PathIcon>(),
            candidate => candidate.IsEffectivelyVisible && candidate.Name != "DropDownGlyph");
        var point = icon.TranslatePoint(default, control)!.Value;
        Assert.InRange(icon.Bounds.Width, 10, 14);
        Assert.True(new Rect(control.Bounds.Size).Contains(new Rect(point, icon.Bounds.Size)));
    }

    private static async Task SetPaneWidthAsync(UiShellHandle shell, Control toolbar, int width)
    {
        shell.ViewModel.IsFileExplorerVisible = true;
        shell.ViewModel.IsPropertyPaneVisible = true;
        shell.Window.SetSidebarPaneWidth(180);
        shell.Window.SetInspectorPaneWidth(220);
        await UiTestHost.WaitForAsync(() => toolbar.IsEffectivelyVisible && toolbar.Bounds.Width > 0);
        shell.Window.Width += width - toolbar.Bounds.Width;
        await UiTestHost.WaitForAsync(() => Math.Abs(toolbar.Bounds.Width - width) <= 1);
    }
}
