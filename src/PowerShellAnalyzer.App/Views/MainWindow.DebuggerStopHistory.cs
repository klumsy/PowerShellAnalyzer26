using System.ComponentModel;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private DebuggerStopHistoryWindow? _workbenchStopHistory;

    private async void OnDebuggerStopHistoryMenuClick(object? sender, RoutedEventArgs e) => await ShowDebuggerStopHistoryAsync();

    internal async Task ShowDebuggerStopHistoryAsync()
    {
        if (!IsVisible || _workbenchStopHistory is not null || DataContext is not MainWindowViewModel owner ||
            owner.SelectedRunspace is not { CanBrowseDebuggerStopHistory: true } runspace)
            return;

        var dialog = new DebuggerStopHistoryWindow
        {
            DataContext = new DebuggerStopHistoryViewModel(runspace.CaptureDebuggerStopHistory(), $"WORKBENCH DEBUGGER / {runspace.Name}")
        };
        _workbenchStopHistory = dialog;
        owner.PropertyChanged += Validate;
        runspace.PropertyChanged += Validate;
        DataContextChanged += ValidateContext;
        try
        {
            await dialog.ShowDialog(this);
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
}
