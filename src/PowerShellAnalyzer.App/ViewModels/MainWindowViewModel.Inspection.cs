using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

internal enum InspectorSelectionOrigin { None, Sheet, Tree }

public sealed partial class MainWindowViewModel
{
    internal static bool ActivateInspectorInlineRow(RunspaceTabViewModel runspace, InspectorInlineRowViewModel row)
    {
        if (row.Node.CapturedPath is not { } path || !ReferenceEquals(runspace.FindInlineSheetRow(path), row)) return false;

        runspace.IsUpdatingInspectorSelection = true;
        try
        {
            CancelSelectedInspectorRead(runspace);
            runspace.SetInlineSelectionPath(path);
            runspace.SelectedInspectorEntry = null;
            runspace.SelectedPropertyNode = row.Node;
            ActivateInspectorTreeSelection(runspace);
        }
        finally { runspace.IsUpdatingInspectorSelection = false; }
        return true;
    }

    internal static void ClearInspectorTreeSelection(RunspaceTabViewModel runspace)
    {
        if (runspace.InspectorSelectionSource != InspectorSelectionOrigin.Sheet)
        {
            runspace.SelectedPropertyNode = null;
            return;
        }

        // Dismissing the mirrored tree highlight does not deselect the active sheet row.
        runspace.IsUpdatingInspectorSelection = true;
        try
        {
            runspace.SelectedPropertyNode = null;
        }
        finally
        {
            runspace.IsUpdatingInspectorSelection = false;
        }
    }

    internal void ReadLiveInspectorProperties()
    {
        if (SelectedRunspace is { HasDeferredInspectorReads: true, InspectionRequest: null,
                InspectedTarget: { } target } runspace && CanInspectTargetLive(runspace, target))
        {
            UpdateInspectorFromTarget(runspace, force: true, evaluateDeferred: true);
        }
    }

    internal async Task<bool> ReadSelectedInspectorPropertyAsync()
    {
        if (_isDisposing || SelectedRunspace is not { InspectionRequest: null, IsWatchResumePending: false,
                InspectedTarget: { } target, CurrentInspectorSnapshot: { IsPreview: false } snapshot,
                ActiveInspectorEntry: { CanReadLive: true } entry } runspace ||
            !ReferenceEquals(runspace.SelectedInspectorTarget, target) || !CanInspectTargetLive(runspace, target) ||
            !runspace.InspectorEntries.Contains(entry))
        {
            return false;
        }

        var stop = runspace.CurrentDebuggerStop;
        var frame = GetSelectedDebuggerFrameIndex(runspace);
        using var request = new CancellationTokenSource();
        runspace.IsReadingInspectorProperty = true;
        runspace.InspectionRequest = request;
        runspace.InspectionStatus = $"Reading {entry.Name}...";
        if (stop is not null)
        {
            runspace.InvalidateDebuggerCommandContext();
        }

        ObjectInspectionSnapshot? updated = null;
        string? failure = null;
        try
        {
            updated = await runspace.Session.ReadInspectorPropertyAsync(target.RawValue, snapshot, entry.Name, stop, frame, request.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            failure = error.Message;
        }

        var applied = false;
        await _uiDispatcher.InvokeAsync(() =>
        {
            if (!ReferenceEquals(runspace.InspectionRequest, request))
            {
                return;
            }

            runspace.InspectionRequest = null;
            runspace.IsReadingInspectorProperty = false;
            if (_isDisposing || request.IsCancellationRequested)
            {
                return;
            }

            runspace.InspectionStatus = RunspaceTabViewModel.DeferredInspectionStatus;
            if (!ReferenceEquals(SelectedRunspace, runspace) || !ReferenceEquals(runspace.CurrentDebuggerStop, stop) ||
                GetSelectedDebuggerFrameIndex(runspace) != frame || runspace.IsWatchResumePending ||
                !ReferenceEquals(runspace.SelectedInspectorTarget, target) || !CanInspectTargetLive(runspace, target) ||
                !ReferenceEquals(runspace.CurrentInspectorSnapshot, snapshot) || !ReferenceEquals(runspace.ActiveInspectorEntry, entry))
            {
                return;
            }

            if (updated is null)
            {
                runspace.InspectionStatus = $"Could not read {entry.Name}: {failure ?? "property or scope changed."}";
                return;
            }

            runspace.InspectionStatus = updated.HasDeferredReads ? RunspaceTabViewModel.DeferredInspectionStatus : string.Empty;
            ApplyInspectorSnapshot(runspace, updated, CaptureInspectorSelection(runspace));
            applied = true;
        });
        return applied;
    }

    private static void CancelSelectedInspectorRead(RunspaceTabViewModel runspace)
    {
        if (runspace.IsReadingInspectorProperty)
        {
            CancelInspectorInspection(runspace);
            runspace.InspectionStatus = RunspaceTabViewModel.DeferredInspectionStatus;
        }
    }

    private static bool CanInspectTargetLive(RunspaceTabViewModel runspace, InspectorTargetViewModel target) =>
        target.DebuggerScope is { } scope
            ? scope.IsLocal && runspace.CurrentDebuggerStop is { IsAttachedRunspace: false } stop && ReferenceEquals(stop, scope.Stop) &&
              scope.FrameIndex == stop.ActiveFrameIndex && runspace.SelectedCallStackFrame is { FrameInfo.HasVerifiedLocalScope: true } selected &&
              selected.Index == stop.ActiveFrameIndex
            : !runspace.IsBusy && !runspace.IsDebuggerStopped && runspace.CurrentDebuggerStop is null;

    private void UpdateInspectorFromTarget(RunspaceTabViewModel runspace,
        bool force = false, bool evaluateDeferred = false) =>
        _ = UpdateInspectorFromTargetAsync(runspace, force, evaluateDeferred);

    private Task UpdateInspectorFromTargetAsync(RunspaceTabViewModel runspace, bool force, bool evaluateDeferred,
        PropertyEntryViewModel? committingEntry = null, CancellationToken cancellationToken = default)
    {
        if (_isDisposing || runspace.IsWatchResumePending)
        {
            return Task.CompletedTask;
        }

        if (runspace.SelectedInspectorTarget is not { } target)
        {
            InvalidateInspectorSnapshot(runspace);
            return Task.CompletedTask;
        }

        if (target.DebuggerScope is { } scope
            ? !ReferenceEquals(scope.Stop, runspace.CurrentDebuggerStop) || !runspace.DebuggerInspectorTargets.Contains(target)
            : !ReferenceEquals(runspace.FindInspectorTarget(target.RawValue), target))
        {
            runspace.SelectedInspectorTarget = null;
            return Task.CompletedTask;
        }

        var sameTarget = ReferenceEquals(runspace.InspectedTarget, target);
        if (!force && sameTarget && (runspace.InspectionRequest is not null || runspace.CurrentInspectorSnapshot is not null))
        {
            return Task.CompletedTask;
        }

        var value = target.RawValue;
        var returnPages = runspace.ReturningToInspectorParent is { } returning && ReferenceEquals(returning.Target, target)
            ? returning.Pages : null;
        CancelInspectorInspection(runspace);
        if (!sameTarget)
        {
            runspace.InspectorEvaluatesDeferred = false;
            runspace.CurrentInspectorSnapshot = null;
            RefreshInspectorPresentation(runspace);
        }

        runspace.InspectedTarget = target;
        runspace.CurrentInspectorRawValue = value;
        ApplyInspectorSourceMetadata(runspace);
        runspace.InspectionStatus = "Reading properties...";
        var stopAtRequest = runspace.CurrentDebuggerStop;
        var frameAtRequest = GetSelectedDebuggerFrameIndex(runspace);
        var snapshotAtRequest = runspace.CurrentInspectorSnapshot;
        var resultHistoryAtRequest = committingEntry is not null && stopAtRequest is null ? runspace.ResultHistory : null;
        var previewOnly = !CanInspectTargetLive(runspace, target);
        var debuggerLocal = !previewOnly && stopAtRequest is not null && target.DebuggerScope is { IsLocal: true }
            ? runspace.DebuggerLocals.FirstOrDefault(local => local.Name == target.DetailText && ReferenceEquals(local.RawValue, value))?.VariableInfo
            : null;
        if (stopAtRequest is not null && evaluateDeferred && !previewOnly)
        {
            runspace.InvalidateDebuggerCommandContext();
        }
        var request = cancellationToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : new CancellationTokenSource();
        runspace.InspectionRequest = request;
        return InspectAsync();

        async Task InspectAsync()
        {
            var applied = false;
            try
            {
                var snapshot = await (debuggerLocal is not null && stopAtRequest is not null
                    ? runspace.Session.InspectDebuggerLocalAsync(stopAtRequest, frameAtRequest, debuggerLocal, request.Token, evaluateDeferred)
                    : runspace.Session.InspectObjectAsync(value, previewOnly, stopAtRequest, frameAtRequest,
                        request.Token, evaluateDeferred: evaluateDeferred && !previewOnly))
                    .ConfigureAwait(false);
                if (_isDisposing || request.IsCancellationRequested)
                {
                    return;
                }
                var displayed = snapshot is { IsPreview: false } && returnPages is not null
                    ? await Task.Run(() => returnPages.Restore(snapshot, request.Token), request.Token).ConfigureAwait(false)
                    : null;
                var confirmedEdit = resultHistoryAtRequest is not null && committingEntry is { Name: var name } &&
                    snapshot is { IsPreview: false }
                    ? snapshot.SummaryEntries.FirstOrDefault(entry => entry.Name == name &&
                        entry is { IsDirectNote: true, IsWritable: true, IsError: false, RawValue: not null })
                    : null;
                await _uiDispatcher.InvokeAsync(() =>
                {
                    if (!IsCurrent())
                    {
                        return;
                    }

                    runspace.InspectionStatus = snapshot switch
                    {
                        { IsPreview: true } when stopAtRequest is null => "Preview only while the pipeline is running.",
                        { IsPreview: true } when stopAtRequest.IsAttachedRunspace => "Read-only: attached runspace.",
                        { IsPreview: true } when target.DebuggerScope is null => "Read-only: captured output.",
                        { IsPreview: true } when !target.DebuggerScope.IsLocal || target.DebuggerScope.FrameIndex is null => "Read-only: captured debugger value.",
                        { IsPreview: true } when target.DebuggerScope.FrameIndex == frameAtRequest &&
                            frameAtRequest == stopAtRequest.ActiveFrameIndex => "Read-only: scope not confirmed.",
                        { IsPreview: true } => "Read-only: another frame.",
                        { HasDeferredReads: true } => RunspaceTabViewModel.DeferredInspectionStatus,
                        _ => string.Empty
                    };
                    if (snapshot is not null)
                    {
                        runspace.InspectorEvaluatesDeferred = !snapshot.IsPreview && evaluateDeferred;
                        // The user may select another property while live getters are running.
                        var selection = sameTarget && snapshotAtRequest is not null ? CaptureInspectorSelection(runspace) : null;
                        ApplyInspectorSnapshot(runspace, snapshot, selection, committingEntry, displaySnapshot: displayed);
                        if (confirmedEdit is not null && resultHistoryAtRequest is not null && !request.IsCancellationRequested &&
                            ReferenceEquals(runspace.InspectionRequest, request) && !runspace.IsWatchResumePending &&
                            ReferenceEquals(runspace.CurrentInspectorSnapshot, snapshot) &&
                            ReferenceEquals(runspace.InspectedTarget, target) &&
                            ReferenceEquals(runspace.SelectedInspectorTarget, target) && CanInspectTargetLive(runspace, target))
                        {
                            RefreshHierarchyAfterNoteEdit(runspace, resultHistoryAtRequest, target.RawValue, snapshotAtRequest, confirmedEdit,
                                snapshot.PassiveObjectIdentity, target);
                        }
                        applied = true;
                    }
                });
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
            }
            catch (Exception error)
            {
                if (!_isDisposing && !request.IsCancellationRequested)
                {
                    await _uiDispatcher.InvokeAsync(() =>
                    {
                        if (IsCurrent())
                        {
                            runspace.InspectionStatus = $"Could not read properties: {error.Message}";
                        }
                    });
                }
            }
            finally
            {
                // Shutdown still cancels the published request on the UI thread.
                // Unpublish it there before disposing the worker's source.
                try
                {
                    await _uiDispatcher.InvokeAsync(() =>
                    {
                        if (ReferenceEquals(runspace.InspectionRequest, request))
                        {
                            if (!_isDisposing && (request.IsCancellationRequested || committingEntry is not null && !applied && !IsCurrent()))
                            {
                                runspace.InspectionStatus = runspace.CurrentInspectorSnapshot is { HasDeferredReads: true }
                                    ? RunspaceTabViewModel.DeferredInspectionStatus : string.Empty;
                            }
                            runspace.InspectionRequest = null;
                        }
                    });
                }
                finally
                {
                    request.Dispose();
                }
            }
        }

        bool IsCurrent() => !_isDisposing && !request.IsCancellationRequested && !runspace.IsWatchResumePending &&
            ReferenceEquals(runspace.InspectionRequest, request) &&
            ReferenceEquals(runspace.CurrentDebuggerStop, stopAtRequest) &&
            ReferenceEquals(runspace.SelectedInspectorTarget, target) &&
            (stopAtRequest is null || GetSelectedDebuggerFrameIndex(runspace) == frameAtRequest) &&
            (committingEntry is null || ReferenceEquals(SelectedRunspace, runspace) &&
                CanInspectTargetLive(runspace, target) && ReferenceEquals(runspace.InspectedTarget, target) &&
                ReferenceEquals(runspace.CurrentInspectorRawValue, value) &&
                ReferenceEquals(runspace.CurrentInspectorSnapshot, snapshotAtRequest) && runspace.InspectorEntries.Contains(committingEntry));
    }

    private static InspectorSelection CaptureInspectorSelection(RunspaceTabViewModel runspace) =>
        new(runspace.InspectorSelectionSource, runspace.SelectedInspectorEntry?.CapturedPath,
            runspace.InspectorSelectionSource == InspectorSelectionOrigin.Tree ? runspace.SelectedPropertyNode?.CapturedPath : null);

    private sealed record InspectorSelection(InspectorSelectionOrigin Origin, string? SheetPath, string? TreePath);

    private void ApplyInspectorSnapshot(RunspaceTabViewModel runspace, ObjectInspectionSnapshot snapshot, InspectorSelection? selection,
        PropertyEntryViewModel? confirmedEdit = null, ObjectInspectionSnapshot? displaySnapshot = null)
    {
        runspace.InspectorSessionSnapshot = snapshot;
        runspace.CurrentInspectorSnapshot = displaySnapshot ?? snapshot;
        runspace.InspectorTypeName = snapshot.TypeName;
        runspace.InspectorPreviewText = snapshot.DetailsText;
        runspace.InspectorRawText = snapshot.RawText;
        RefreshInspectorPresentation(runspace, selection, confirmedEdit);
    }

    private static void CancelInspectorInspection(RunspaceTabViewModel runspace)
    {
        var previous = runspace.InspectionRequest;
        runspace.InspectionRequest = null;
        runspace.IsReadingInspectorProperty = false;
        previous?.Cancel();
        runspace.InspectionStatus = string.Empty;
    }

    private void InvalidateInspectorSnapshot(RunspaceTabViewModel runspace)
    {
        runspace.SetInspectorSelectionLock(false);
        CancelInspectorInspection(runspace);
        runspace.InspectedTarget = null;
        runspace.CurrentInspectorRawValue = null;
        runspace.CurrentInspectorSnapshot = null;
        runspace.InspectorEvaluatesDeferred = false;
        RefreshInspectorPresentation(runspace);
    }

    private void RetireDebuggerInspectorTargets(RunspaceTabViewModel runspace)
    {
        var retired = runspace.DebuggerInspectorTargets
            .Where(target => !ReferenceEquals(target.DebuggerScope!.Stop, runspace.CurrentDebuggerStop)).ToArray();
        if (runspace.SelectedInspectorTarget is { } selected && retired.Contains(selected))
        {
            runspace.SelectedInspectorTarget = runspace.InspectorTargets.FirstOrDefault(target => target.DebuggerScope is null);
        }
        foreach (var target in retired)
        {
            runspace.InspectorTargets.Remove(target);
        }
    }

    private void RefreshLiveInspectorPreview(RunspaceTabViewModel runspace)
    {
        if (runspace.SelectedInspectorTarget is not null && runspace.CurrentInspectorSnapshot is not { IsPreview: false })
        {
            UpdateInspectorFromTarget(runspace, force: true);
        }
    }
}
