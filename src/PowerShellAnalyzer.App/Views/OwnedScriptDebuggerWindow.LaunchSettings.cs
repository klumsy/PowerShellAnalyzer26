using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class OwnedScriptDebuggerWindow
{
    internal Func<Window, Task<string?>>? PickLaunchDirectory { get; set; }
    private ScriptLaunchWindow? _launchSettingsWindow;

    private async void OnConfigureOwnedLaunchClick(object? sender, RoutedEventArgs e)
    {
        if (_launchSettingsWindow is not null || DataContext is not OwnedScriptDebuggerViewModel debugger ||
            !debugger.CanConfigureLaunch)
            return;

        var settings = _launchSettingsWindow = new ScriptLaunchWindow(debugger, PickLaunchDirectory);
        try
        {
            if (await settings.ShowDialog<ScriptLaunchWindow.ScriptLaunchChoice?>(this) is { } choice &&
                IsVisible && ReferenceEquals(DataContext, debugger))
                debugger.SetLaunchSettings(choice.Options);
        }
        finally
        {
            if (ReferenceEquals(_launchSettingsWindow, settings)) _launchSettingsWindow = null;
        }
    }
}
