using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal InspectorStoredEdit? FindInspectorStoredUndo(RunspaceTabViewModel runspace, PropertyEntryViewModel entry) =>
        runspace.InspectorStoredUndo is { } pending && pending.Edit.PropertyName == entry.Name &&
        IsStoredUndoTargetCurrent(runspace, pending.Target) && runspace.InspectionRequest is null &&
        entry is { IsEditable: true, IsEditing: false, IsCommitting: false } && runspace.InspectorEntries.Contains(entry)
            ? pending.Edit : null;

    internal async Task<bool> UndoInspectorStoredEditAsync(RunspaceTabViewModel runspace, PropertyEntryViewModel entry, InspectorStoredEdit edit)
    {
        if (!ReferenceEquals(FindInspectorStoredUndo(runspace, entry), edit) || runspace.InspectorStoredUndo is not { } pending)
            return false;

        var history = runspace.ResultHistory;
        var token = history.Token;
        runspace.InspectorStoredUndo = null;
        try
        {
            await runspace.Session.UndoCapturedInspectorNoteAsync(edit, token);
            if (_isDisposing || runspace.IsRetired || token.IsCancellationRequested || !ReferenceEquals(history, runspace.ResultHistory))
                return false;
            if (!IsStoredUndoTargetCurrent(runspace, pending.Target))
            {
                InvalidateOutputData(runspace);
                return false;
            }

            var before = runspace.InspectorSessionSnapshot;
            var readback = UpdateInspectorFromTargetAsync(runspace, force: true, evaluateDeferred: false, committingEntry: entry,
                cancellationToken: token);
            InvalidateOutputData(runspace);
            await readback;
            if (!IsStoredUndoTargetCurrent(runspace, pending.Target) || ReferenceEquals(runspace.InspectorSessionSnapshot, before))
                return false;
            runspace.InspectionStatus = $"Restored {entry.Name}.";
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return false;
        }
        catch (InvalidOperationException error)
        {
            if (IsStoredUndoTargetCurrent(runspace, pending.Target)) runspace.InspectionStatus = error.Message;
            return false;
        }
    }

    private bool IsStoredUndoTargetCurrent(RunspaceTabViewModel runspace, InspectorTargetViewModel target) =>
        !_isDisposing && !runspace.IsRetired && ReferenceEquals(SelectedRunspace, runspace) &&
        !runspace.IsBusy && !runspace.IsDebuggerStopped && !runspace.IsWatchResumePending && !runspace.InspectorEvaluatesDeferred &&
        runspace.InspectorSessionSnapshot is { IsPreview: false } &&
        ReferenceEquals(runspace.InspectedTarget, target) && ReferenceEquals(runspace.SelectedInspectorTarget, target) &&
        CanInspectTargetLive(runspace, target);
}
