using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class TraceResultsView : UserControl
{
    public static readonly FuncValueConverter<string, string> TraceTypeLabel = new(type =>
        type is not null && type.StartsWith("System.", StringComparison.Ordinal) && !type.AsSpan(7).Contains('.')
            ? type[7..]
            : type ?? string.Empty);

    private const double HitPaneMinHeight = 90;
    private const double ValuesPaneMinHeight = 94;
    private const double SplitterSize = 6;
    private TraceLayout _layout;
    private bool _selectionRevealQueued;
    private bool _bindingTraceHits;
    private RunspaceTabViewModel? _traceRunspace;
    private (GridLength Hits, GridLength Values) _verticalSplit = (GridLength.Star, GridLength.Star);
    private (GridLength Hits, GridLength Values) _horizontalSplit =
        (new(6, GridUnitType.Star), new(5, GridUnitType.Star));

    public TraceResultsView()
    {
        InitializeComponent();
        TraceGridClipboard.Attach(TraceCaptureGrid, values: false, GetTraceProjection);
        TraceGridClipboard.Attach(TraceValuesGrid, values: true, GetTraceProjection);
        DataContextChanged += (_, _) =>
        {
            TrackTraceRunspace(this.IsAttachedToVisualTree() ? DataContext as RunspaceTabViewModel : null);
            UpdatePaneVisibility();
            QueueTraceSelectionReveal();
        };
        AttachedToVisualTree += (_, _) => TrackTraceRunspace(DataContext as RunspaceTabViewModel);
        DetachedFromVisualTree += (_, _) => TrackTraceRunspace(null);
        TraceCaptureGrid.SizeChanged += OnTraceGridSizeChanged;
        TraceValuesGrid.SizeChanged += OnTraceGridSizeChanged;
    }

    private TraceGridClipboard.Projection? GetTraceProjection() => DataContext is RunspaceTabViewModel { IsTraceResultsMode: true } runspace
        ? new(runspace, runspace.VisibleTraceCaptures, runspace.SelectedTraceCapture) : null;

    private void TrackTraceRunspace(RunspaceTabViewModel? runspace)
    {
        if (ReferenceEquals(_traceRunspace, runspace))
        {
            return;
        }

        if (_traceRunspace is not null)
        {
            _traceRunspace.PropertyChanged -= OnTraceRunspaceChanged;
        }
        _traceRunspace = runspace;
        if (runspace is not null)
        {
            runspace.PropertyChanged += OnTraceRunspaceChanged;
        }
        BindTraceHits();
        QueueTraceSelectionReveal();
    }

    private void OnTraceRunspaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RunspaceTabViewModel.VisibleTraceCaptures) or nameof(RunspaceTabViewModel.SelectedTraceCapture))
        {
            BindTraceHits();
        }
    }

    private void BindTraceHits()
    {
        // DataGrid currency can change during a source swap; only a deliberate selection may change the target.
        _bindingTraceHits = true;
        try
        {
            var hits = _traceRunspace?.VisibleTraceCaptures;
            var selected = _traceRunspace?.SelectedTraceCapture;
            if (!ReferenceEquals(TraceCaptureGrid.ItemsSource, hits))
            {
                TraceCaptureGrid.ItemsSource = hits;
                QueueTraceSelectionReveal();
            }
            if (!ReferenceEquals(TraceCaptureGrid.SelectedItem, selected))
            {
                TraceCaptureGrid.SelectedItem = selected;
            }
        }
        finally
        {
            _bindingTraceHits = false;
        }
    }

    internal bool FocusVisibleTraceHit()
    {
        if (_traceRunspace is not { IsTraceResultsMode: true } runspace ||
            runspace.VisibleTraceCaptures.FirstOrDefault() is not { } first)
        {
            return false;
        }

        var selected = runspace.SelectedTraceCapture ?? first;
        if (_layout == TraceLayout.SinglePane)
        {
            runspace.PrefersTraceValuesPane = false;
            UpdatePaneVisibility();
        }
        if (!TraceCaptureGrid.Focus(NavigationMethod.Tab))
        {
            return false;
        }

        TraceCaptureGrid.SelectedItem = selected;
        TraceCaptureGrid.ScrollIntoView(selected, null);
        return true;
    }

    private void OnTraceGridSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Height < e.PreviousSize.Height)
        {
            QueueTraceSelectionReveal();
        }
    }

    private void QueueTraceSelectionReveal()
    {
        if (_selectionRevealQueued)
        {
            return;
        }

        _selectionRevealQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _selectionRevealQueued = false;
            RestoreTraceSelection();
        }, DispatcherPriority.Loaded);
    }

    private void RestoreTraceSelection()
    {
        if (DataContext is RunspaceTabViewModel runspace &&
            ReferenceEquals(TraceCaptureGrid.ItemsSource, runspace.VisibleTraceCaptures))
        {
            if (!ReferenceEquals(TraceCaptureGrid.SelectedItem, runspace.SelectedTraceCapture))
            {
                BindTraceHits();
            }
            if (TraceCaptureGrid.IsEffectivelyVisible && runspace.SelectedTraceCapture is { } selected)
            {
                TraceCaptureGrid.ScrollIntoView(selected, null);
            }
            if (TraceValuesGrid.IsEffectivelyVisible && TraceValuesGrid.SelectedItem is { } value &&
                runspace.SelectedTraceCapture is { } hit && ReferenceEquals(TraceValuesGrid.ItemsSource, hit.Values))
            {
                TraceValuesGrid.ScrollIntoView(value, null);
            }
        }
    }

    private void OnTraceCaptureChanged(object? sender, SelectionChangedEventArgs e)
    {
        // Clearing a grid while attaching another runspace must not clear either runspace's saved selection.
        if (!_bindingTraceHits && _traceRunspace is { } runspace &&
            ReferenceEquals(DataContext, runspace) && TraceCaptureGrid.SelectedItem is TracepointHitViewModel capture &&
            ReferenceEquals(TraceCaptureGrid.ItemsSource, runspace.VisibleTraceCaptures) && runspace.VisibleTraceCaptures.Contains(capture))
        {
            runspace.SelectedTraceCapture = capture;
        }
    }

    private void OnTraceLayoutSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var layout = e.NewSize.Width >= 570 && e.NewSize.Height >= ValuesPaneMinHeight ? TraceLayout.SideBySide
            : e.NewSize.Height >= HitPaneMinHeight + SplitterSize + ValuesPaneMinHeight ? TraceLayout.Stacked
            : TraceLayout.SinglePane;
        if (layout == _layout)
        {
            return;
        }

        var owner = DataContext as RunspaceTabViewModel;
        var topLevel = TopLevel.GetTopLevel(this);
        var origin = topLevel?.FocusManager?.GetFocusedElement();
        Control? restoreFocus = null;
        if (layout == TraceLayout.SinglePane && owner is not null)
        {
            if (!TraceGoToSource.IsFocused && (TraceCaptureList.IsKeyboardFocusWithin || TraceCaptureDetails.IsKeyboardFocusWithin))
            {
                owner.PrefersTraceValuesPane = TraceCaptureDetails.IsKeyboardFocusWithin;
            }
            if (TraceGoToSource.IsFocused)
            {
                restoreFocus = TraceCompactGoToSource;
            }
            else if (TraceCaptureSplitter.IsFocused)
            {
                restoreFocus = owner.PrefersTraceValuesPane ? TraceShowValues : TraceShowHits;
            }
        }
        else if (_layout == TraceLayout.SinglePane && TraceCompactSelector.IsKeyboardFocusWithin)
        {
            restoreFocus = TraceCompactGoToSource.IsFocused ? TraceGoToSource
                : owner?.PrefersTraceValuesPane == true && TraceValuesGrid.IsVisible ? TraceValuesGrid
                : TraceCaptureGrid;
        }

        if (_layout == TraceLayout.Stacked)
        {
            var rows = TraceCaptureLayout.RowDefinitions;
            _verticalSplit = (rows[0].Height, rows[2].Height);
        }
        else if (_layout == TraceLayout.SideBySide)
        {
            var columns = TraceCaptureLayout.ColumnDefinitions;
            _horizontalSplit = (columns[0].Width, columns[2].Width);
        }

        _layout = layout;
        ApplyTraceGeometry(layout);
        UpdatePaneVisibility();
        QueueTraceSelectionReveal();
        if (restoreFocus is not null)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (layout != _layout || !ReferenceEquals(DataContext, owner) ||
                    !ReferenceEquals(TopLevel.GetTopLevel(this), topLevel) ||
                    !restoreFocus.IsEffectivelyVisible || !restoreFocus.IsEffectivelyEnabled)
                {
                    return;
                }

                var focused = topLevel?.FocusManager?.GetFocusedElement();
                if (ReferenceEquals(focused, origin) || focused is null or TopLevel || focused is Control { IsEffectivelyVisible: false })
                {
                    restoreFocus.Focus(NavigationMethod.Tab);
                }
            }, DispatcherPriority.Loaded);
        }
    }

    private void ApplyTraceGeometry(TraceLayout layout)
    {
        var wide = layout == TraceLayout.SideBySide;
        var single = layout == TraceLayout.SinglePane;
        TraceCaptureLayout.ColumnDefinitions = new ColumnDefinitions(wide ? "6*,6,5*" : "*");
        TraceCaptureLayout.RowDefinitions = new RowDefinitions(wide ? "*" : single ? "Auto,*" : "*,6,*");
        Grid.SetRow(TraceCaptureList, single ? 1 : 0);
        Grid.SetRow(TraceCaptureDetails, wide ? 0 : single ? 1 : 2);
        Grid.SetColumn(TraceCaptureDetails, wide ? 2 : 0);
        Grid.SetRow(TraceCaptureSplitter, wide || single ? 0 : 1);
        Grid.SetColumn(TraceCaptureSplitter, wide ? 1 : 0);
        TraceCaptureSplitter.ResizeDirection = wide ? GridResizeDirection.Columns : GridResizeDirection.Rows;
        TraceCaptureSplitter.Classes.Set("horizontal", !wide);
        if (wide)
        {
            TraceCaptureLayout.ColumnDefinitions[0].MinWidth = 225;
            TraceCaptureLayout.ColumnDefinitions[2].MinWidth = 225;
            TraceCaptureLayout.ColumnDefinitions[0].Width = _horizontalSplit.Hits;
            TraceCaptureLayout.ColumnDefinitions[2].Width = _horizontalSplit.Values;
        }
        else if (!single)
        {
            TraceCaptureLayout.RowDefinitions[0].MinHeight = HitPaneMinHeight;
            TraceCaptureLayout.RowDefinitions[2].MinHeight = ValuesPaneMinHeight;
            TraceCaptureLayout.RowDefinitions[0].Height = _verticalSplit.Hits;
            TraceCaptureLayout.RowDefinitions[2].Height = _verticalSplit.Values;
        }
    }

    private void OnTracePaneClick(object? sender, RoutedEventArgs e)
    {
        if (_layout == TraceLayout.SinglePane && DataContext is RunspaceTabViewModel runspace)
        {
            runspace.PrefersTraceValuesPane = ReferenceEquals(sender, TraceShowValues);
            UpdatePaneVisibility();
            QueueTraceSelectionReveal();
        }
    }

    private void UpdatePaneVisibility()
    {
        var single = _layout == TraceLayout.SinglePane;
        var values = (DataContext as RunspaceTabViewModel)?.PrefersTraceValuesPane == true;
        TraceCompactSelector.IsVisible = single;
        TraceCaptureSplitter.IsVisible = TraceCaptureListHeader.IsVisible = TraceCaptureDetailsHeader.IsVisible = !single;
        TraceCaptureList.IsVisible = !single || !values;
        TraceCaptureDetails.IsVisible = !single || values;
        TraceShowHits.IsChecked = !values;
        TraceShowValues.IsChecked = values;
    }

    private async void OnTraceGoToSource(object? sender, RoutedEventArgs e)
    {
        if (DataContext is RunspaceTabViewModel { SelectedTraceCapture: { CanNavigate: true } capture } runspace &&
            this.FindAncestorOfType<MainWindow>()?.DataContext is MainWindowViewModel owner)
        {
            await owner.NavigateTraceSourceAsync(runspace, capture);
        }
    }

    private enum TraceLayout { Unmeasured, Stacked, SideBySide, SinglePane }
}
