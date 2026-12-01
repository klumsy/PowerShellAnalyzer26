using System.ComponentModel;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal async Task VerifyPrivateBreakpointSourceAsync(RunspaceTabViewModel runspace, BreakpointViewModel row,
        Func<bool> isStillSelected, CancellationToken cancellationToken = default)
    {
        if (!HasCurrentTarget() || !row.CanVerifyPrivateSource)
        {
            return;
        }
        if (runspace.IsBusy || runspace.IsDebuggerStopped || runspace.IsUpdatingReloadedBreakpoints ||
            _documentFileOperationInProgress || ToggleBreakpointCommand.IsRunning ||
            runspace.Session.CaptureBreakpointEditContext(null) is not { } context)
        {
            Report("Finish the current operation before verifying a breakpoint.");
            return;
        }
        if (SelectedDocument is not { IsDirty: false, SourcePath: { } path } document ||
            !IsPrivateSourcePath(path) || !PathsEqual(path, row.Path) || document.Text != document.LastSavedText)
        {
            Report("Open the breakpoint's clean, saved local script before verifying it.");
            return;
        }

        var line = row.Line;
        var text = document.Text;
        var revision = document.TextRevision;
        var expected = runspace.Session.GetBreakpointSnapshot().FirstOrDefault(IsNativeTarget);
        if (expected is null)
        {
            Report("The breakpoint is no longer bound to this line.");
            return;
        }

        var ownerChanged = false;
        PropertyChanged += RetireSource;
        try
        {
            var proof = await Task.Run(async () =>
            {
                var diskText = await _workspaceFileService.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
                return string.Equals(text, diskText, StringComparison.Ordinal) && SourceBreakpointAnchor.Create(text, line) is { } anchor
                    ? new TrackedSourceBreakpoint(document, anchor, new(path, SavedSourceBreakpointWitness.Hash(text), line))
                    : null;
            }, cancellationToken);

            if (!CanPublish())
            {
                Report("The target changed during verification. No breakpoint settings were changed.");
                return;
            }
            if (proof is null)
            {
                Report("Source does not match the bound line. Reopen or save the script before verifying it.");
                return;
            }

            var snapshot = await runspace.Session.TryCaptureIdleBreakpointSnapshotAsync(context, cancellationToken);
            if (!CanPublish() || snapshot?.Any(point => IsNativeTarget(point) && SameOwnedBreakpointPlan(expected, point)) != true ||
                !Equals(context, runspace.Session.CaptureBreakpointEditContext(null)))
            {
                Report("The breakpoint or runspace changed during verification. Try again while idle.");
                return;
            }

            runspace.SourceBreakpointAnchors[row.Id] = proof;
            RefreshBreakpointDisplay(runspace);
            Report($"Verified {row.FileName}:{line} for private debugging. Breakpoint settings are unchanged.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            Report($"Could not verify the saved breakpoint: {error.Message}");
        }
        finally
        {
            PropertyChanged -= RetireSource;
        }

        bool HasCurrentTarget() => !_isDisposing && !cancellationToken.IsCancellationRequested &&
            isStillSelected() && ReferenceEquals(SelectedRunspace, runspace) && Runspaces.Contains(runspace) &&
            runspace.Breakpoints.Contains(row);

        bool CanPublish() => HasCurrentTarget() && !ownerChanged && !runspace.IsBusy && !runspace.IsDebuggerStopped &&
            !runspace.IsUpdatingReloadedBreakpoints && !_documentFileOperationInProgress && !ToggleBreakpointCommand.IsRunning &&
            ReferenceEquals(SelectedDocument, document) && document.TextRevision == revision &&
            !document.IsDirty && PathsEqual(document.SourcePath, path) && row.CanVerifyPrivateSource &&
            row.Line == line && PathsEqual(row.Path, path);

        bool IsNativeTarget(BreakpointInfo point) =>
            point.Id == row.Id && point is { Kind: BreakpointKind.Line, Column: 0, IsWorkspaceOwned: true,
                IsBindingSuppressed: false, HasCustomAction: false } &&
            point.Line == line && PathsEqual(point.Path, path);

        void RetireSource(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName is nameof(SelectedDocument) or nameof(SelectedRunspace))
            {
                ownerChanged = true;
            }
        }

        void Report(string message)
        {
            if (HasCurrentTarget())
            {
                runspace.StatusText = StatusText = message;
            }
        }
    }

    private static bool IsPrivateSourcePath(string path) =>
        Path.IsPathFullyQualified(path) && string.Equals(Path.GetExtension(path), ".ps1", StringComparison.OrdinalIgnoreCase) &&
        (!OperatingSystem.IsWindows() || !path.StartsWith(@"\\", StringComparison.Ordinal));
}
