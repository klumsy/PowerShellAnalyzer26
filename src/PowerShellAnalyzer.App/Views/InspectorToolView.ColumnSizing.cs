using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorToolView
{
    private const double DefaultNameRatio = 0.4;
    private const double DefaultNameMaximum = 210;
    private const double MinimumNameWidth = 64;
    private const double MinimumValueWidth = 80;
    private const double ColumnKeyboardStep = 8;
    private const double ClickSlop = 3;

    private double? _preferredNameRatio;
    private ColumnResize? _columnResize;
    private bool _previousDividerClick;

    internal void ResetColumnSizing()
    {
        EndColumnResize();
        _preferredNameRatio = null;
        UpdateNameColumnWidth();
    }

    private static double ClampNameWidth(double width, double requested)
    {
        // Keep both columns viable even if a host is arranged below its normal minimum.
        var scale = Math.Min(1, width / (MinimumNameWidth + MinimumValueWidth));
        return Math.Clamp(Math.Round(requested, MidpointRounding.AwayFromZero),
            MinimumNameWidth * scale, Math.Max(MinimumNameWidth * scale, width - MinimumValueWidth * scale));
    }

    private double PreferredNameWidth(double width) => _preferredNameRatio is { } ratio
        ? width * ratio
        : Math.Min(width * DefaultNameRatio, DefaultNameMaximum);

    private void UpdateNameColumnWidth()
    {
        var width = InspectorPropertyGridHost.Bounds.Width;
        NameColumnWidth = ClampNameWidth(width, PreferredNameWidth(width));
    }

    private void RequestNameWidth(double requested)
    {
        var width = InspectorPropertyGridHost.Bounds.Width;
        var fitted = ClampNameWidth(width, requested);
        // A no-op at a clamp must not overwrite the preference from a larger host.
        if (width > 0 && fitted != ClampNameWidth(width, PreferredNameWidth(width)))
        {
            _preferredNameRatio = fitted / width;
        }
        NameColumnWidth = fitted;
    }

    private void OnInspectorPropertyGridHostSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged)
        {
            EndColumnResize();
            UpdateNameColumnWidth();
        }
    }

    private void OnInspectorControlGettingFocus(object? sender, FocusChangingEventArgs e)
    {
        // Resizing or copying by pointer must not trigger the inline editor's commit-on-blur.
        if (e.NavigationMethod == NavigationMethod.Pointer)
        {
            e.TryCancel();
        }
    }

    private void OnColumnDividerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(InspectorColumnDivider).Properties.IsLeftButtonPressed || _columnResize is not null)
        {
            return;
        }

        e.Handled = true;
        e.PreventGestureRecognition();
        _columnResize = new ColumnResize(e.Pointer, e.GetPosition(InspectorPropertyGridHost), NameColumnWidth,
            _previousDividerClick && e.ClickCount > 1 && e.ClickCount % 2 == 0);
        _previousDividerClick = false;
        InspectorColumnDivider.Classes.Add("dragging");
        e.Pointer.Capture(InspectorColumnDivider);
    }

    private void OnColumnDividerMoved(object? sender, PointerEventArgs e)
    {
        if (_columnResize is { } resize && resize.Pointer == e.Pointer)
        {
            var delta = e.GetPosition(InspectorPropertyGridHost) - resize.Start;
            if (resize.HasMoved || CrossedClickSlop(delta))
            {
                if (!resize.HasMoved)
                {
                    _columnResize = resize with { HasMoved = true };
                }
                NameColumnWidth = ClampNameWidth(InspectorPropertyGridHost.Bounds.Width, resize.StartWidth + delta.X);
            }
            e.Handled = true;
        }
    }

    private void OnColumnDividerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_columnResize is { } resize && resize.Pointer == e.Pointer)
        {
            var delta = e.GetPosition(InspectorPropertyGridHost) - resize.Start;
            EndColumnResize();
            if (resize.HasMoved || CrossedClickSlop(delta))
            {
                RequestNameWidth(resize.StartWidth + delta.X);
            }
            else if (resize.CanReset)
            {
                ResetColumnSizing();
            }
            else
            {
                _previousDividerClick = true;
            }
            e.Handled = true;
        }
    }

    private static bool CrossedClickSlop(Vector delta) => Math.Max(Math.Abs(delta.X), Math.Abs(delta.Y)) > ClickSlop;

    private void OnColumnDividerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_columnResize?.Pointer == e.Pointer)
        {
            CancelColumnResize();
        }
    }

    private void CancelColumnResize()
    {
        if (EndColumnResize())
        {
            UpdateNameColumnWidth();
        }
    }

    private bool EndColumnResize()
    {
        _previousDividerClick = false;
        if (_columnResize is not { } resize)
        {
            return false;
        }

        _columnResize = null;
        InspectorColumnDivider.Classes.Remove("dragging");
        if (resize.Pointer.Captured == InspectorColumnDivider)
        {
            resize.Pointer.Capture(null);
        }
        return true;
    }

    private void OnColumnDividerKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Left:
            case Key.Right:
                CancelColumnResize();
                RequestNameWidth(NameColumnWidth + (e.Key == Key.Left ? -ColumnKeyboardStep : ColumnKeyboardStep));
                break;
            case Key.Home:
                ResetColumnSizing();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private sealed record ColumnResize(IPointer Pointer, Point Start, double StartWidth, bool CanReset, bool HasMoved = false);
}
