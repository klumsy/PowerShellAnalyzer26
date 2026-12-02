using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class OwnedScriptDebuggerWindow
{
    private RuntimeErrorsWindow? _runtimeErrorsWindow;

    private async void OnOwnedRuntimeErrorsClick(object? sender, RoutedEventArgs e)
    {
        if (_runtimeErrorsWindow is not null || !IsVisible || _debuggerOwner is not { HasRuntimeErrors: true } debugger) return;
        var window = _runtimeErrorsWindow = new RuntimeErrorsWindow
        {
            DataContext = new RuntimeErrorsViewModel(debugger.CaptureRuntimeErrors(), navigate: null)
        };
        try { await window.ShowDialog(this); }
        finally { _runtimeErrorsWindow = null; }
    }
}
