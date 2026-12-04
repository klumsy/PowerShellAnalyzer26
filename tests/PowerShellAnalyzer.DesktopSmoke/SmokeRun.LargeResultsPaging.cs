using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.DesktopSmoke;

internal sealed partial class SmokeRun
{
    private async Task VerifyLargeResultsPagingAsync(MainWindow window, MainWindowViewModel owner,
        RunspaceTabViewModel runspace, Func<string, int, Task> submit, X11WorkbenchInput? x11 = null)
    {
        Stage("Page through thousands of captured rows without losing the Properties target");
        owner.SelectedRunspace = runspace;
        runspace.GroupedFilter = null;
        runspace.GroupOrder = null;
        runspace.IsHierarchicalResultsMode = false;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        var publish = Stopwatch.StartNew();
        await submit("""
            for ($i = 0; $i -lt 3600; $i++) {
                $zone = if ($i -lt 1200) { 'Harbor' } elseif ($i -lt 2400) { 'Island' } else { 'Ridge' }
                $tier = if (($i % 1200) -lt 600) { 'Core' } else { 'Edge' }
                [pscustomobject]@{ Zone = $zone; Tier = $tier; Relay = ('Station {0:D4}' -f $i); SignalDb = -($i + 20) }
            }
            """, 3600);
        var grouping = Stopwatch.StartNew();
        runspace.SetResultGroupingKeys(["Zone", "Tier"]);
        runspace.SetResultSort([new("Relay")]);
        var grid = FindByName<TreeDataGrid>(window, "ResultsTreeGrid");
        await WaitUntilAsync(() => !runspace.IsGroupedResultsUpdating && runspace.VisibleResultRows.Count == 3600 &&
            runspace.GroupedResultsTreeSource is { } tree && ReferenceEquals(tree, grid.Source) && tree.Items.Count() == 3);
        grouping.Stop();
        publish.Stop();
        var execution = runspace.LatestExecutionRequestId;
        var source = runspace.GroupedResultsTreeSource!;
        source.Expand(new IndexPath(0));
        source.Expand(new IndexPath(0, 0));
        source.RowSelection!.SelectedIndex = new IndexPath(0, 0, 0);
        var scroll = FindByName<ScrollViewer>(grid, "PART_ScrollViewer");
        if (x11 is null)
        {
            var lastColumn = Enumerable.Range(0, source.Columns.Count).Single(index => Equals(source.Columns[index].Tag, "SignalDb"));
            source.Columns.SetColumnWidth(lastColumn, new GridLength(Math.Max(scroll.Viewport.Width + 100, 700)));
        }
        const int firstRow = 2;
        var column = Enumerable.Range(0, source.Columns.Count).Single(index => Equals(source.Columns[index].Tag, "Relay"));
        await WaitUntilAsync(() => grid.TryGetRow(firstRow)?.TryGetCell(column) is { Bounds.Height: > 0 });
        var first = grid.TryGetRow(firstRow)!;
        var cell = first.TryGetCell(column)!;
        Require(cell.Focus(), "The large Results grid could not focus the Relay cell.");
        var presenter = grid.RowsPresenter!;
        var viewport = presenter.FindAncestorOfType<ScrollContentPresenter>()!;
        var stride = Math.Max(1, (int)(viewport.Bounds.Height / first.Bounds.Height) - 1);
        await SendAsync(Key.PageDown, PhysicalKey.PageDown);
        await WaitUntilAsync(() => runspace.SelectedResultRow?.OutputIndex == stride &&
            ReferenceEquals(runspace.CurrentInspectorRawValue, runspace.ResultRows[stride]));
        var focused = window.FocusManager!.GetFocusedElement() as TreeDataGridCell;
        Require(focused?.ColumnIndex == column, "Paging did not keep the focused property column.");

        var endpoint = Stopwatch.StartNew();
        await SendAsync(Key.End, PhysicalKey.End, KeyModifiers.Control);
        await WaitUntilAsync(() => source.RowSelection.SelectedIndex == new IndexPath(2));
        Require(!source.Items.ElementAt(1).IsGroupExpanded && !source.Items.ElementAt(2).IsGroupExpanded,
            "The endpoint shortcut expanded an unopened group.");
        await SendAsync(Key.Right, PhysicalKey.ArrowRight);
        await WaitUntilAsync(() => source.Items.ElementAt(2).IsGroupExpanded);
        await SendAsync(Key.End, PhysicalKey.End, KeyModifiers.Control);
        await WaitUntilAsync(() => source.RowSelection.SelectedIndex == new IndexPath(2, 1));
        Require(!source.Items.ElementAt(2).Children.Any(child => child.IsGroupExpanded),
            "The endpoint shortcut opened a subgroup.");
        await SendAsync(Key.Right, PhysicalKey.ArrowRight);
        await WaitUntilAsync(() => source.Items.ElementAt(2).Children[1].IsGroupExpanded);
        await SendAsync(Key.End, PhysicalKey.End, KeyModifiers.Control);
        await WaitUntilAsync(() => runspace.SelectedResultRow?.OutputIndex == 3599 &&
            ReferenceEquals(runspace.CurrentInspectorRawValue, runspace.ResultRows[3599]));
        endpoint.Stop();
        var realized = presenter.GetRealizedElements().OfType<TreeDataGridRow>().Count();
        Require(realized < 100 && runspace.LatestExecutionRequestId == execution && ReferenceEquals(source, grid.Source),
            "Navigating the captured output realized the full table or replaced the execution.");
        Require(!source.Items.ElementAt(1).IsGroupExpanded && !source.Items.ElementAt(2).Children[0].IsGroupExpanded,
            "Paging expanded a group outside the keyboard target.");
        await WaitUntilAsync(() => runspace.CurrentInspectorSnapshot?.SummaryEntries.Any(entry =>
            entry is { Name: "Relay", Value: "Station 3599" }) == true && scroll.Extent.Width > scroll.Viewport.Width + 1);
        Stage("Verify the last result is fully visible beside both scroll tracks");
        MeasureResultsScrollTracks(window, grid, "ScrollTracks");
        var clipboard = window.Clipboard ?? throw new InvalidOperationException("The desktop clipboard is unavailable.");
        await clipboard.SetTextAsync("no Results cell copied yet");
        var copyModifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        await SendAsync(Key.C, PhysicalKey.C, copyModifier | KeyModifiers.Shift);
        using (var copyTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            while (!string.Equals(await clipboard.TryGetTextAsync().WaitAsync(copyTimeout.Token), "Station 3599", StringComparison.Ordinal))
                await Task.Delay(30, copyTimeout.Token);
        }
        _report["CopiedFocusedRelay"] = "Station 3599";
        await CaptureAsync(window, x11 is null ? "native-large-results-keyboard.png" : "x11-large-results-keyboard.png");
        _report["LargeResultsPaging"] = new { Rows = 3600, Realized = realized, PageStride = stride, TerminalRelay = "Station 3599",
            GroupLevels = 2, GroupedCaptureMs = publish.ElapsedMilliseconds, GroupLayoutMs = grouping.ElapsedMilliseconds,
            EndpointAndExpandMs = endpoint.ElapsedMilliseconds };

        Task SendAsync(Key key, PhysicalKey physicalKey, KeyModifiers modifiers = KeyModifiers.None)
        {
            if (x11 is not null) return x11.SendAsync(key, modifiers);
            Press((InputElement)window.FocusManager!.GetFocusedElement()!, key, physicalKey, modifiers);
            return Task.CompletedTask;
        }
    }

    private async Task VerifyShortHierarchyResultsAsync(MainWindow window, RunspaceTabViewModel runspace,
        Func<string, int, Task> submit, X11WorkbenchInput? x11 = null)
    {
        Stage("Reveal the final hierarchy row in the short, horizontally overflowing viewport");
        window.Height = window.MinHeight;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        runspace.IsHierarchicalResultsMode = true;
        await submit("1..60 | ForEach-Object { [pscustomobject]@{ Relay = ('Relay {0:D2}' -f $_); Signal = -$_ } }", 60);
        var hierarchy = FindByName<TreeDataGrid>(window, "HierarchicalResultsTreeGrid");
        await WaitUntilAsync(() => hierarchy.Rows?.Count == 60 && hierarchy.TryGetRow(0)?.TryGetCell(0) is { Bounds.Height: > 0 });
        var scroll = FindByName<ScrollViewer>(hierarchy, "PART_ScrollViewer");
        hierarchy.Source!.Columns.SetColumnWidth(0, new GridLength(Math.Max(scroll.Viewport.Width + 100, 700)));
        await WaitUntilAsync(() => scroll.Extent.Width > scroll.Viewport.Width + 1 &&
            Math.Abs(window.ClientSize.Height - window.MinHeight) <= 1);
        var first = hierarchy.TryGetRow(0)!.TryGetCell(0)!;
        Require(first.Focus(), "Could not focus the first hierarchy row.");
        if (x11 is null) Press(first, Key.End, PhysicalKey.End, KeyModifiers.Control);
        else await x11.SendAsync(Key.End, KeyModifiers.Control);
        await WaitUntilAsync(() => hierarchy.RowSelection?.SelectedIndex == new IndexPath(59) &&
            runspace.CurrentInspectorSnapshot?.SummaryEntries.Any(entry => entry is { Name: "Relay", Value: "Relay 60" }) == true);
        MeasureResultsScrollTracks(window, hierarchy, "HierarchyScrollTracks");
        _report["HierarchyEndpoint"] = "Relay 60";
        await CaptureAsync(window, x11 is null ? "native-hierarchy-keyboard-end.png" : "x11-hierarchy-keyboard-end.png");
    }

    private void MeasureResultsScrollTracks(MainWindow window, TreeDataGrid grid, string reportKey)
    {
        var viewport = grid.RowsPresenter!.FindAncestorOfType<ScrollContentPresenter>()!;
        var scroll = viewport.FindAncestorOfType<ScrollViewer>()!;
        var horizontal = FindByName<ScrollBar>(scroll, "PART_HorizontalScrollBar");
        var vertical = FindByName<ScrollBar>(scroll, "PART_VerticalScrollBar");
        if (!grid.TryGetRow(window.FocusManager!.GetFocusedElement() as Control, out var terminalRow))
            throw new InvalidOperationException("The final Results row lost focus.");
        var viewportEnd = viewport.TranslatePoint(new Point(viewport.Bounds.Width, viewport.Bounds.Height), scroll)!.Value;
        var rowEnd = terminalRow.TranslatePoint(new Point(0, terminalRow.Bounds.Height), scroll)!.Value.Y;
        var trackTop = horizontal.TranslatePoint(default, scroll)!.Value.Y;
        var trackLeft = vertical.TranslatePoint(default, scroll)!.Value.X;
        _report[reportKey] = new { ViewportBottom = viewportEnd.Y, HorizontalTrackTop = trackTop, LastRowBottom = rowEnd,
            ViewportRight = viewportEnd.X, VerticalTrackLeft = trackLeft };
        Require(viewportEnd.Y <= trackTop + 0.5 && rowEnd <= trackTop + 0.5 && rowEnd >= trackTop - 1 &&
            viewportEnd.X <= trackLeft + 0.5, "A scroll track overlaps the Results viewport or clips the final row.");
    }
}
