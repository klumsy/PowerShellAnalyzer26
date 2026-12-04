using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using LiveChartsCore.Kernel.Sketches;
using LiveChartsCore.Measure;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.App.Models;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private bool _syncingChartSelection;

    private void OnChartPaneSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var compact = e.NewSize.Height is > 0 and < 270 || e.NewSize.Width is > 0 and < 275;
        ChartPane.Classes.Set("compact-chart", compact);
        if (!compact) ChartDetailsButton.Flyout?.Hide();
    }

    private void OnChartDetailsOpened(object? sender, EventArgs e) => CloseChartDetailsButton.Focus();

    private void OnChartDetailsKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is not { Key: Key.Escape, KeyModifiers: KeyModifiers.None }) return;
        e.Handled = true;
        CloseChartDetails();
    }

    private void OnCloseChartDetailsClick(object? sender, RoutedEventArgs e) => CloseChartDetails();

    private void CloseChartDetails()
    {
        ChartDetailsButton.Flyout?.Hide();
        if (ChartDetailsButton.IsEffectivelyVisible) ChartDetailsButton.Focus();
    }

    public static IBrush HeatScaleBrush { get; } = new LinearGradientBrush
    {
        StartPoint = new(0, 0.5, Avalonia.RelativeUnit.Relative),
        EndPoint = new(1, 0.5, Avalonia.RelativeUnit.Relative),
        GradientStops =
        [
            new(Color.FromUInt32((uint)ChartVisualFactory.HeatLow), 0),
            new(Color.FromUInt32((uint)ChartVisualFactory.HeatMid), 0.5),
            new(Color.FromUInt32((uint)ChartVisualFactory.HeatHigh), 1)
        ]
    };
    public static IBrush ConstantHeatBrush { get; } = new SolidColorBrush(Color.FromUInt32((uint)ChartVisualFactory.HeatMid));

    private void SyncChartSizeColumn() =>
        ChartDataGrid.Columns.Single(column => column.Header is "Size").IsVisible =
            _trackedRunspace?.CurrentChartProjection?.BubbleColumns is not null;

    private void ConfigureChartInspection()
    {
        VerticalChartPlot.AddHandler(PointerPressedEvent, OnChartPointerPressed, RoutingStrategies.Bubble, handledEventsToo: true);
        HorizontalChartPlot.AddHandler(PointerPressedEvent, OnChartPointerPressed, RoutingStrategies.Bubble, handledEventsToo: true);
        PieChartPlot.AddHandler(PointerPressedEvent, OnChartPointerPressed, RoutingStrategies.Bubble, handledEventsToo: true);
        ChartDataGrid.AddHandler(KeyDownEvent, OnChartDataKeyDown, RoutingStrategies.Tunnel);
        ChartDataGrid.SelectionChanged += OnChartDataSelectionChanged;
        ChartViews.SelectionChanged += OnChartViewSelectionChanged;
        ChartTypePicker.SelectionChanged += OnChartTypeSelectionChanged;
    }

    private void SyncChartSelection()
    {
        if (_syncingChartSelection) return;
        _syncingChartSelection = true;
        try
        {
            var runspace = _trackedRunspace;
            // Rebinding a shared grid clears its UI selection. Don't write that back to either runspace.
            if (!ReferenceEquals(ChartDataGrid.ItemsSource, runspace?.ChartDataRows))
                ChartDataGrid.ItemsSource = runspace?.ChartDataRows;
            if (!ReferenceEquals(ChartDataGrid.SelectedItem, runspace?.SelectedChartDataRow))
                ChartDataGrid.SelectedItem = runspace?.SelectedChartDataRow;
            var view = runspace?.ChartViewIndex ?? 0;
            if (ChartViews.SelectedIndex != view) ChartViews.SelectedIndex = view;
            if (!ReferenceEquals(ChartTypePicker.ItemsSource, runspace?.ChartTypeOptions))
                ChartTypePicker.ItemsSource = runspace?.ChartTypeOptions;
            var kind = runspace?.ChartTypeOptions.FirstOrDefault(option => option == runspace.SelectedChartType);
            if (!Equals(ChartTypePicker.SelectedItem, kind)) ChartTypePicker.SelectedItem = kind;
        }
        finally
        {
            _syncingChartSelection = false;
        }
    }

    private void OnChartViewSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_syncingChartSelection && ReferenceEquals(e.Source, ChartViews) && _trackedRunspace is { } runspace &&
            ReferenceEquals(_viewModel?.SelectedRunspace, runspace))
            runspace.ChartViewIndex = ChartViews.SelectedIndex;
    }

    private void OnChartDataSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingChartSelection || !ReferenceEquals(e.Source, ChartDataGrid) || _trackedRunspace is not { } runspace ||
            !ReferenceEquals(_viewModel?.SelectedRunspace, runspace) ||
            !ReferenceEquals(ChartDataGrid.ItemsSource, runspace.ChartDataRows)) return;
        if (ChartDataGrid.SelectedItem is not ChartDataRow row)
            runspace.SelectedChartDataRow = null;
        else if (runspace.ChartDataRows.Any(candidate => ReferenceEquals(candidate, row)))
            runspace.SelectedChartDataRow = row;
    }

    private void OnChartTypeSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_syncingChartSelection && ReferenceEquals(e.Source, ChartTypePicker) &&
            _trackedRunspace is { } runspace && ReferenceEquals(_viewModel?.SelectedRunspace, runspace) &&
            ReferenceEquals(ChartTypePicker.ItemsSource, runspace.ChartTypeOptions) && ChartTypePicker.SelectedItem is string kind)
            runspace.SelectedChartType = kind;
    }

    private void OnRestoreAutomaticChartClick(object? sender, RoutedEventArgs e) =>
        (DataContext as MainWindowViewModel)?.RestoreAutomaticChart();

    private void OnChartPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { IsEffectivelyVisible: true } control || control is not IChartView chart ||
            !e.GetCurrentPoint(control).Properties.IsLeftButtonPressed || _viewModel is not { } owner ||
            _trackedRunspace is not { SelectedWorkspaceTab: RunspaceWorkspaceTab.Chart } runspace)
            return;

        var position = e.GetPosition(control);
        var hits = chart.GetPointsAt(new(position.X, position.Y), FindingStrategy.ExactMatch, FindPointFor.PointerDownEvent)
            .Select(point => point.Context.Entity?.MetaData is { } entity
                ? MainWindowViewModel.ResolveChartPoint(runspace, point.Context.Series, entity.EntityIndex) : null)
            .OfType<ChartDataRow>().Where(row => owner.TryGetChartSource(runspace, row, out _))
            .DistinctBy(row => row.OutputIndex).Take(2).ToArray();
        if (hits.Length == 1)
        {
            runspace.SelectedChartDataRow = hits[0];
            owner.InspectChartSource(runspace, hits[0]);
        }
        else if (hits.Length > 1)
        {
            owner.StatusText = "Multiple outputs share this point. Choose its row in Chart Data.";
        }
    }

    private void OnChartDataKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || _trackedRunspace?.SelectedChartDataRow is null) return;
        if (e.KeyModifiers == KeyModifiers.None) OnInspectChartSource(sender, e);
        else if (e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta) RevealSelectedChartSource();
        else return;
        e.Handled = true;
    }

    private void OnInspectChartSource(object? sender, RoutedEventArgs e)
    {
        if (_trackedRunspace is { } runspace)
            _viewModel?.InspectChartSource(runspace, runspace.SelectedChartDataRow);
    }

    private void OnRevealChartSource(object? sender, RoutedEventArgs e) => RevealSelectedChartSource();

    private void RevealSelectedChartSource()
    {
        if (_viewModel is not { } owner || _trackedRunspace is not { SelectedChartDataRow: { } chartRow } runspace ||
            !owner.TryGetChartSource(runspace, chartRow, out var index))
            return;
        if (!TryGetGroupedResultDestination(runspace, index, out var destination) || destination.Source.RowSelection is not { } selection)
        {
            owner.StatusText = runspace.GroupedFilter is not null
                ? $"Output {index + 1} is hidden by the Results filter."
                : $"Output {index + 1} is not currently available in Grouped Results.";
            return;
        }

        var grid = ResultsTreeGrid;
        var focus = TopLevel.GetTopLevel(this)?.FocusManager;
        var originFocus = focus?.GetFocusedElement();
        var originalSelection = selection.SelectedIndex;
        if (grid.QueryCancelSelection() || !OwnsOriginalSelection()) return;

        for (var depth = 1; depth < destination.Path.Count; depth++)
        {
            destination.Source.Expand(destination.Path.Slice(0, depth));
            if (!OwnsOriginalSelection()) return;
        }

        selection.SelectedIndex = destination.Path;
        if (!CanReveal() || !ReferenceEquals(selection.SelectedItem, destination.Node)) return;
        runspace.IsHierarchicalResultsMode = false;
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.ResultsExplorer;
        var request = ++_groupChildRevealRequest;
        var history = runspace.ResultHistory;
        Dispatcher.UIThread.Post(() =>
        {
            if (CanFocus() && destination.Source.Rows.ModelIndexToRowIndex(destination.Path) is >= 0 and var rowIndex &&
                grid.RowsPresenter?.BringIntoView(rowIndex) is TreeDataGridRow row && CanFocus() &&
                ReferenceEquals(row.Model, destination.Node))
                row.TryGetCell(0)?.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);

        bool CanReveal() => ReferenceEquals(focus?.GetFocusedElement(), originFocus) &&
            ReferenceEquals(runspace.SelectedChartDataRow, chartRow) && owner.TryGetChartSource(runspace, chartRow, out _) &&
            TryGetGroupedResultDestination(runspace, index, out var current) && current == destination;

        bool OwnsOriginalSelection() => CanReveal() && selection.SelectedIndex == originalSelection;

        bool CanFocus() => request == _groupChildRevealRequest && IsCurrentResultActionGrid(grid, runspace) &&
            ReferenceEquals(runspace.ResultHistory, history) && ReferenceEquals(grid.Source, destination.Source) &&
            ReferenceEquals(selection.SelectedItem, destination.Node) &&
            (focus?.GetFocusedElement() is null or TopLevel || ReferenceEquals(focus.GetFocusedElement(), originFocus));
    }
}
