using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly IOwnedScriptDebugLauncher _ownedScriptDebugLauncher;
    private OwnedScriptDebuggerViewModel? _ownedScriptDebugger;

    public OwnedScriptDebuggerViewModel? OwnedScriptDebugger
    {
        get => _ownedScriptDebugger;
        private set => SetProperty(ref _ownedScriptDebugger, value);
    }

    internal bool IsOwnedDebuggerCleanupPending => OwnedScriptDebugger is { IsCleanupPending: true };

    internal Task StopOwnedScriptDebuggerAsync() => OwnedScriptDebugger is { } debugger
        ? StopOwnedScriptDebuggerAsync(debugger)
        : Task.CompletedTask;

    private static async Task StopOwnedScriptDebuggerAsync(OwnedScriptDebuggerViewModel debugger)
    {
        try
        {
            await debugger.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceError("Owned script debugger shutdown: {0}", error);
        }
    }

    internal OwnedScriptDebuggerViewModel? PrepareOwnedScriptDebugger()
    {
        if (_isDisposing)
        {
            return null;
        }

        var previous = OwnedScriptDebugger;
        if (previous is { CanReplace: false })
        {
            return previous;
        }

        if (SelectedDocument is not { IsDirty: false, SourcePath: { } path } document ||
            !Path.IsPathFullyQualified(path) ||
            !string.Equals(Path.GetExtension(path), ".ps1", StringComparison.OrdinalIgnoreCase) ||
            (OperatingSystem.IsWindows() && path.StartsWith(@"\\", StringComparison.Ordinal)) ||
            !string.Equals(document.Text, document.LastSavedText, StringComparison.Ordinal))
        {
            StatusText = "Open a clean, saved local .ps1 file to start the Owned Script Debugger.";
            return null;
        }

        var revision = document.TextRevision;
        var savedText = document.LastSavedText;
        var owner = SelectedRunspace;
        if (previous is not null)
        {
            _ = StopOwnedScriptDebuggerAsync(previous);
        }
        return OwnedScriptDebugger = new OwnedScriptDebuggerViewModel(
            _ownedScriptDebugLauncher, path, savedText, CanLaunchSource, CaptureBreakpointsAsync);

        bool CanLaunchSource() => !_isDisposing && ReferenceEquals(SelectedDocument, document) && Documents.Contains(document) &&
            !document.IsDirty && document.SourcePath == path && document.TextRevision == revision &&
            string.Equals(document.LastSavedText, savedText, StringComparison.Ordinal);

        bool CanCaptureOwner() => owner is { IsBusy: false, IsUpdatingReloadedBreakpoints: false, IsDebuggerStopped: false } &&
            ReferenceEquals(SelectedRunspace, owner) && Runspaces.Contains(owner) && !ToggleBreakpointCommand.IsRunning &&
            !_documentFileOperationInProgress;

        async Task<IReadOnlyList<OwnedScriptBreakpoint>?> CaptureBreakpointsAsync(CancellationToken token)
        {
            if (owner is null || !CanCaptureOwner() || owner.Session.CaptureBreakpointEditContext(null) is not { } context)
            {
                return null;
            }

            var hash = SavedSourceBreakpointWitness.Hash(savedText);
            var witnesses = owner.SourceBreakpointAnchors.Where(entry => ReferenceEquals(entry.Value.Document, document) &&
                    entry.Value.Witness is { } witness && witness.Line == entry.Value.Anchor.Line &&
                    witness.TextHash == hash && PathsEqual(witness.Path, path))
                .ToDictionary(entry => entry.Key, entry => entry.Value.Witness!.Line);
            var snapshot = await owner.Session.TryCaptureIdleBreakpointSnapshotAsync(context, token);
            if (snapshot is null || !CanLaunchSource() || !CanCaptureOwner())
            {
                return null;
            }

            return snapshot.Where(point => point.Kind == BreakpointKind.Line && PathsEqual(point.Path, path))
                .GroupBy(point => point.Line).Where(group => group.Count() == 1).Select(group => group.Single())
                .Where(point => point is { IsWorkspaceOwned: true, Enabled: true, IsMuted: false, IsBindingSuppressed: false,
                    Column: 0, HasCustomAction: false, Condition: null, Tracepoint: null } &&
                    point.HitFilter is not { IsValid: false } &&
                    witnesses.TryGetValue(point.Id, out var line) && point.Line == line)
                .OrderBy(point => point.Line).Select(point => new OwnedScriptBreakpoint(point.Line, point.HitFilter)).ToArray();
        }
    }
}
