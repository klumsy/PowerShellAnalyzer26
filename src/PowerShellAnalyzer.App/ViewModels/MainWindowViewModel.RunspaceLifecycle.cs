using Avalonia.Threading;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private bool _runspaceListChanging;

    private bool CanChangeRunspaceList => !_isDisposing && !_runspaceListChanging && _activeExplorerRelocation is null;

    public bool CanRenameSelectedRunspace => SelectedRunspace is { } runspace && CanRenameRunspace(runspace);
    public bool CanCloseSelectedRunspace => SelectedRunspace is { } runspace && CanRemoveRunspace(runspace, reset: false);
    public bool CanResetSelectedRunspace => SelectedRunspace is { } runspace && CanRemoveRunspace(runspace, reset: true);

    internal bool CanRenameRunspace(RunspaceTabViewModel runspace) => CanChangeRunspaceList && !runspace.IsRetired && Runspaces.Contains(runspace);

    internal bool CanRemoveRunspace(RunspaceTabViewModel runspace, bool reset) => CanChangeRunspaceList &&
        CanCommitRunspaceRemoval(runspace, reset);

    private bool CanCommitRunspaceRemoval(RunspaceTabViewModel runspace, bool reset) => !_isDisposing &&
        !_documentFileOperationInProgress && _activeExplorerRelocation is null && !runspace.IsRetired && !runspace.IsBusy && !runspace.IsStartingProfile &&
        !runspace.IsDebuggerStopped && !runspace.IsUpdatingReloadedBreakpoints && (reset || Runspaces.Count > 1) && Runspaces.Contains(runspace);

    internal string? GetRunspaceNameError(RunspaceTabViewModel runspace, string name)
    {
        name = name.Trim();
        if (name.Length is < 1 or > 40 || name is "." or ".." || name.Any(static ch => char.IsControl(ch) || "<>:\"/\\|?*".Contains(ch)))
            return "Enter a name of 1 to 40 characters without path punctuation.";
        return Runspaces.Any(tab => !ReferenceEquals(tab, runspace) && string.Equals(tab.Name, name, StringComparison.OrdinalIgnoreCase))
            ? "Another runspace already uses that name." : null;
    }

    internal bool TryRenameRunspace(RunspaceTabViewModel runspace, string name)
    {
        if (!CanRenameRunspace(runspace) || GetRunspaceNameError(runspace, name) is not null) return false;
        runspace.Rename(name.Trim());
        StatusText = $"Renamed runspace to {runspace.Name}.";
        return true;
    }

    private async Task NewRunspaceAsync()
    {
        var name = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!CanChangeRunspaceList) return null;
            StartRunspaceListChange();
            var number = 1;
            while (Runspaces.Any(tab => string.Equals(tab.WorkspaceSlot, $"runspace{number}", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(tab.Name, $"runspace{number}", StringComparison.OrdinalIgnoreCase))) number++;
            return $"runspace{number}";
        });
        if (name is null) return;

        RunspaceTabViewModel? unowned = null;
        var ownsListChange = true;
        try
        {
            var (runspace, restored) = await PrepareRunspaceAsync(name, name).ConfigureAwait(false);
            unowned = runspace;
            if (!await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_isDisposing) return false;
                InitializeRunspaceProjection(runspace, restored);
                Runspaces.Add(runspace);
                TrackRunspaceWatchWorkspace(runspace);
                SelectedRunspace = runspace;
                EndRunspaceListChange();
                ownsListChange = false;
                return true;
            })) return;

            unowned = null;
            await InitializePublishedRunspaceAsync(runspace).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                if (unowned is not null) await _sessionManager.CloseSessionAsync(unowned.Session).ConfigureAwait(false);
            }
            finally
            {
                if (ownsListChange) await Dispatcher.UIThread.InvokeAsync(EndRunspaceListChange);
            }
        }
    }

    internal async Task<bool> RemoveRunspaceAsync(RunspaceTabViewModel runspace, bool reset, long reviewedExecution, long reviewedDraft)
    {
        if (!CanRemoveRunspace(runspace, reset) || !MatchesReview()) return false;
        StartRunspaceListChange();
        var breakpointRevision = _breakpointWriteRevision;
        var savedDrafts = (_openBreakpointSlots.GetValueOrDefault(runspace.WorkspaceSlot)?.Values.AsEnumerable() ?? [])
            .Concat((_unopenedBreakpointSlots.GetValueOrDefault(runspace.WorkspaceSlot) ?? []).Select(saved => new BreakpointWorkspaceDraft(saved, null)))
            .ToArray();
        RunspaceTabViewModel? unowned = null;
        try
        {
            var definitions = await Task.Run(() => MaterializeBreakpointDrafts(savedDrafts)).ConfigureAwait(false);
            BreakpointWorkspaceRestore? restored = null;
            if (reset)
                (unowned, restored) = await PrepareRunspaceAsync(runspace.Name, runspace.WorkspaceSlot, definitions).ConfigureAwait(false);

            var replacement = unowned;
            if (!await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!CanCommitRunspaceRemoval(runspace, reset) || !MatchesReview() || breakpointRevision != _breakpointWriteRevision) return false;

                var index = Runspaces.IndexOf(runspace);
                var wasSelected = ReferenceEquals(SelectedRunspace, runspace);
                _openBreakpointSlots.Remove(runspace.WorkspaceSlot);
                _unopenedBreakpointSlots.Remove(runspace.WorkspaceSlot);
                if (replacement is not null)
                {
                    replacement.ConsoleDisplaySettings = runspace.ConsoleDisplaySettings;
                    InitializeRunspaceProjection(replacement, restored!);
                    Runspaces.Insert(index, replacement);
                    TrackRunspaceWatchWorkspace(replacement);
                }
                else if (definitions.Count > 0)
                    _unopenedBreakpointSlots[runspace.WorkspaceSlot] = definitions;

                if (wasSelected)
                    SelectedRunspace = replacement ?? Runspaces[index + 1 < Runspaces.Count ? index + 1 : index - 1];
                RetireRunspaceUi(runspace);
                Runspaces.Remove(runspace);
                StopTrackingRunspaceWatches(runspace, explicitlyClosed: replacement is null);
                QueueBreakpointWorkspaceWrite();
                if (replacement is null) StatusText = $"Closed {runspace.Name}.";
                return true;
            })) return false;

            unowned = null;
            await _sessionManager.CloseSessionAsync(runspace.Session).ConfigureAwait(false);
            if (replacement is not null)
            {
                var hasStartup = replacement.IsStartingProfile || replacement.StartupProfileWarning is not null;
                await InitializePublishedRunspaceAsync(replacement).ConfigureAwait(false);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (!hasStartup && ReferenceEquals(SelectedRunspace, replacement) && replacement.LatestExecutionRequestId == 0)
                        StatusText = $"Reset {replacement.Name}.";
                });
            }
            return true;
        }
        finally
        {
            try
            {
                if (unowned is not null) await _sessionManager.CloseSessionAsync(unowned.Session).ConfigureAwait(false);
            }
            finally { await Dispatcher.UIThread.InvokeAsync(EndRunspaceListChange); }
        }

        bool MatchesReview() => runspace.LatestExecutionRequestId == reviewedExecution && runspace.CommandTextRevision == reviewedDraft;
    }

    private async Task<(RunspaceTabViewModel Tab, BreakpointWorkspaceRestore Restored)> PrepareRunspaceAsync(string name, string slot,
        IReadOnlyList<SavedWorkspaceBreakpoint>? definitions = null)
    {
        var (profile, warning) = await ReadRunspaceStartupAsync().ConfigureAwait(false);
        IPowerShellSession session;
        try { session = await _sessionManager.CreateSessionAsync(slot).ConfigureAwait(false); }
        catch (Exception error) when (error is not OperationCanceledException && !_isDisposing)
        {
            throw new RunspaceStartupException(error);
        }
        try
        {
            var restored = await RestoreBreakpointWorkspaceSlotAsync(slot, session, definitions).ConfigureAwait(false);
            return (new(name, session, slot)
            {
                PendingStartupProfile = profile is { Enabled: true } ? profile.ScriptText : null,
                StartupProfileWarning = warning
            }, restored);
        }
        catch
        {
            await _sessionManager.CloseSessionAsync(session).ConfigureAwait(false);
            throw;
        }
    }

    private void RetireRunspaceUi(RunspaceTabViewModel runspace)
    {
        if (runspace.IsRetired) return;
        runspace.IsRetired = true;
        runspace.ClearOutputHistory();
        runspace.HelpRequest?.Cancel();
        runspace.HelpBrowser.Request?.Cancel();
        RetireDocumentPreviews(runspace);
        CancelInspectorInspection(runspace);
        CancelRichOutputTimer(runspace);
        RetireResultHistory(runspace);
        runspace.FinishPendingDebuggerCommand();
        runspace.RestartableDebugDelivery?.Completion.TrySetResult(false);
        CancelProviderPropertiesRequest(runspace);
        runspace.CancelProviderAddress();
    }

    private void StartRunspaceListChange()
    {
        _runspaceListChanging = true;
        UpdateRunspaceActionStates();
    }

    private void EndRunspaceListChange()
    {
        _runspaceListChanging = false;
        UpdateCommandStates();
    }

    private void UpdateRunspaceActionStates()
    {
        NewRunspaceCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanRenameSelectedRunspace));
        OnPropertyChanged(nameof(CanCloseSelectedRunspace));
        OnPropertyChanged(nameof(CanResetSelectedRunspace));
        var closeAllowed = CanChangeRunspaceList && !_documentFileOperationInProgress && Runspaces.Count > 1;
        foreach (var runspace in Runspaces)
            runspace.CanCloseTab = closeAllowed && !runspace.IsBusy && !runspace.IsStartingProfile && !runspace.IsDebuggerStopped &&
                !runspace.IsUpdatingReloadedBreakpoints && !runspace.IsRetired;
    }
}
