using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorToolView
{
    private ResultVariableWindow? _inspectorVariableWindow;

    private static CapturedInspectionValue? GetReusableInspectorValue(InspectorRowAction action) => GetInspectorRowValue(action, drill: false);

    private static CapturedInspectionValue? GetInspectorRowValue(InspectorRowAction action, bool drill) =>
        action.Runspace is { IsBusy: false, IsDebuggerStopped: false, IsRetired: false, IsStartingProfile: false,
            CurrentDebuggerStop: null, InspectionRequest: null } &&
        !action.Snapshot.IsPreview && action.Target.DebuggerScope is null
        ? action.Item switch
        {
            PropertyEntryViewModel entry => entry.CapturedValue,
            PropertyNodeViewModel node => drill ? node.DrillValue : node.CapturedValue,
            InspectorInlineRowViewModel { IsRootCollectionHeader: false } row => drill ? row.Node.DrillValue : row.Node.CapturedValue,
            _ => null
        }
        : null;

    private async Task StoreInspectorValueAsync(InspectorRowAction action, CapturedInspectionValue captured)
    {
        if (_inspectorVariableWindow is not null || !action.Menu.IsOpen || !IsCurrentInspectorRowAction(action) ||
            !ReferenceEquals(GetReusableInspectorValue(action), captured) ||
            action.TopLevel is not MainWindow window || action.Runspace.Session.CaptureResultVariableContext() is not { } context)
            return;

        var history = action.Runspace.ResultHistory;
        using var retired = CancellationTokenSource.CreateLinkedTokenSource(history.Token);
        action.Menu.Close();
        if (!IsCurrent())
            return;

        var dialog = new ResultVariableWindow($"{action.Capture.Path}\n{action.Capture.Type}", group: false, StoreAsync, property: true);
        _inspectorVariableWindow = dialog;
        action.Owner.PropertyChanged += Validate;
        action.Runspace.PropertyChanged += Validate;
        action.Item.PropertyChanged += Validate;
        action.Row.DataContextChanged += ValidateRow;
        action.Row.DetachedFromVisualTree += ValidateRow;
        window.DataContextChanged += ValidateRow;

        string? stored;
        try
        {
            stored = await dialog.ShowDialog<string?>(window);
        }
        finally
        {
            _inspectorVariableWindow = null;
            action.Owner.PropertyChanged -= Validate;
            action.Runspace.PropertyChanged -= Validate;
            action.Item.PropertyChanged -= Validate;
            action.Row.DataContextChanged -= ValidateRow;
            action.Row.DetachedFromVisualTree -= ValidateRow;
            window.DataContextChanged -= ValidateRow;
        }

        if (IsCurrent())
        {
            if (stored is not null)
                action.Owner.StatusText = $"Stored the captured value in ${stored}.";

            Dispatcher.UIThread.Post(() =>
            {
                if (IsCurrent() && action.Origin is { IsEffectivelyVisible: true } origin &&
                    ReferenceEquals(TopLevel.GetTopLevel(origin), window) &&
                    window.FocusManager?.GetFocusedElement() is null or TopLevel)
                    origin.Focus(NavigationMethod.Tab);
            }, DispatcherPriority.Loaded);
        }

        bool IsCurrent() => !retired.IsCancellationRequested && window.IsVisible && ReferenceEquals(window.DataContext, action.Owner) &&
            ReferenceEquals(action.Runspace.ResultHistory, history) && IsCurrentInspectorRowCapture(action) &&
            ReferenceEquals(GetReusableInspectorValue(action), captured);

        void Validate(object? sender, PropertyChangedEventArgs e) => ValidateRow(sender, e);
        void ValidateRow(object? sender, EventArgs e)
        {
            if (!IsCurrent())
                retired.Cancel();
        }

        async Task<ResultVariableAssignment> StoreAsync(string name, CancellationToken closeToken)
        {
            if (!IsCurrent())
                return ResultVariableAssignment.Unavailable;
            using var request = CancellationTokenSource.CreateLinkedTokenSource(retired.Token, closeToken);
            try
            {
                return await action.Runspace.Session.TryStoreResultVariableAsync(context, name, captured.Value, request.Token);
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
                return ResultVariableAssignment.Unavailable;
            }
        }
    }
}
