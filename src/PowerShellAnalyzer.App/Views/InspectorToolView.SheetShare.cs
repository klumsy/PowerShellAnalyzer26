using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorToolView
{
    private InspectorSheetShareWindow? _sheetShareWindow;

    private async void OnShareInspectorSheetClick(object? sender, RoutedEventArgs e)
    {
        if (_sheetShareWindow is not null || DataContext is not MainWindowViewModel owner ||
            _inspectorLayoutOwner is not { IsBusy: false, IsDebuggerStopped: false, IsRetired: false } runspace ||
            _inspectorMenuSnapshot is not { } snapshot || _inspectorLayoutTarget is not { DebuggerScope: null } target ||
            _inspectorLayoutProjection is not { } projection || TopLevel.GetTopLevel(this) is not MainWindow parent || !IsCurrent()) return;

        var source = $"{runspace.Name} / {target.PickerIdentity}";
        if (InspectorSheetShare.Capture(source, projection, out var error) is not { } report)
        {
            owner.StatusText = error;
            return;
        }

        using var lifetime = new CancellationTokenSource();
        var dialog = _sheetShareWindow = new InspectorSheetShareWindow(report, SaveAsync, lifetime.Token);
        owner.PropertyChanged += Validate;
        runspace.PropertyChanged += Validate;
        DataContextChanged += Validate;
        DetachedFromVisualTree += Validate;
        dialog.Closed += Close;
        try
        {
            await dialog.ShowDialog(parent);
        }
        finally
        {
            owner.PropertyChanged -= Validate;
            runspace.PropertyChanged -= Validate;
            DataContextChanged -= Validate;
            DetachedFromVisualTree -= Validate;
            dialog.Closed -= Close;
            _sheetShareWindow = null;
            lifetime.Cancel();
        }

        bool IsCurrent() => ReferenceEquals(DataContext, owner) && !HasActiveInspectorEdit && IsEffectivelyVisible && parent.IsVisible &&
            ReferenceEquals(TopLevel.GetTopLevel(this), parent) && ReferenceEquals(GetCurrentPropertySheetRunspace(), runspace) &&
            !runspace.IsBusy && !runspace.IsDebuggerStopped && !runspace.IsRetired &&
            ReferenceEquals(runspace.InspectedTarget, target) && ReferenceEquals(runspace.SelectedInspectorTarget, target) &&
            ReferenceEquals(runspace.CurrentInspectorSnapshot, snapshot) && ReferenceEquals(runspace.InspectorSheetItems, projection);

        void Validate(object? sender, EventArgs args)
        {
            if (!lifetime.IsCancellationRequested && !IsCurrent())
            {
                lifetime.Cancel();
                dialog.Retire();
            }
        }

        void Close(object? sender, EventArgs args) => lifetime.Cancel();

        async Task<string?> SaveAsync(Window preview, CancellationToken token)
        {
            if (token.IsCancellationRequested || !IsCurrent()) return null;
            var path = await parent.PickInspectorSheetPathAsync(owner, preview);
            if (path is null || token.IsCancellationRequested || !IsCurrent() || !preview.IsVisible) return null;
            await owner.WriteInspectorSheetAsync(path, report, token);
            return $"Saved {report.Rows.Count:N0} property rows to {Path.GetFileName(path)}.";
        }
    }
}

public partial class MainWindow
{
    internal Task<string?> PickInspectorSheetPathAsync(MainWindowViewModel owner, Window dialog) =>
        PickWorkspacePathAsync(owner, () => _workspacePicker.PickInspectorSheetPathAsync(dialog));
}
