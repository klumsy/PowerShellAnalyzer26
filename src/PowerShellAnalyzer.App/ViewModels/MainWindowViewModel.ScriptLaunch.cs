using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly IScriptLaunchProfileStore _scriptLaunchProfileStore;

    internal ScriptLaunchTarget? CaptureScriptLaunchTarget()
    {
        if (_isDisposing || SelectedDocument is not { } document ||
            (document.SourcePath is { } path && !Path.GetExtension(path).Equals(".ps1", StringComparison.OrdinalIgnoreCase)) ||
            SelectedRunspace is not { IsBusy: false, IsDebuggerStopped: false, IsStartingProfile: false } runspace)
            return null;

        var intent = Interlocked.Read(ref _sourceRunIntent);
        var textRevision = document.TextRevision;
        var pathRevision = document.SourcePathRevision;
        ScriptLaunchProfileAccess? profiles = document.SourcePath is { } sourcePath && Path.IsPathFullyQualified(sourcePath)
            ? CreateScriptLaunchProfileAccess(sourcePath, IsCurrent)
            : null;
        return new(document.DisplayTitle, runspace.Name, document.LastScriptLaunch, profiles, LaunchAsync);

        bool IsCurrent() =>
            !_isDisposing && !runspace.IsRetired && !runspace.IsBusy && !runspace.IsDebuggerStopped &&
            !runspace.IsStartingProfile && !runspace.IsUpdatingReloadedBreakpoints &&
            ReferenceEquals(SelectedRunspace, runspace) && ReferenceEquals(SelectedDocument, document) &&
            Documents.Contains(document) && Interlocked.Read(ref _sourceRunIntent) == intent &&
            document.TextRevision == textRevision && document.SourcePathRevision == pathRevision;

        async Task<bool> LaunchAsync(ScriptLaunchOptions settings, bool debug)
        {
            if (!IsCurrent()) return false;
            document.LastScriptLaunch = settings;
            await LaunchDebugDocumentAsync(stepAtEntry: false, launchOptions: settings, startInDebugger: debug);
            return true;
        }
    }

    private ScriptLaunchProfileAccess CreateScriptLaunchProfileAccess(string sourcePath, Func<bool> isCurrent) => new(
        token => _scriptLaunchProfileStore.LoadAsync(_artifactRoot, sourcePath, token),
        (edited, token) => isCurrent() ? _scriptLaunchProfileStore.SaveAsync(_artifactRoot, sourcePath, edited, token) :
            throw new InvalidOperationException("The script or launch context changed. Reopen Script Launch before editing profiles."));

    internal sealed record ScriptLaunchTarget(string Title, string Runspace, ScriptLaunchOptions? Previous,
        ScriptLaunchProfileAccess? Profiles, Func<ScriptLaunchOptions, bool, Task<bool>> Launch);

    internal sealed record ScriptLaunchProfileAccess(Func<CancellationToken, Task<ScriptLaunchProfileSet>> Load,
        Func<ScriptLaunchProfileSet, CancellationToken, Task<ScriptLaunchProfileSet>> Save);
}
