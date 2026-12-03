using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private ConsoleDisplayWindow? _consoleDisplayWindow;

    private async void OnConsoleDisplayClick(object? sender, RoutedEventArgs e)
    {
        if (!IsVisible || DataContext is not MainWindowViewModel { SelectedRunspace: { IsRetired: false } runspace } owner) return;
        if (_consoleDisplayWindow is { } existing)
        {
            existing.Activate();
            return;
        }

        var focus = FocusManager?.GetFocusedElement();
        var initial = runspace.ConsoleDisplaySettings;
        var window = new ConsoleDisplayWindow(runspace.Name, initial, RunspaceWorkspace.MeasureConsoleFit);
        _consoleDisplayWindow = window;
        var draft = await window.ShowDialog<ConsoleDisplay?>(this);
        if (!ReferenceEquals(_consoleDisplayWindow, window)) return;
        _consoleDisplayWindow = null;
        if (!IsCurrent()) return;

        if (draft is not null && initial == runspace.ConsoleDisplaySettings)
        {
            runspace.ConsoleDisplaySettings = draft;
            RunspaceWorkspace.RefreshConsoleFit();
        }
        Dispatcher.UIThread.Post(() =>
        {
            if (IsCurrent() && _consoleDisplayWindow is null && focus is Control { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } control &&
                GetTopLevel(control) == this) control.Focus();
        }, DispatcherPriority.Loaded);

        bool IsCurrent() => IsVisible && ReferenceEquals(DataContext, owner) &&
            ReferenceEquals(owner.SelectedRunspace, runspace) && !runspace.IsRetired;
    }

    private void CloseConsoleDisplay()
    {
        var window = _consoleDisplayWindow;
        _consoleDisplayWindow = null;
        window?.Close();
    }
}
