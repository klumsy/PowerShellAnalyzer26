using System.ComponentModel;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private DebuggerStopHistoryWindow? _workbenchStopHistory;

    private async void OnDebuggerStopHistoryMenuClick(object? sender, RoutedEventArgs e) => await ShowDebuggerStopHistoryAsync();

    internal async Task ShowDebuggerStopHistoryAsync(bool showActiveBreakpointHits = false)
    {
        if (!IsVisible || _workbenchStopHistory is not null || DataContext is not MainWindowViewModel owner ||
            owner.SelectedRunspace is not { CanBrowseDebuggerStopHistory: true } runspace)
            return;

        var stopId = showActiveBreakpointHits && runspace.HasActiveBreakpointHits ? runspace.CurrentDebuggerStop?.StopId : null;
        if (showActiveBreakpointHits && stopId is null) return;

        var dialog = new DebuggerStopHistoryWindow
        {
            DataContext = new DebuggerStopHistoryViewModel(runspace.CaptureDebuggerStopHistory(), $"WORKBENCH DEBUGGER / {runspace.Name}", stopId,
                owner.CreateStopHistoryNavigator(() => ReferenceEquals(DataContext, owner) &&
                    ReferenceEquals(owner.SelectedRunspace, runspace) && runspace.CanBrowseDebuggerStopHistory))
        };
        _workbenchStopHistory = dialog;
        owner.PropertyChanged += Validate;
        runspace.PropertyChanged += Validate;
        DataContextChanged += ValidateContext;
        try
        {
            if (await dialog.ShowDialog<WorkspaceSymbolNavigation?>(this) is { } target)
                FocusStopHistorySource(owner, target);
        }
        finally
        {
            owner.PropertyChanged -= Validate;
            runspace.PropertyChanged -= Validate;
            DataContextChanged -= ValidateContext;
            _workbenchStopHistory = null;
        }

        void Validate(object? sender, PropertyChangedEventArgs e) => ValidateContext(sender, e);
        void ValidateContext(object? sender, EventArgs e)
        {
            if (dialog.IsVisible && (!ReferenceEquals(DataContext, owner) || !ReferenceEquals(owner.SelectedRunspace, runspace) ||
                !runspace.CanBrowseDebuggerStopHistory))
                dialog.Close();
        }
    }

    internal void FocusStopHistorySource(MainWindowViewModel owner, WorkspaceSymbolNavigation target)
    {
        if (!IsCurrent()) return;
        Activate();
        DocumentArea.RevealSourceLocation(target.Document, target.Offset, IsCurrent);

        bool IsCurrent() => IsVisible && ReferenceEquals(DataContext, owner) && target.IsCurrent(owner) &&
            target.Document.CaretOffset == target.Offset;
    }
}
