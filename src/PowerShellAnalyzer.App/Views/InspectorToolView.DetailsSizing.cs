using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorToolView
{
    private const double AutoDetailsLimit = 148;
    private const double MinimumDetailsHeight = 48;
    private const double EditableRowReserve = 26;
    private const double DetailsKeyboardStep = 12;
    private const string DetailsToggleHint = "Tree, captured value, and raw object details";

    public static readonly DirectProperty<InspectorToolView, bool> CanBrowseInspectorItemsProperty =
        AvaloniaProperty.RegisterDirect<InspectorToolView, bool>(nameof(CanBrowseInspectorItems), view => view.CanBrowseInspectorItems);

    private bool _canBrowseInspectorItems;
    public bool CanBrowseInspectorItems => _canBrowseInspectorItems;

    private double _maximumDetailsHeight;
    private double? _preferredDetailsHeight;
    private double? _previewDetailsHeight;
    private DetailsResize? _detailsResize;
    private bool ShowsInspectorTreeMatch => InspectorSheetEmptyState.IsVisible && InspectorTreeMatchPrompt.IsVisible;

    private void ConfigureDetailsSizing()
    {
        InspectorDetailsPanel.MinHeight = MinimumDetailsHeight;
        // The star-sized sheet can absorb these changes without invalidating its parent's measure.
        InspectorStatusBar.PropertyChanged += OnDetailsBudgetChanged;
        InspectorReadLiveButton.PropertyChanged += OnDetailsBudgetChanged;
        InspectorEditErrorBar.PropertyChanged += OnDetailsBudgetChanged;
        InspectorEditError.PropertyChanged += OnDetailsBudgetChanged;
        InspectorSheetEmptyState.PropertyChanged += OnDetailsBudgetChanged;
        InspectorTreeMatchPrompt.PropertyChanged += OnDetailsBudgetChanged;
        InspectorPropertySheetList.SizeChanged += OnDetailsViewportChanged;
    }

    private void OnDetailsBudgetChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if ((InspectorDetailsToggle.IsChecked == true || ShowsInspectorTreeMatch) &&
            (e.Property == IsVisibleProperty || e.Property == TextBlock.TextProperty))
        {
            InvalidateMeasure();
        }
    }

    private void OnDetailsViewportChanged(object? sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Height >= e.PreviousSize.Height || _edit is not { } edit)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_edit, edit) && edit.Editor.IsEffectivelyVisible)
            {
                edit.Editor.BringIntoView();
            }
        }, DispatcherPriority.Loaded);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var requested = InspectorDetailsToggle.IsChecked == true;
        var treeMatchAvailable = ShowsInspectorTreeMatch;
        var hasCollection = DataContext is MainWindowViewModel { SelectedRunspace: { } runspace } &&
            runspace.InspectorEntries.Any(entry => entry.HasCapturedCollectionItems);
        if (requested || treeMatchAvailable || hasCollection)
        {
            _maximumDetailsHeight = CalculateInspectorTreeBudget(availableSize);
        }

        var fits = _maximumDetailsHeight >= MinimumDetailsHeight;
        SetAndRaise(CanBrowseInspectorItemsProperty, ref _canBrowseInspectorItems, hasCollection && fits);
        if (treeMatchAvailable)
        {
            InspectorGoToTreeMatch.IsEnabled = fits;
            InspectorTreeMatchText.Text = fits ? "Matches in Details" : "Resize for Details";
        }

        var show = requested && fits;
        if (!show && InspectorDetailsPanel.IsVisible)
        {
            CancelDetailsResize();
            if (InspectorDetailsPanel.IsKeyboardFocusWithin || InspectorDetailsGrip.IsFocused)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (!InspectorDetailsPanel.IsVisible && InspectorDetailsToggle.IsEffectivelyVisible &&
                        TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null or TopLevel)
                    {
                        InspectorDetailsToggle.Focus();
                    }
                }, DispatcherPriority.Input);
            }
        }

        InspectorDetailsGrip.IsVisible = InspectorDetailsPanel.IsVisible = show;
        ToolTip.SetTip(InspectorDetailsToggle, requested && !show
            ? "Details will return when Properties has more height."
            : DetailsToggleHint);

        var height = _previewDetailsHeight ?? _preferredDetailsHeight;
        // Constrain the shelf itself so the active tab measures with a finite scroll viewport.
        InspectorDetailsPanel.MaxHeight = height is null ? Math.Min(_maximumDetailsHeight, AutoDetailsLimit) : _maximumDetailsHeight;
        InspectorDetailsPanel.Height = show && height is double pixels ? ClampDetailsHeight(pixels) : double.NaN;
        return base.MeasureOverride(availableSize);
    }

    private bool HasRoomForInspectorTree() => CalculateInspectorTreeBudget(Bounds.Size) >= MinimumDetailsHeight;

    private double CalculateInspectorTreeBudget(Size availableSize)
    {
        // Budget for the actual chrome and status/error text before giving space to the shelf.
        var unboundedHeight = new Size(availableSize.Width, double.PositiveInfinity);
        var sheetReserve = Math.Max(EditableRowReserve, MeasureHeight(InspectorSheetEmptyState, unboundedHeight));
        var reserved = MeasureHeight(InspectorTargetBar, unboundedHeight)
            + MeasureHeight(InspectorActionBar, unboundedHeight)
            + MeasureHeight(InspectorColumnHeader, unboundedHeight)
            + MeasureHeight(InspectorStatusBar, unboundedHeight)
            + MeasureHeight(InspectorEditErrorBar, unboundedHeight)
            + sheetReserve + InspectorDetailsGrip.Height;
        return Math.Max(0, Math.Floor(availableSize.Height - reserved));
    }

    private static double MeasureHeight(Control control, Size constraint)
    {
        control.Measure(constraint);
        return control.DesiredSize.Height;
    }

    private double ClampDetailsHeight(double requested) =>
        Math.Clamp(Math.Round(requested), MinimumDetailsHeight, Math.Max(MinimumDetailsHeight, _maximumDetailsHeight));

    private void OnInspectorDetailsToggleIsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (e.Source == InspectorDetailsToggle)
        {
            InvalidateMeasure();
        }
    }

    internal void ResetDetailsSizing()
    {
        CancelDetailsResize();
        _preferredDetailsHeight = null;
        InvalidateMeasure();
    }

    private void RequestDetailsHeight(double startHeight, double requested)
    {
        var fitted = ClampDetailsHeight(requested);
        // Resizing against an existing clamp must not discard a taller preference.
        if (Math.Abs(fitted - startHeight) >= 1)
        {
            _preferredDetailsHeight = fitted;
        }
        InvalidateMeasure();
    }

    private void OnDetailsGripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || _detailsResize is not null)
        {
            return;
        }

        _detailsResize = new DetailsResize(e.Pointer, e.GetPosition(this).Y, InspectorDetailsPanel.Bounds.Height);
        InspectorDetailsGrip.Classes.Add("dragging");
        e.Pointer.Capture(InspectorDetailsGrip);
        e.PreventGestureRecognition();
        e.Handled = true;
    }

    private void OnDetailsGripMoved(object? sender, PointerEventArgs e)
    {
        if (_detailsResize is { } resize && resize.Pointer == e.Pointer)
        {
            var delta = resize.StartY - e.GetPosition(this).Y;
            if (_previewDetailsHeight is not null || Math.Abs(delta) > ClickSlop)
            {
                _previewDetailsHeight = resize.StartHeight + delta;
                InvalidateMeasure();
            }
            e.Handled = true;
        }
    }

    private void OnDetailsGripReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_detailsResize is { } resize && resize.Pointer == e.Pointer)
        {
            var delta = resize.StartY - e.GetPosition(this).Y;
            var moved = _previewDetailsHeight is not null || Math.Abs(delta) > ClickSlop;
            CancelDetailsResize();
            if (moved)
            {
                RequestDetailsHeight(resize.StartHeight, resize.StartHeight + delta);
            }
            e.Handled = true;
        }
    }

    private void OnDetailsGripCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_detailsResize?.Pointer == e.Pointer)
        {
            CancelDetailsResize();
        }
    }

    private void CancelDetailsResize()
    {
        if (_detailsResize is not { } resize)
        {
            return;
        }

        _detailsResize = null;
        _previewDetailsHeight = null;
        InspectorDetailsGrip.Classes.Remove("dragging");
        if (resize.Pointer.Captured == InspectorDetailsGrip)
        {
            resize.Pointer.Capture(null);
        }
        InvalidateMeasure();
    }

    private void OnDetailsGripKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Up:
            case Key.Down:
                CancelDetailsResize();
                var height = InspectorDetailsPanel.Bounds.Height;
                RequestDetailsHeight(height, height + (e.Key == Key.Up ? DetailsKeyboardStep : -DetailsKeyboardStep));
                break;
            case Key.Home:
                ResetDetailsSizing();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private sealed record DetailsResize(IPointer Pointer, double StartY, double StartHeight);
}
