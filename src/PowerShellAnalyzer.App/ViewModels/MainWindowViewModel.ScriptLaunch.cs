using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal ScriptLaunchTarget? CaptureScriptLaunchTarget()
    {
        if (_isDisposing || SelectedDocument is not { } document ||
            (document.SourcePath is { } path && !Path.GetExtension(path).Equals(".ps1", StringComparison.OrdinalIgnoreCase)) ||
            SelectedRunspace is not { IsBusy: false, IsDebuggerStopped: false, IsStartingProfile: false } runspace)
            return null;

        var intent = Interlocked.Read(ref _sourceRunIntent);
        var textRevision = document.TextRevision;
        var pathRevision = document.SourcePathRevision;
        return new(document.DisplayTitle, runspace.Name, document.LastScriptLaunch, LaunchAsync);

        async Task<bool> LaunchAsync(ScriptLaunchOptions settings, bool debug)
        {
            if (_isDisposing || runspace.IsRetired || runspace.IsBusy || runspace.IsDebuggerStopped ||
                runspace.IsStartingProfile || runspace.IsUpdatingReloadedBreakpoints ||
                !ReferenceEquals(SelectedRunspace, runspace) || !ReferenceEquals(SelectedDocument, document) ||
                !Documents.Contains(document) || Interlocked.Read(ref _sourceRunIntent) != intent ||
                document.TextRevision != textRevision || document.SourcePathRevision != pathRevision)
                return false;

            document.LastScriptLaunch = settings;
            await LaunchDebugDocumentAsync(stepAtEntry: false, launchOptions: settings, startInDebugger: debug);
            return true;
        }
    }

    internal sealed record ScriptLaunchTarget(string Title, string Runspace, ScriptLaunchOptions? Previous,
        Func<ScriptLaunchOptions, bool, Task<bool>> Launch);
}
