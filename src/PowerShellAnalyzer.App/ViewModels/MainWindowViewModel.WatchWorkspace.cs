using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Threading;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly IDebuggerWatchWorkspaceStore _watchWorkspaceStore;
    private readonly Dictionary<string, SavedWatchDefinition[]> _rememberedSlots = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SavedWatchDefinition[]> _rememberedScripts = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly Dictionary<RunspaceTabViewModel, IDisposable> _watchWorkspaceTracks = [];
    private IDisposable? _privateWatchWorkspaceTrack;
    private Task _watchWorkspaceWrite = Task.CompletedTask;
    private Task _watchWorkspacePreferenceWrite = Task.CompletedTask;
    private long _watchWorkspaceRevision;
    private bool _rememberWatchExpressions;
    private bool _unreadableWatchWorkspace;
    private bool _changingWatchWorkspace;

    public bool RememberWatchExpressions
    {
        get => _rememberWatchExpressions;
        private set
        {
            if (SetProperty(ref _rememberWatchExpressions, value))
                OnPropertyChanged(nameof(WatchWorkspaceMenuLabel));
        }
    }
    public bool CanChangeWatchWorkspace => !_isDisposing && _workspaceSessionReady && OwnsWorkspaceSession && !_changingWatchWorkspace;
    internal bool HasSavedWatchWorkspace => RememberWatchExpressions || _unreadableWatchWorkspace;
    public string WatchWorkspaceMenuLabel => _unreadableWatchWorkspace ? "Remove Unreadable Watch Profile..."
        : RememberWatchExpressions ? "Stop Remembering Watch Expressions..." : "Remember Watch Expressions...";

    private async Task<string?> RestoreWatchWorkspaceAsync()
    {
        try
        {
            if (await _watchWorkspaceStore.LoadAsync(_artifactRoot, CancellationToken.None).ConfigureAwait(false) is not { } saved)
                return null;
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (_isDisposing || !OwnsWorkspaceSession) return;
                UpdateRememberedContexts(saved);
                RememberWatchExpressions = true;
            });
            return null;
        }
        catch (Exception error) when (IsWorkspaceSessionError(error))
        {
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (_isDisposing) return;
                _unreadableWatchWorkspace = true;
                OnPropertyChanged(nameof(WatchWorkspaceMenuLabel));
            });
            return "Could not restore saved watch definitions. Live watches are still available.";
        }
    }

    internal Task ChangeWatchWorkspaceAsync(bool remember)
    {
        if (!CanChangeWatchWorkspace || remember == HasSavedWatchWorkspace) return Task.CompletedTask;
        return _watchWorkspacePreferenceWrite = ChangeAsync();

        async Task ChangeAsync()
        {
            _changingWatchWorkspace = true;
            OnPropertyChanged(nameof(CanChangeWatchWorkspace));
            try
            {
                if (remember)
                {
                    var initial = CaptureLiveWatchDefinitions();
                    await _watchWorkspaceStore.SaveAsync(_artifactRoot, initial, CancellationToken.None);
                    RememberWatchExpressions = true;
                    UpdateRememberedContexts(CaptureLiveWatchDefinitions());
                    if (!_isDisposing && !SameWorkspace(initial, SnapshotWatchWorkspace()))
                        QueueWatchWorkspaceWrite();
                    StatusText = "Remembering watch expressions locally. Captured values are not saved.";
                }
                else
                {
                    Interlocked.Increment(ref _watchWorkspaceRevision);
                    await _watchWorkspaceWrite;
                    await _watchWorkspaceStore.ForgetAsync(_artifactRoot, CancellationToken.None);
                    RememberWatchExpressions = false;
                    _unreadableWatchWorkspace = false;
                    OnPropertyChanged(nameof(WatchWorkspaceMenuLabel));
                    _rememberedSlots.Clear();
                    _rememberedScripts.Clear();
                    StatusText = "Saved watch expressions were removed. Live watches were not changed.";
                }
            }
            catch (Exception error) when (IsWorkspaceSessionError(error))
            {
                if (RememberWatchExpressions && !_isDisposing) QueueWatchWorkspaceWrite();
                StatusText = $"Could not change watch persistence: {error.Message}";
            }
            finally
            {
                _changingWatchWorkspace = false;
                OnPropertyChanged(nameof(CanChangeWatchWorkspace));
            }
        }
    }

    private void TrackRunspaceWatchWorkspace(RunspaceTabViewModel runspace)
    {
        if (!OwnsWorkspaceSession) return;
        if (RememberWatchExpressions && _rememberedSlots.TryGetValue(runspace.WorkspaceSlot, out var definitions))
        {
            foreach (var saved in definitions)
            {
                var watch = new DebuggerWatchEntryViewModel(saved.Expression)
                {
                    IsEnabled = saved.Enabled, IsPinned = saved.PinOrder.HasValue, PinnedOrder = saved.PinOrder ?? -1
                };
                SetDeferredWatchValue(runspace, watch);
                runspace.WatchEntries.Add(watch);
            }
            SyncPinnedWatchEntries(runspace);
        }
        _watchWorkspaceTracks.Add(runspace, new WatchDefinitionObserver<DebuggerWatchEntryViewModel>(runspace.WatchEntries,
            () =>
            {
                if (RememberWatchExpressions)
                    NoteWatchDefinitions(runspace.WorkspaceSlot, _rememberedSlots, CaptureRunspaceWatchDefinitions(runspace));
            }));
    }

    private void StopTrackingRunspaceWatches(RunspaceTabViewModel runspace, bool explicitlyClosed)
    {
        if (_watchWorkspaceTracks.Remove(runspace, out var tracking)) tracking.Dispose();
        if (explicitlyClosed) NoteWatchDefinitions(runspace.WorkspaceSlot, _rememberedSlots, []);
    }

    private void TrackOwnedWatchWorkspace(OwnedScriptDebuggerViewModel debugger)
    {
        _privateWatchWorkspaceTrack?.Dispose();
        _privateWatchWorkspaceTrack = null;
        if (!OwnsWorkspaceSession) return;
        var key = Path.GetFullPath(debugger.SourcePath);
        if (RememberWatchExpressions && _rememberedScripts.TryGetValue(key, out var definitions))
            debugger.RestoreWatchWorkspaceDefinitions(definitions);
        _privateWatchWorkspaceTrack = new WatchDefinitionObserver<OwnedScriptDebuggerViewModel.WatchRow>(debugger.Watches,
            () =>
            {
                if (RememberWatchExpressions)
                    NoteWatchDefinitions(key, _rememberedScripts, CapturePrivateWatchDefinitions(debugger));
            });
    }

    private void StopWatchWorkspaceTracking()
    {
        _privateWatchWorkspaceTrack?.Dispose();
        _privateWatchWorkspaceTrack = null;
        foreach (var observer in _watchWorkspaceTracks.Values) observer.Dispose();
        _watchWorkspaceTracks.Clear();
    }

    private void NoteWatchDefinitions(string key, Dictionary<string, SavedWatchDefinition[]> target, SavedWatchDefinition[] definitions)
    {
        if (_isDisposing || !RememberWatchExpressions || !OwnsWorkspaceSession) return;
        var previous = target.GetValueOrDefault(key) ?? [];
        if (previous.SequenceEqual(definitions)) return;
        if (definitions.Length == 0) target.Remove(key);
        else target[key] = definitions;
        if (!_changingWatchWorkspace) QueueWatchWorkspaceWrite();
    }

    private void QueueWatchWorkspaceWrite()
    {
        var revision = Interlocked.Increment(ref _watchWorkspaceRevision);
        var snapshot = SnapshotWatchWorkspace();
        _watchWorkspaceWrite = WriteWhenCurrentAsync(_watchWorkspaceWrite, snapshot, revision);
    }

    private async Task WriteWhenCurrentAsync(Task preceding, DebuggerWatchWorkspace snapshot, long revision)
    {
        await preceding.ConfigureAwait(false);
        if (revision != Volatile.Read(ref _watchWorkspaceRevision)) return;
        // Several row notifications can describe one reorder. Publish just its final shape.
        await Task.Delay(120).ConfigureAwait(false);
        if (revision != Volatile.Read(ref _watchWorkspaceRevision)) return;
        try
        {
            await _watchWorkspaceStore.SaveAsync(_artifactRoot, snapshot, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception error) when (IsWorkspaceSessionError(error))
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!_isDisposing && RememberWatchExpressions && revision == Volatile.Read(ref _watchWorkspaceRevision))
                    StatusText = $"Could not remember watch expressions: {error.Message}";
            });
        }
    }

    private DebuggerWatchWorkspace CaptureLiveWatchDefinitions()
    {
        var contexts = Runspaces.Where(tab => !tab.IsRetired && tab.WatchEntries.Count > 0)
            .Select(tab => new SavedWatchContext(tab.WorkspaceSlot, false, CaptureRunspaceWatchDefinitions(tab))).ToList();
        if (OwnedScriptDebugger is { Watches.Count: > 0 } debugger)
            contexts.Add(new(Path.GetFullPath(debugger.SourcePath), true, CapturePrivateWatchDefinitions(debugger)));
        return new(contexts.OrderBy(item => item.PrivateScript).ThenBy(item => item.Key, StringComparer.Ordinal).ToArray());
    }

    private void UpdateRememberedContexts(DebuggerWatchWorkspace workspace)
    {
        _rememberedSlots.Clear();
        _rememberedScripts.Clear();
        foreach (var context in workspace.Contexts)
            (context.PrivateScript ? _rememberedScripts : _rememberedSlots)[context.Key] = context.Watches.ToArray();
    }

    private DebuggerWatchWorkspace SnapshotWatchWorkspace() => new(
        _rememberedSlots.Select(item => new SavedWatchContext(item.Key, false, item.Value))
            .Concat(_rememberedScripts.Select(item => new SavedWatchContext(item.Key, true, item.Value)))
            .OrderBy(item => item.PrivateScript).ThenBy(item => item.Key, StringComparer.Ordinal).ToArray());

    private static bool SameWorkspace(DebuggerWatchWorkspace before, DebuggerWatchWorkspace after) =>
        before.Contexts.Count == after.Contexts.Count && before.Contexts.Zip(after.Contexts).All(pair =>
            pair.First.Key == pair.Second.Key && pair.First.PrivateScript == pair.Second.PrivateScript &&
            pair.First.Watches.SequenceEqual(pair.Second.Watches));

    private static SavedWatchDefinition[] CaptureRunspaceWatchDefinitions(RunspaceTabViewModel runspace)
    {
        var ranks = runspace.WatchEntries.Where(row => row.IsPinned).OrderBy(row => row.PinnedOrder)
            .ThenBy(row => row.Expression, StringComparer.Ordinal).Select((row, index) => (row, index))
            .ToDictionary(item => item.row, item => item.index);
        return runspace.WatchEntries.Select(row => new SavedWatchDefinition(row.Expression, row.IsEnabled,
            ranks.TryGetValue(row, out var rank) ? rank : null)).ToArray();
    }

    private static SavedWatchDefinition[] CapturePrivateWatchDefinitions(OwnedScriptDebuggerViewModel debugger)
    {
        var pin = 0;
        return debugger.Watches.Select(row => new SavedWatchDefinition(row.Expression, row.IsEnabled, row.IsPinned ? pin++ : null)).ToArray();
    }

    private sealed class WatchDefinitionObserver<T> : IDisposable where T : class, INotifyPropertyChanged
    {
        private readonly ObservableCollection<T> _rows;
        private readonly Action _changed;
        private readonly HashSet<T> _tracked = [];
        internal WatchDefinitionObserver(ObservableCollection<T> rows, Action changed)
        {
            _rows = rows;
            _changed = changed;
            _rows.CollectionChanged += OnCollectionChanged;
            Sync();
        }
        private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            Sync();
            _changed();
        }
        private void Sync()
        {
            foreach (var row in _tracked.Except(_rows).ToArray())
            {
                row.PropertyChanged -= OnRowChanged;
                _tracked.Remove(row);
            }
            foreach (var row in _rows.Where(_tracked.Add))
                row.PropertyChanged += OnRowChanged;
        }
        private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(DebuggerWatchEntryViewModel.Expression) or nameof(DebuggerWatchEntryViewModel.IsEnabled)
                or nameof(DebuggerWatchEntryViewModel.IsPinned) or nameof(DebuggerWatchEntryViewModel.PinnedOrder))
                _changed();
        }
        public void Dispose()
        {
            _rows.CollectionChanged -= OnCollectionChanged;
            foreach (var row in _tracked) row.PropertyChanged -= OnRowChanged;
            _tracked.Clear();
        }
    }
}
