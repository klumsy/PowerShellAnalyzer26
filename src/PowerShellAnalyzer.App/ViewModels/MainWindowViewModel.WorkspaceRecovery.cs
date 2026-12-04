using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private static readonly TimeSpan RecoveryInterval = TimeSpan.FromMilliseconds(750);
    private readonly HashSet<DocumentTabViewModel> _recoveryDocuments = [];
    private DispatcherTimer? _recoveryTimer;
    private Task _workspaceRecoveryWrite = Task.CompletedTask;
    private Task _workspaceRecoveryPreferenceWrite = Task.CompletedTask;
    private bool _workspaceCrashRecoveryEnabled;
    private bool _workspaceRecoveryChanging;
    private bool _recoveryPending;
    private int _recoverySuspensions;
    private int _lastReportedOmittedDrafts;

    public IAsyncRelayCommand ToggleWorkspaceCrashRecoveryCommand { get; }
    public bool WorkspaceCrashRecoveryEnabled
    {
        get => _workspaceCrashRecoveryEnabled;
        private set => SetProperty(ref _workspaceCrashRecoveryEnabled, value);
    }

    internal bool IsWorkspaceRecoveryPreferencePending => _workspaceRecoveryChanging;

    private bool CanToggleCrashRecovery() => !_isDisposing && _workspaceSessionReady && OwnsWorkspaceSession &&
        !_workspaceRecoveryChanging && _recoverySuspensions == 0;

    private Task ToggleCrashRecoveryAsync()
    {
        if (!CanToggleCrashRecovery()) return Task.CompletedTask;
        _workspaceRecoveryChanging = true;
        ToggleWorkspaceCrashRecoveryCommand.NotifyCanExecuteChanged();
        return _workspaceRecoveryPreferenceWrite = ChangeCrashRecoveryAsync(!WorkspaceCrashRecoveryEnabled);
    }

    private async Task ChangeCrashRecoveryAsync(bool enabled)
    {
        try
        {
            using var pause = await PauseWorkspaceRecoveryAsync();
            if (_isDisposing) return;
            var snapshot = await WriteRecoveryCheckpointAsync(CaptureRecoveryState(), enabled);
            if (snapshot is null) return;
            WorkspaceCrashRecoveryEnabled = enabled;
            _lastReportedOmittedDrafts = snapshot.OmittedDrafts;
            StatusText = enabled
                ? $"Crash recovery enabled. Drafts are stored in this local profile.{Omissions(snapshot.OmittedDrafts)}"
                : "Crash recovery disabled. The automatic draft checkpoint was cleared.";
            if (!enabled) _recoveryPending = false;
        }
        catch (Exception error) when (IsWorkspaceSessionError(error))
        {
            StatusText = $"Could not change crash recovery: {error.Message}";
        }
        finally
        {
            _workspaceRecoveryChanging = false;
            OnPropertyChanged(nameof(WorkspaceCrashRecoveryEnabled));
            ToggleWorkspaceCrashRecoveryCommand.NotifyCanExecuteChanged();
            StartRecoveryTimer();
        }
    }

    private void TrackWorkspaceRecovery()
    {
        _recoveryTimer = new DispatcherTimer { Interval = RecoveryInterval };
        _recoveryTimer.Tick += CheckpointWorkspaceRecovery;
        Documents.CollectionChanged += OnRecoveryDocumentsChanged;
        PropertyChanged += OnRecoveryWorkspaceChanged;
        SyncRecoveryDocuments();
    }

    private void StopWorkspaceRecovery()
    {
        if (_recoveryTimer is not { } timer) return;
        _recoveryTimer = null;
        timer.Stop();
        timer.Tick -= CheckpointWorkspaceRecovery;
        Documents.CollectionChanged -= OnRecoveryDocumentsChanged;
        PropertyChanged -= OnRecoveryWorkspaceChanged;
        foreach (var document in _recoveryDocuments)
            document.PropertyChanged -= OnRecoveryDocumentChanged;
        _recoveryDocuments.Clear();
    }

    internal async Task<IDisposable> PauseWorkspaceRecoveryAsync()
    {
        _recoverySuspensions++;
        _recoveryTimer?.Stop();
        ToggleWorkspaceCrashRecoveryCommand.NotifyCanExecuteChanged();
        try
        {
            // Drain an already prepared autosave before publishing an accepted quit.
            await _workspaceRecoveryWrite;
            return new RecoveryPause(ResumeRecovery);
        }
        catch
        {
            ResumeRecovery();
            throw;
        }
    }

    private void ResumeRecovery()
    {
        _recoverySuspensions--;
        ToggleWorkspaceCrashRecoveryCommand.NotifyCanExecuteChanged();
        StartRecoveryTimer();
    }

    private void SyncRecoveryDocuments()
    {
        foreach (var document in _recoveryDocuments.Except(Documents).ToArray())
        {
            document.PropertyChanged -= OnRecoveryDocumentChanged;
            _recoveryDocuments.Remove(document);
        }
        foreach (var document in Documents)
        {
            if (_recoveryDocuments.Add(document)) document.PropertyChanged += OnRecoveryDocumentChanged;
        }
    }

    private void OnRecoveryDocumentsChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        SyncRecoveryDocuments();
        QueueRecoveryCheckpoint();
    }

    private void OnRecoveryWorkspaceChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(SelectedDocument) or nameof(WorkspaceFolderPath) or nameof(IsFileExplorerVisible) or nameof(SelectedFileExplorerItem))
            QueueRecoveryCheckpoint();
    }

    private void OnRecoveryDocumentChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(DocumentTabViewModel.Text) or nameof(DocumentTabViewModel.IsDirty) or nameof(DocumentTabViewModel.DiskBaseline) or
            nameof(DocumentTabViewModel.SourcePath) or nameof(DocumentTabViewModel.Title) or
            nameof(DocumentTabViewModel.CaretOffset) or nameof(DocumentTabViewModel.IsPreview) or nameof(DocumentTabViewModel.IsPinned) or
            nameof(DocumentTabViewModel.HasBookmarks) or nameof(DocumentTabViewModel.PrimaryOutlineViewState) or
            nameof(DocumentTabViewModel.SecondaryOutlineViewState))
            QueueRecoveryCheckpoint();
    }

    private void QueueRecoveryCheckpoint()
    {
        if (_isDisposing || (!WorkspaceCrashRecoveryEnabled && !_workspaceRecoveryChanging)) return;
        _recoveryPending = true;
        if (_workspaceRecoveryWrite.IsCompleted) StartRecoveryTimer();
    }

    private void StartRecoveryTimer()
    {
        // Schedule from the first edit, not the last. Continuous typing still gets checkpoints.
        if (!_isDisposing && !_workspaceRecoveryChanging && _recoverySuspensions == 0 && _recoveryPending &&
            WorkspaceCrashRecoveryEnabled && _recoveryTimer is { IsEnabled: false } timer)
            timer.Start();
    }

    private void CheckpointWorkspaceRecovery(object? sender, EventArgs args)
    {
        _recoveryTimer?.Stop();
        if (_isDisposing || !WorkspaceCrashRecoveryEnabled || !_recoveryPending || _workspaceRecoveryChanging ||
            _recoverySuspensions != 0 || !_workspaceRecoveryWrite.IsCompleted)
            return;

        _recoveryPending = false;
        _workspaceRecoveryWrite = SaveAutomaticRecoveryAsync(CaptureRecoveryState());
    }

    private async Task SaveAutomaticRecoveryAsync(RecoveryState captured)
    {
        try
        {
            if (await WriteRecoveryCheckpointAsync(captured, enabled: true) is { } snapshot &&
                snapshot.OmittedDrafts != _lastReportedOmittedDrafts)
            {
                _lastReportedOmittedDrafts = snapshot.OmittedDrafts;
                if (snapshot.OmittedDrafts > 0)
                    StatusText = $"Crash recovery checkpoint saved.{Omissions(snapshot.OmittedDrafts)}";
            }
        }
        catch (Exception error) when (IsWorkspaceSessionError(error))
        {
            if (!_isDisposing) StatusText = $"Crash recovery checkpoint failed: {error.Message}";
        }
        finally
        {
            StartRecoveryTimer();
        }
    }

    private async Task<WorkspaceSession?> WriteRecoveryCheckpointAsync(RecoveryState captured, bool enabled)
    {
        var snapshot = await Task.Run(() => BuildRecoverySession(captured, enabled));
        using var checkpoint = await _workspaceSessionStore.PrepareAsync(_artifactRoot, snapshot, CancellationToken.None);
        if (_isDisposing) return null;
        checkpoint.Commit();
        return snapshot;
    }

    private async Task<bool> ApplyRecoveryProtectedDiscardAsync(DocumentTabViewModel document, bool removeTab,
        Func<bool> isCurrent, Action apply)
    {
        try
        {
            if (_workspaceRecoveryChanging) await _workspaceRecoveryPreferenceWrite;
            if (!isCurrent()) return false;
            if (!WorkspaceCrashRecoveryEnabled)
            {
                apply();
                return true;
            }
            using var pause = await PauseWorkspaceRecoveryAsync();
            if (!isCurrent()) return false;
            var captured = CaptureRecoveryState(document, removeTab);
            var snapshot = await Task.Run(() => BuildRecoverySession(captured, enabled: true));
            using var checkpoint = await _workspaceSessionStore.PrepareAsync(_artifactRoot, snapshot, CancellationToken.None);
            if (_isDisposing || !isCurrent()) return false;
            checkpoint.Commit();
            // The last recovery copy no longer has these bytes. Apply the
            // reviewed discard before another UI action can change the tab.
            apply();
            return true;
        }
        catch (Exception error) when (IsWorkspaceSessionError(error))
        {
            StatusText = $"Could not clear the recovery copy: {error.Message}";
            return false;
        }
    }

    private RecoveryState CaptureRecoveryState(DocumentTabViewModel? discard = null, bool removeTab = false)
    {
        RefreshEditorViewState?.Invoke();
        var folder = CanOpenWorkspaceQuickOpen ? WorkspaceFolderPath : null;
        return new(folder, IsFileExplorerVisible, ReadWorkbenchLayout?.Invoke(), CaptureExplorerSession(folder),
            Documents.Where(document => !document.IsPreview && !(removeTab && ReferenceEquals(document, discard)))
                .Select((document, index) => new RecoveryTab(index,
                    document.Title, document.SourcePath, document.CaretOffset,
                    document.IsDirty && !ReferenceEquals(document, discard) ? document.Text : null,
                    document.LastSavedText, document.RecoveredFromPath, ReferenceEquals(document, SelectedDocument), document.IsPinned,
                    document.DiskBaseline.Encoding, !ReferenceEquals(document, discard) ? document.BookmarkLines.ToArray() : [],
                    document.TextRevision, !ReferenceEquals(document, discard) ? document.PrimaryOutlineViewState : null,
                    !ReferenceEquals(document, discard) ? document.SecondaryOutlineViewState : null,
                    !ReferenceEquals(document, discard) ? document.PrimaryEditorViewState : null,
                    !ReferenceEquals(document, discard) ? document.SecondaryEditorViewState : null)).ToArray());
    }

    private static WorkspaceSession BuildRecoverySession(RecoveryState captured, bool enabled)
    {
        var retained = new List<(RecoveryTab Tab, WorkspaceSessionTab Stored)>();
        var remaining = WorkspaceSession.MaxTotalDraftCharacters;
        var remainingFolds = WorkspaceTabFolds.MaxPerSession;
        var omitted = 0;
        // Keep dirty tabs before clean ones and start with the active dirty tab.
        foreach (var tab in captured.Tabs.OrderByDescending(tab => enabled && tab.Draft is not null).ThenByDescending(tab => tab.Active))
        {
            var draft = enabled ? tab.Draft : null;
            if (retained.Count >= WorkspaceSession.MaxTabs)
            {
                if (draft is not null) omitted++;
                continue;
            }
            if (draft is not null && (draft.Length > WorkspaceSession.MaxDocumentCharacters || draft.Length > remaining))
            {
                omitted++;
                draft = null;
            }
            var path = tab.Path is { } original && Path.IsPathFullyQualified(original) && original.Length <= 4096 ? original : null;
            if (draft is null && path is null) continue;
            var recoveredFrom = path is null ? tab.RecoveredFrom : null;
            if (draft is not null)
            {
                remaining -= draft.Length;
                if (path is not null && tab.Baseline.Length > WorkspaceSession.MaxDocumentCharacters)
                {
                    recoveredFrom = path;
                    path = null;
                }
            }
            var title = tab.Title is { Length: > 0 and <= 512 } value && !value.Any(char.IsControl) ? value : "Recovered draft";
            retained.Add((tab, new(title, path, tab.Caret, draft,
                draft is not null && path is not null ? HashSource(tab.Baseline) : null, recoveredFrom)
            {
                IsPinned = tab.Pinned,
                Encoding = tab.Encoding,
                Bookmarks = draft == tab.Draft ? CaptureTabBookmarks(draft ?? tab.Baseline, tab.Bookmarks) : null,
                Folds = draft == tab.Draft
                    ? CaptureTabFolds(draft ?? tab.Baseline, tab.Revision, tab.PrimaryFolds, tab.SecondaryFolds, ref remainingFolds) : null,
                EditorView = draft == tab.Draft
                    ? CaptureTabEditorView(draft ?? tab.Baseline, tab.Revision, tab.PrimaryView, tab.SecondaryView) : null
            }));
        }
        retained.Sort((left, right) => left.Tab.Index.CompareTo(right.Tab.Index));
        return new WorkspaceSession(captured.Folder, captured.ExplorerVisible, retained.Select(item => item.Stored).ToArray(),
            retained.FindIndex(item => item.Tab.Active), enabled, IsCrashCheckpoint: enabled, OmittedDrafts: omitted)
        {
            Layout = captured.Layout,
            Explorer = captured.Explorer
        };
    }

    private static string Omissions(int count) => count switch
    {
        0 => string.Empty,
        1 => " One draft exceeded the recovery limits.",
        _ => $" {count} drafts exceeded the recovery limits."
    };

    private sealed record RecoveryState(string? Folder, bool ExplorerVisible, WorkbenchLayout? Layout, WorkspaceExplorerState? Explorer,
        RecoveryTab[] Tabs);
    private sealed record RecoveryTab(int Index, string Title, string? Path, int Caret, string? Draft, string Baseline,
        string? RecoveredFrom, bool Active, bool Pinned, WorkspaceTextEncoding? Encoding, int[] Bookmarks, long Revision,
        DocumentOutlineViewState? PrimaryFolds, DocumentOutlineViewState? SecondaryFolds,
        EditorPaneViewState? PrimaryView, EditorPaneViewState? SecondaryView);
    private sealed class RecoveryPause(Action resume) : IDisposable
    {
        private Action? _resume = resume;
        public void Dispose() => Interlocked.Exchange(ref _resume, null)?.Invoke();
    }
}
