using System.Diagnostics;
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
        RunspaceTabViewModel runspace, Func<string, int, Task> submit, X11ResultsInput? x11 = null)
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
        runspace.SetResultGroupingKeys(x11 is null ? ["Zone"] : ["Zone", "Tier"]);
        runspace.SetResultSort([new("Relay")]);
        var grid = FindByName<TreeDataGrid>(window, "ResultsTreeGrid");
        await WaitUntilAsync(() => !runspace.IsGroupedResultsUpdating && runspace.VisibleResultRows.Count == 3600 &&
            runspace.GroupedResultsTreeSource is { } tree && ReferenceEquals(tree, grid.Source) && tree.Items.Count() == 3);
        grouping.Stop();
        publish.Stop();
        var execution = runspace.LatestExecutionRequestId;
        var source = runspace.GroupedResultsTreeSource!;
        source.Expand(new IndexPath(0));
        if (x11 is not null) source.Expand(new IndexPath(0, 0));
        source.RowSelection!.SelectedIndex = x11 is null ? new IndexPath(0, 0) : new IndexPath(0, 0, 0);
        var firstRow = x11 is null ? 1 : 2;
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
        if (x11 is not null)
        {
            await SendAsync(Key.End, PhysicalKey.End, KeyModifiers.Control);
            await WaitUntilAsync(() => source.RowSelection.SelectedIndex == new IndexPath(2, 1));
            Require(!source.Items.ElementAt(2).Children.Any(child => child.IsGroupExpanded),
                "The endpoint shortcut opened a subgroup.");
            await SendAsync(Key.Right, PhysicalKey.ArrowRight);
            await WaitUntilAsync(() => source.Items.ElementAt(2).Children[1].IsGroupExpanded);
        }
        await SendAsync(Key.End, PhysicalKey.End, KeyModifiers.Control);
        await WaitUntilAsync(() => runspace.SelectedResultRow?.OutputIndex == 3599 &&
            ReferenceEquals(runspace.CurrentInspectorRawValue, runspace.ResultRows[3599]));
        endpoint.Stop();
        var realized = presenter.GetRealizedElements().OfType<TreeDataGridRow>().Count();
        Require(realized < 100 && runspace.LatestExecutionRequestId == execution && ReferenceEquals(source, grid.Source),
            "Navigating the captured output realized the full table or replaced the execution.");
        if (x11 is not null)
        {
            Require(!source.Items.ElementAt(1).IsGroupExpanded && !source.Items.ElementAt(2).Children[0].IsGroupExpanded,
                "Paging expanded a group outside the keyboard target.");
            await WaitUntilAsync(() => runspace.CurrentInspectorSnapshot?.SummaryEntries.Any(entry =>
                entry is { Name: "Relay", Value: "Station 3599" }) == true);
            Stage("Verify the last result is fully visible beside both scroll tracks");
            MeasureResultsScrollTracks(window, grid, "ScrollTracks");
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("The X11 clipboard is unavailable.");
            await clipboard.SetTextAsync("no Results cell copied yet");
            await SendAsync(Key.C, PhysicalKey.C, KeyModifiers.Control | KeyModifiers.Shift);
            using var copyTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!string.Equals(await clipboard.TryGetTextAsync().WaitAsync(copyTimeout.Token), "Station 3599", StringComparison.Ordinal))
                await Task.Delay(30, copyTimeout.Token);
            _report["CopiedFocusedRelay"] = "Station 3599";
        }
        await CaptureAsync(window, x11 is null ? "native-large-results-keyboard.png" : "x11-large-results-keyboard.png");
        _report["LargeResultsPaging"] = new { Rows = 3600, Realized = realized, PageStride = stride, TerminalRelay = "Station 3599",
            GroupLevels = x11 is null ? 1 : 2, GroupedCaptureMs = publish.ElapsedMilliseconds, GroupLayoutMs = grouping.ElapsedMilliseconds,
            EndpointAndExpandMs = endpoint.ElapsedMilliseconds };

        Task SendAsync(Key key, PhysicalKey physicalKey, KeyModifiers modifiers = KeyModifiers.None)
        {
            if (x11 is not null) return x11.SendAsync(key, modifiers);
            Press((InputElement)window.FocusManager!.GetFocusedElement()!, key, physicalKey, modifiers);
            return Task.CompletedTask;
        }
    }
}
