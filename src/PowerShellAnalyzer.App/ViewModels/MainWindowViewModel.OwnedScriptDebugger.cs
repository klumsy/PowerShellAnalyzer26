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
            !IsPrivateSourcePath(path) ||
            !string.Equals(document.Text, document.LastSavedText, StringComparison.Ordinal))
        {
            StatusText = "Open a clean, saved local .ps1 file to start the Owned Script Debugger.";
            return null;
        }

        document.KeepOpen();
        var revision = document.TextRevision;
        var savedText = document.LastSavedText;
        var owner = SelectedRunspace;
        if (previous is not null)
        {
            _ = StopOwnedScriptDebuggerAsync(previous);
        }
        var debugger = new OwnedScriptDebuggerViewModel(
            _ownedScriptDebugLauncher, path, savedText, CanLaunchSource, CaptureBreakpointsAsync, _commandTextEditService);
        debugger.LaunchProfiles = CreateScriptLaunchProfileAccess(path,
            () => ReferenceEquals(OwnedScriptDebugger, debugger) && debugger.CanLaunch && CanLaunchSource());
        TrackOwnedWatchWorkspace(debugger);
        return OwnedScriptDebugger = debugger;

        bool CanLaunchSource() => !_isDisposing && ReferenceEquals(SelectedDocument, document) && Documents.Contains(document) &&
            _activeExplorerRelocation?.Contains(path) != true &&
            _activeExplorerTrash?.Contains(path) != true && !document.CanSaveMissingDocument &&
            !document.IsDirty && document.SourcePath == path && document.TextRevision == revision &&
            string.Equals(document.LastSavedText, savedText, StringComparison.Ordinal);

        bool CanCaptureOwner() => owner is { IsBusy: false, IsUpdatingReloadedBreakpoints: false, IsDebuggerStopped: false } &&
            ReferenceEquals(SelectedRunspace, owner) && Runspaces.Contains(owner) && !ToggleBreakpointCommand.IsRunning &&
            !_documentFileOperationInProgress;

        async Task<OwnedScriptDebuggerViewModel.BreakpointCapture?> CaptureBreakpointsAsync(
            bool includeConditions, bool includeTracepoints, CancellationToken token)
        {
            if (owner is null || !CanCaptureOwner() || owner.Session.CaptureBreakpointEditContext(null) is not { } context)
            {
                return null;
            }

            var hash = SavedSourceBreakpointWitness.Hash(savedText);
            var captured = await ReadEligibleAsync(token);
            if (captured is null)
            {
                return null;
            }

            var plan = Array.AsReadOnly(captured.Select(point =>
                new OwnedScriptBreakpoint(point.Line, point.HitFilter, point.Condition, point.Tracepoint)
                {
                    Kind = point.Kind, Target = point.Target, Access = point.Access
                }).ToArray());
            return new(plan, async confirmToken => await ReadEligibleAsync(confirmToken) is { } current &&
                captured.Length == current.Length &&
                captured.Zip(current).All(pair => SameOwnedBreakpointPlan(pair.First, pair.Second)));

            async Task<BreakpointInfo[]?> ReadEligibleAsync(CancellationToken captureToken)
            {
                if (!CanLaunchSource() || !CanCaptureOwner())
                {
                    return null;
                }
                var snapshot = await owner.Session.TryCaptureIdleBreakpointSnapshotAsync(context, captureToken);
                if (snapshot is null || !CanLaunchSource() || !CanCaptureOwner())
                {
                    return null;
                }

                return snapshot.Where(point => PathsEqual(point.Path, path))
                    .GroupBy(point => (point.Kind, point.Line, point.Access, point.Target?.ToUpperInvariant(),
                        IsTracepoint: point.Tracepoint is not null)).Where(group => group.Count() == 1)
                    .Select(group => group.Single())
                    .Where(point => point is { IsWorkspaceOwned: true, Enabled: true, IsMuted: false, IsBindingSuppressed: false,
                        Column: 0, HasCustomAction: false } &&
                        (point.Tracepoint is null || includeTracepoints && point is { Condition: null, HitFilter: null }) &&
                        (includeConditions || point.Condition is null) &&
                        point.HitFilter is not { IsValid: false } && HasReviewedSource(point))
                    .OrderBy(point => point.Kind).ThenBy(point => point.Line).ThenBy(point => point.Tracepoint is not null)
                    .ThenBy(point => point.Id).Select(point => point with
                    {
                        HitCount = 0,
                        Tracepoint = point.Tracepoint is { } trace
                            ? trace with { Variables = Array.AsReadOnly(trace.Variables.ToArray()) }
                            : null
                    }).ToArray();
            }

            bool HasReviewedSource(BreakpointInfo point) => point.Kind switch
            {
                BreakpointKind.Line => owner.SourceBreakpointAnchors.TryGetValue(point.Id, out var tracked) &&
                    ReferenceEquals(tracked.Document, document) && tracked.Witness is { } witness &&
                    witness.Line == point.Line && tracked.Anchor.Line == point.Line && witness.TextHash == hash && PathsEqual(witness.Path, path),
                // Named targets bind to a native command or access, not a text anchor. The private
                // runtime still proves the exact frozen launch source at every admitted hit.
                BreakpointKind.Command => point is { Line: 0, Target.Length: > 0, Access: null, Tracepoint: null },
                BreakpointKind.Variable => point is { Line: 0, Target.Length: > 0, Access: not null, Tracepoint: null },
                _ => false
            };
        }
    }

    private static bool SameOwnedBreakpointPlan(BreakpointInfo first, BreakpointInfo second) =>
        (first with { Tracepoint = null }) == (second with { Tracepoint = null }) &&
        (first.Tracepoint is { } a && second.Tracepoint is { } b
            ? a.SameDefinition(b)
            : first.Tracepoint is null && second.Tracepoint is null);
}
