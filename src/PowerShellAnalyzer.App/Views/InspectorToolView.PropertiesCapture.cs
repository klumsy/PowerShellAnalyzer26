using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorToolView
{
    private CancellationTokenSource? _inspectorCapturePreparation;

    private async void OnOpenInspectorCaptureClick(object? sender, RoutedEventArgs e)
    {
        if (_inspectorCapturePreparation is not null || HasActiveInspectorEdit ||
            _inspectorLayoutOwner is not { IsDebuggerStopped: false, IsRetired: false } runspace ||
            _inspectorLayoutTarget is not { DebuggerScope: null } target || _inspectorMenuSnapshot is not { } snapshot ||
            DataContext is not MainWindowViewModel owner || TopLevel.GetTopLevel(this) is not MainWindow parent ||
            !IsCurrent()) return;

        using var request = new CancellationTokenSource();
        _inspectorCapturePreparation = request;
        owner.PropertyChanged += Retire;
        runspace.PropertyChanged += Retire;
        DetachedFromVisualTree += Retire;
        DataContextChanged += Retire;
        var label = target.PickerOrdinal is { } ordinal ? $"{target.PickerIdentity}  (#{ordinal})" : target.PickerIdentity;
        var runspaceName = runspace.Name;
        try
        {
            var capture = await Task.Run(() => InspectorPropertiesCapture.FromInspection(snapshot, request.Token), request.Token);
            if (!request.IsCancellationRequested && IsCurrent() && capture is not null)
            {
                if (!parent.TryShowPropertiesCapture(label, runspaceName, capture))
                    owner.StatusText = "Close a Properties Capture before opening another.";
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            owner.PropertyChanged -= Retire;
            runspace.PropertyChanged -= Retire;
            DetachedFromVisualTree -= Retire;
            DataContextChanged -= Retire;
            _inspectorCapturePreparation = null;
        }

        bool IsCurrent() => !HasActiveInspectorEdit && IsEffectivelyVisible && parent.IsVisible &&
            ReferenceEquals(DataContext, owner) && ReferenceEquals(GetCurrentPropertySheetRunspace(), runspace) &&
            !runspace.IsDebuggerStopped && !runspace.IsRetired &&
            ReferenceEquals(runspace.SelectedInspectorTarget, target) && ReferenceEquals(runspace.InspectedTarget, target) &&
            ReferenceEquals(runspace.CurrentInspectorSnapshot, snapshot);

        void Retire(object? sender, EventArgs args)
        {
            if (!IsCurrent()) request.Cancel();
        }
    }
}

public partial class MainWindow
{
    private readonly HashSet<ResultsSnapshotWindow> _propertiesCaptures = [];

    internal bool TryShowPropertiesCapture(string label, string runspace, InspectorPropertiesCapture capture)
    {
        if (_propertiesCaptures.Count >= 4) return false;
        var window = new ResultsSnapshotWindow(label, runspace, capture);
        _propertiesCaptures.Add(window);
        window.Closed += (_, _) => _propertiesCaptures.Remove(window);
        window.Show(this);
        return true;
    }
}
