using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly ISavedCommandHistoryStore _savedCommandHistoryStore;
    private SavedCommandHistory _savedHistory = SavedCommandHistory.Disabled;
    private SavedCommandHistory? _pendingSavedHistory;
    private Task _savedHistoryWrite = Task.CompletedTask;
    private Task<bool> _savedHistorySettingsWrite = Task.FromResult(true);
    private bool _savedHistoryReady;
    private bool _changingSavedHistory;
    private long _savedHistoryPolicyRevision;

    public bool CanManageSavedCommandHistory => !_isDisposing && OwnsWorkspaceSession && _savedHistoryReady && !_changingSavedHistory;
    internal SavedCommandHistory SavedHistory => _savedHistory;

    private async Task RestoreSavedCommandHistoryAsync()
    {
        SavedCommandHistory archive;
        try { archive = await _savedCommandHistoryStore.LoadAsync(_artifactRoot).ConfigureAwait(false); }
        catch (Exception error) when (IsWorkspaceSessionError(error) || error is NotSupportedException)
        {
            archive = SavedCommandHistory.Disabled;
        }
        await _uiDispatcher.InvokeAsync(() =>
        {
            if (_isDisposing) return;
            _savedHistory = archive;
            _savedHistoryReady = true;
            OnPropertyChanged(nameof(CanManageSavedCommandHistory));
        });
    }

    private long? CaptureSavedHistoryPolicy() => CanManageSavedCommandHistory && _savedHistory.Enabled ? _savedHistoryPolicyRevision : null;

    private void SaveSubmittedCommand(RunspaceTabViewModel runspace, string text, long policy)
    {
        if (!CanManageSavedCommandHistory || policy != _savedHistoryPolicyRevision) return;
        var next = _savedHistory.Record(text, runspace.Name);
        if (ReferenceEquals(next, _savedHistory)) return;
        _savedHistory = next;
        _pendingSavedHistory = next;
        if (_savedHistoryWrite.IsCompleted) _savedHistoryWrite = WriteSavedHistoryAsync();
    }

    private async Task WriteSavedHistoryAsync()
    {
        while (_pendingSavedHistory is { } archive)
        {
            _pendingSavedHistory = null;
            try { await _savedCommandHistoryStore.SaveAsync(_artifactRoot, archive); }
            catch (Exception error) when (IsWorkspaceSessionError(error) || error is NotSupportedException)
            {
                if (!_isDisposing && !_changingSavedHistory && ReferenceEquals(_savedHistory, archive))
                    StatusText = "Could not write saved command history. Commands still work in this runspace.";
            }
        }
    }

    internal Task<bool> UpdateSavedHistorySettingsAsync(bool enabled, bool clear)
    {
        if (!CanManageSavedCommandHistory) return Task.FromResult(false);
        _changingSavedHistory = true;
        _savedHistoryPolicyRevision++;
        if (clear || !enabled) _pendingSavedHistory = null;
        OnPropertyChanged(nameof(CanManageSavedCommandHistory));
        return _savedHistorySettingsWrite = UpdateAsync();

        async Task<bool> UpdateAsync()
        {
            try
            {
                await _savedHistoryWrite;
                if (_isDisposing) return false;
                var commands = enabled && !clear ? _savedHistory.Commands : [];
                var archive = new SavedCommandHistory(enabled, commands);
                await _savedCommandHistoryStore.SaveAsync(_artifactRoot, archive);
                _savedHistory = archive;
                if (!_isDisposing)
                    StatusText = !enabled ? "Saved command history is off and its saved entries were cleared."
                        : clear ? "Saved commands cleared. New Console commands can still be saved."
                        : "Saving future Console commands to your local profile.";
                return true;
            }
            catch (Exception error) when (IsWorkspaceSessionError(error) || error is NotSupportedException)
            {
                if (!_isDisposing) StatusText = "Could not change saved command history. The previous setting was kept.";
                return false;
            }
            finally
            {
                _changingSavedHistory = false;
                OnPropertyChanged(nameof(CanManageSavedCommandHistory));
            }
        }
    }

    internal bool TryRecallSavedCommand(RunspaceTabViewModel runspace, SavedReplCommand command)
    {
        if (_isDisposing || _changingSavedHistory || !ReferenceEquals(runspace, SelectedRunspace) ||
            runspace is not { IsRetired: false, IsBusy: false, IsDebuggerStopped: false, IsStartingProfile: false } ||
            !_savedHistory.Commands.Any(entry => ReferenceEquals(entry, command))) return false;
        runspace.RecallSavedCommand(command);
        return true;
    }
}
