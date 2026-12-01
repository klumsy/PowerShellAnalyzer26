using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorToolView
{
    private ObjectInspectionSnapshot? _inspectorMenuSnapshot;
    private CapturedPropertyComparison.Snapshot? _inspectorMenuBaseline;
    private CancellationTokenSource? _inspectorComparisonPreparation;
    private InspectorComparisonWindow? _openInspectorComparison;

    private async void OnSetInspectorBaselineClick(object? sender, RoutedEventArgs e) =>
        await PrepareInspectorComparisonAsync(compare: false);

    private async void OnCompareInspectorBaselineClick(object? sender, RoutedEventArgs e) =>
        await PrepareInspectorComparisonAsync(compare: true);

    private void OnClearInspectorBaselineClick(object? sender, RoutedEventArgs e)
    {
        if (IsCurrentInspectorComparisonMenu() && _inspectorLayoutOwner is { } runspace && _inspectorMenuBaseline is not null)
        {
            _inspectorComparisonPreparation?.Cancel();
            runspace.InspectorBaseline = null;
        }
    }

    private bool IsCurrentInspectorComparisonMenu() => !HasActiveInspectorEdit && _inspectorLayoutOwner is { } runspace &&
        ReferenceEquals(GetCurrentPropertySheetRunspace(), runspace) &&
        ReferenceEquals(runspace.InspectorSheetItems, _inspectorLayoutProjection) &&
        ReferenceEquals(runspace.SelectedInspectorTarget, _inspectorLayoutTarget) &&
        ReferenceEquals(runspace.CurrentInspectorSnapshot, _inspectorMenuSnapshot) &&
        ReferenceEquals(runspace.InspectorBaseline, _inspectorMenuBaseline);

    private async Task PrepareInspectorComparisonAsync(bool compare)
    {
        if (!IsCurrentInspectorComparisonMenu() || _openInspectorComparison is not null ||
            DataContext is not MainWindowViewModel owner || _inspectorLayoutOwner is not { } runspace ||
            _inspectorMenuSnapshot is not { } snapshot || _inspectorLayoutTarget is not { } target ||
            !ReferenceEquals(runspace.InspectedTarget, target) || TopLevel.GetTopLevel(this) is not Window parent ||
            compare && _inspectorMenuBaseline is null)
        {
            return;
        }

        _inspectorComparisonPreparation?.Cancel();
        var baseline = _inspectorMenuBaseline;
        var label = target.PickerOrdinal is { } ordinal ? $"{target.PickerIdentity}  (#{ordinal})" : target.PickerIdentity;
        using var request = new CancellationTokenSource();
        _inspectorComparisonPreparation = request;
        owner.PropertyChanged += RetireIfSuperseded;
        runspace.PropertyChanged += RetireIfSuperseded;
        DetachedFromVisualTree += RetireIfSuperseded;
        DataContextChanged += RetireIfSuperseded;
        try
        {
            var prepared = await Task.Run(() =>
            {
                var captured = CapturedPropertyComparison.Capture(label, snapshot, request.Token);
                var comparison = compare && baseline is not null
                    ? new InspectorComparisonViewModel(baseline, captured,
                        CapturedPropertyComparison.Compare(baseline, captured, request.Token)) : null;
                return (Captured: captured, Comparison: comparison);
            }, request.Token);
            if (!IsCurrent())
            {
                return;
            }

            if (prepared.Comparison is { } comparison)
            {
                ShowInspectorComparison(parent, comparison);
            }
            else
            {
                runspace.InspectorBaseline = prepared.Captured;
                owner.StatusText = "Set Properties comparison baseline.";
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        finally
        {
            owner.PropertyChanged -= RetireIfSuperseded;
            runspace.PropertyChanged -= RetireIfSuperseded;
            DetachedFromVisualTree -= RetireIfSuperseded;
            DataContextChanged -= RetireIfSuperseded;
            if (ReferenceEquals(_inspectorComparisonPreparation, request))
            {
                _inspectorComparisonPreparation = null;
            }
        }

        bool IsCurrent() => !request.IsCancellationRequested && !HasActiveInspectorEdit && IsEffectivelyVisible && parent.IsVisible &&
            ReferenceEquals(_inspectorComparisonPreparation, request) && ReferenceEquals(DataContext, owner) &&
            ReferenceEquals(GetCurrentPropertySheetRunspace(), runspace) &&
            ReferenceEquals(runspace.SelectedInspectorTarget, target) && ReferenceEquals(runspace.InspectedTarget, target) &&
            ReferenceEquals(runspace.CurrentInspectorSnapshot, snapshot) && ReferenceEquals(runspace.InspectorBaseline, baseline);

        void RetireIfSuperseded(object? sender, EventArgs args)
        {
            if (!IsCurrent())
            {
                request.Cancel();
            }
        }
    }

    private void ShowInspectorComparison(Window parent, InspectorComparisonViewModel comparison)
    {
        var dialog = new InspectorComparisonWindow { DataContext = comparison };
        _openInspectorComparison = dialog;
        dialog.Closed += (_, _) => _openInspectorComparison = null;
        var activate = parent.IsActive && dialog.ShowActivated;
        _ = dialog.ShowDialog(parent);
        if (activate && dialog.IsVisible && !dialog.IsActive)
        {
            dialog.Activate();
        }
    }
}
