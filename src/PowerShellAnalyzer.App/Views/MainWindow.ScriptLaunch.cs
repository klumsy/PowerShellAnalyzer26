using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private ScriptLaunchWindow? _scriptLaunchWindow;

    private async void OnRunWithArgumentsClick(object? sender, RoutedEventArgs e) => await ShowScriptLaunchAsync(debug: false);
    private async void OnDebugWithArgumentsClick(object? sender, RoutedEventArgs e) => await ShowScriptLaunchAsync(debug: true);

    private async Task ShowScriptLaunchAsync(bool debug)
    {
        if (!IsVisible || DataContext is not MainWindowViewModel model || _scriptLaunchWindow is not null)
            return;
        if (model.CaptureScriptLaunchTarget() is not { } target)
        {
            model.StatusText = "Script Launch requires a .ps1 file or an untitled script, and an idle runspace.";
            return;
        }
        var dialog = new ScriptLaunchWindow(target, debug, _workspacePicker.PickFolderAsync);
        _scriptLaunchWindow = dialog;
        try
        {
            var choice = await dialog.ShowDialog<ScriptLaunchWindow.ScriptLaunchChoice?>(this);
            if (choice is null || !IsVisible || !ReferenceEquals(DataContext, model))
                return;
            if (!await target.Launch(choice.Options, choice.Debug))
                model.StatusText = "The script or runspace changed. Review the launch again.";
        }
        finally
        {
            if (ReferenceEquals(_scriptLaunchWindow, dialog))
                _scriptLaunchWindow = null;
        }
    }
}
