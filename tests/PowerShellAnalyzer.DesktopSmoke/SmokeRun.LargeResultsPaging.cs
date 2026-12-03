using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Views;

namespace PowerShellAnalyzer.DesktopSmoke;

internal sealed partial class SmokeRun
{
    private async Task VerifyLargeResultsPagingAsync(MainWindow window, MainWindowViewModel owner,
        RunspaceTabViewModel runspace, Func<string, int, Task> submit)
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
                [pscustomobject]@{ Zone = $zone; Relay = ('Station {0:D4}' -f $i); SignalDb = -($i + 20) }
            }
            """, 3600);
        runspace.SetResultGroupingKeys(["Zone"]);
        runspace.SetResultSort([new("Relay")]);
        var grid = FindByName<TreeDataGrid>(window, "ResultsTreeGrid");
        await WaitUntilAsync(() => !runspace.IsGroupedResultsUpdating && runspace.VisibleResultRows.Count == 3600 &&
            runspace.GroupedResultsTreeSource is { } tree && ReferenceEquals(tree, grid.Source) && tree.Items.Count() == 3);
        publish.Stop();
        var execution = runspace.LatestExecutionRequestId;
        var source = runspace.GroupedResultsTreeSource!;
        source.Expand(new IndexPath(0));
        source.RowSelection!.SelectedIndex = new IndexPath(0, 0);
        var column = Enumerable.Range(0, source.Columns.Count).Single(index => Equals(source.Columns[index].Tag, "Relay"));
        await WaitUntilAsync(() => grid.TryGetRow(1)?.TryGetCell(column) is { Bounds.Height: > 0 });
        var first = grid.TryGetRow(1)!;
        var cell = first.TryGetCell(column)!;
        Require(cell.Focus(), "The large Results grid could not focus the Relay cell.");
        var presenter = grid.RowsPresenter!;
        var viewport = presenter.FindAncestorOfType<ScrollContentPresenter>()!;
        var stride = Math.Max(1, (int)(viewport.Bounds.Height / first.Bounds.Height) - 1);
        Press(cell, Key.PageDown, PhysicalKey.PageDown);
        await WaitUntilAsync(() => runspace.SelectedResultRow?.OutputIndex == stride &&
            ReferenceEquals(runspace.CurrentInspectorRawValue, runspace.ResultRows[stride]));
        var focused = window.FocusManager!.GetFocusedElement() as TreeDataGridCell;
        Require(focused?.ColumnIndex == column, "Paging did not keep the focused property column.");

        var endpoint = Stopwatch.StartNew();
        Press(focused!, Key.End, PhysicalKey.End, KeyModifiers.Control);
        await WaitUntilAsync(() => source.RowSelection.SelectedIndex == new IndexPath(2));
        Require(!source.Items.ElementAt(1).IsGroupExpanded && !source.Items.ElementAt(2).IsGroupExpanded,
            "The endpoint shortcut expanded an unopened group.");
        Press((InputElement)window.FocusManager.GetFocusedElement()!, Key.Right, PhysicalKey.ArrowRight);
        await WaitUntilAsync(() => source.Items.ElementAt(2).IsGroupExpanded);
        Press((InputElement)window.FocusManager.GetFocusedElement()!, Key.End, PhysicalKey.End, KeyModifiers.Control);
        await WaitUntilAsync(() => runspace.SelectedResultRow?.OutputIndex == 3599 &&
            ReferenceEquals(runspace.CurrentInspectorRawValue, runspace.ResultRows[3599]));
        endpoint.Stop();
        var realized = presenter.GetRealizedElements().OfType<TreeDataGridRow>().Count();
        Require(realized < 100 && runspace.LatestExecutionRequestId == execution && ReferenceEquals(source, grid.Source),
            "Navigating the captured output realized the full table or replaced the execution.");
        await CaptureAsync(window, "native-large-results-keyboard.png");
        _report["LargeResultsPaging"] = new { Rows = 3600, Realized = realized, PageStride = stride, TerminalRelay = "Station 3599",
            GroupedCaptureMs = publish.ElapsedMilliseconds, EndpointAndExpandMs = endpoint.ElapsedMilliseconds };
    }
}
