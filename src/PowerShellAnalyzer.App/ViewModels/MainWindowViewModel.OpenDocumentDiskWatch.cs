using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Threading;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private const int MaxOpenDocumentDirectories = 64;
    private static readonly TimeSpan OpenDocumentDiskDelay = TimeSpan.FromMilliseconds(220);
    private readonly CancellationTokenSource _openDiskLifetime = new();
    private readonly Dictionary<DocumentTabViewModel, OpenDiskDocument> _openDiskDocuments = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, OpenDiskDirectory> _openDiskDirectories = new(ExplorerPathComparer);
    private readonly HashSet<OpenDiskDocument> _pendingOpenDiskChecks = [];
    private IDisposable? _openDiskTimer;
    private bool _openDiskSyncQueued;
    private bool _autoCheckingOpenDisk;

    internal async Task CheckOpenDocumentDiskStatesAsync(CancellationToken token = default)
    {
        if (_isDisposing || _documentFileOperationInProgress) return;
        SyncOpenDiskWatchers();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, _openDiskLifetime.Token);
        await ReadOpenDiskChecksAsync(CaptureOpenDiskChecks(_openDiskDocuments.Values.ToArray()), lifetime.Token);
    }

    private void OnOpenDiskDocumentsChanged(object? sender, NotifyCollectionChangedEventArgs e) => QueueOpenDiskWatcherSync();

    private void QueueOpenDiskWatcherSync()
    {
        if (_openDiskSyncQueued || _isDisposing) return;
        _openDiskSyncQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _openDiskSyncQueued = false;
            if (!_isDisposing) SyncOpenDiskWatchers();
        }, DispatcherPriority.Background);
    }

    private void SyncOpenDiskWatchers()
    {
        var tabs = Documents.ToHashSet(ReferenceEqualityComparer.Instance);
        foreach (var document in _openDiskDocuments.Keys.Where(document => !tabs.Contains(document)).ToArray())
        {
            _pendingOpenDiskChecks.Remove(_openDiskDocuments[document]);
            _openDiskDocuments.Remove(document);
            document.PropertyChanged -= OnOpenDiskDocumentChanged;
        }
        foreach (var document in Documents.Where(tabs.Contains))
        {
            if (_openDiskDocuments.TryAdd(document, new(document)))
                document.PropertyChanged += OnOpenDiskDocumentChanged;
        }

        var groups = _openDiskDocuments.Keys.OrderByDescending(document => ReferenceEquals(document, SelectedDocument))
            .Select(PathFor).OfType<string>().GroupBy(path => Path.GetDirectoryName(path)!, ExplorerPathComparer)
            .Take(MaxOpenDocumentDirectories)
            .ToDictionary(group => group.Key, group => group.ToHashSet(ExplorerPathComparer), ExplorerPathComparer);

        foreach (var key in _openDiskDirectories.Keys.Where(path => !groups.ContainsKey(path)).ToArray())
        {
            if (_openDiskDirectories.Remove(key, out var old)) ReleaseExplorerWatch(old.Subscription);
        }
        foreach (var (directory, paths) in groups)
        {
            if (_openDiskDirectories.TryGetValue(directory, out var current))
            {
                var previous = Interlocked.Exchange(ref current.Paths, paths);
                if (current.Subscription is not null)
                    foreach (var document in _openDiskDocuments.Values.Where(document =>
                        PathFor(document.Tab) is { } path && paths.Contains(path) && !previous.Contains(path)))
                        QueueOpenDiskCheck(document);
                continue;
            }
            var watch = new OpenDiskDirectory(directory, paths);
            _openDiskDirectories.Add(directory, watch);
            _ = StartOpenDiskWatchAsync(watch, _openDiskLifetime.Token);
        }
    }

    private async Task StartOpenDiskWatchAsync(OpenDiskDirectory watch, CancellationToken lifetime)
    {
        IDisposable? subscription = null;
        try
        {
            subscription = await _workspaceFileService.WatchOpenDocumentDirectoryAsync(watch.Directory, Signal, lifetime).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (IsWorkspaceFileError(error)) { }

        await _uiDispatcher.InvokeAsync(() =>
        {
            if (!OwnsWatch())
            {
                ReleaseExplorerWatch(subscription);
                return;
            }
            watch.Subscription = subscription;
            if (subscription is not null) Reconcile(null);
        });

        bool OwnsWatch() => !_isDisposing && !lifetime.IsCancellationRequested &&
            _openDiskDirectories.TryGetValue(watch.Directory, out var current) && ReferenceEquals(current, watch);

        void Signal(string? path)
        {
            if (lifetime.IsCancellationRequested) return;
            if (path is null) Interlocked.Exchange(ref watch.RescanAll, 1);
            else if (Volatile.Read(ref watch.Paths).Contains(path)) watch.Pending.TryAdd(path, 0);
            else return;
            if (Interlocked.Exchange(ref watch.SignalQueued, 1) == 1) return;
            Dispatcher.UIThread.Post(() =>
            {
                Interlocked.Exchange(ref watch.SignalQueued, 0);
                if (!OwnsWatch()) return;
                var changedPaths = watch.Pending.Keys.Where(path => watch.Pending.TryRemove(path, out _))
                    .ToHashSet(ExplorerPathComparer);
                Reconcile(Interlocked.Exchange(ref watch.RescanAll, 0) == 1 ? null : changedPaths);
            }, DispatcherPriority.Background);
        }

        void Reconcile(HashSet<string>? changedPaths)
        {
            foreach (var document in _openDiskDocuments.Values)
                if (PathFor(document.Tab) is { } path && watch.Paths.Contains(path) &&
                    (changedPaths is null || changedPaths.Contains(path)))
                    QueueOpenDiskCheck(document);
        }
    }

    private void OnOpenDiskDocumentChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isDisposing || sender is not DocumentTabViewModel tab || !_openDiskDocuments.TryGetValue(tab, out var document))
            return;
        if (e.PropertyName == nameof(DocumentTabViewModel.SourcePath)) QueueOpenDiskWatcherSync();
        if (e.PropertyName is nameof(DocumentTabViewModel.SourcePath) or nameof(DocumentTabViewModel.DiskBaseline))
        {
            document.Revision++;
            if (PathFor(tab) is { } path &&
                _openDiskDirectories.TryGetValue(Path.GetDirectoryName(path)!, out var watch) && watch.Subscription is not null)
                QueueOpenDiskCheck(document);
        }
    }

    private void QueueOpenDiskCheck(OpenDiskDocument document)
    {
        document.Revision++;
        _pendingOpenDiskChecks.Add(document);
        ScheduleOpenDiskChecks();
    }

    private void ScheduleOpenDiskChecks()
    {
        if (_isDisposing || _openDiskTimer is not null || _autoCheckingOpenDisk ||
            _documentFileOperationInProgress || _pendingOpenDiskChecks.Count == 0) return;
        _openDiskTimer = DispatcherTimer.RunOnce(() =>
        {
            _openDiskTimer = null;
            _ = CheckQueuedOpenDiskAsync();
        }, OpenDocumentDiskDelay, DispatcherPriority.Background);
    }

    private async Task CheckQueuedOpenDiskAsync()
    {
        if (_isDisposing || _documentFileOperationInProgress) return;
        _autoCheckingOpenDisk = true;
        var token = _openDiskLifetime.Token;
        try
        {
            await ReadOpenDiskChecksAsync(CaptureOpenDiskChecks(_pendingOpenDiskChecks.ToArray()), token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            _autoCheckingOpenDisk = false;
            ScheduleOpenDiskChecks();
        }
    }

    private OpenDiskCheck[] CaptureOpenDiskChecks(IEnumerable<OpenDiskDocument> documents)
    {
        var checks = new List<OpenDiskCheck>();
        foreach (var document in documents.OrderByDescending(document => ReferenceEquals(document.Tab, SelectedDocument)))
        {
            _pendingOpenDiskChecks.Remove(document);
            if (PathFor(document.Tab) is { } path && IsOpenDocument(document.Tab))
                checks.Add(new(document, path, document.Tab.DiskBaseline, document.Tab.SourcePathRevision, ++document.Revision));
        }
        return checks.ToArray();
    }

    private async Task ReadOpenDiskChecksAsync(OpenDiskCheck[] checks, CancellationToken token)
    {
        foreach (var target in checks)
        {
            token.ThrowIfCancellationRequested();
            if (!IsCurrent()) continue;
            var tab = target.Document.Tab;
            if (_documentFileOperationInProgress)
            {
                QueueOpenDiskCheck(target.Document);
                continue;
            }

            OpenDocumentDiskState state;
            try
            {
                state = await _workspaceFileService.ReadOpenDocumentDiskStateAsync(target.Path, target.Baseline.Document, token);
            }
            catch (Exception error) when (IsWorkspaceFileError(error))
            {
                state = OpenDocumentDiskState.Unreadable;
            }
            if (!IsCurrent()) continue;
            if (_documentFileOperationInProgress) QueueOpenDiskCheck(target.Document);
            else tab.DiskState = state;

            bool IsCurrent() => !token.IsCancellationRequested && !_isDisposing &&
                _openDiskDocuments.TryGetValue(target.Document.Tab, out var document) && ReferenceEquals(document, target.Document) &&
                IsOpenDocument(document.Tab) && target.Revision == document.Revision &&
                target.PathRevision == document.Tab.SourcePathRevision && ReferenceEquals(target.Baseline, document.Tab.DiskBaseline);
        }
    }

    private void StopOpenDiskWatchers()
    {
        Documents.CollectionChanged -= OnOpenDiskDocumentsChanged;
        _openDiskLifetime.Cancel();
        _openDiskTimer?.Dispose();
        foreach (var watch in _openDiskDirectories.Values) ReleaseExplorerWatch(watch.Subscription);
        _openDiskDirectories.Clear();
        foreach (var document in _openDiskDocuments.Keys) document.PropertyChanged -= OnOpenDiskDocumentChanged;
        _openDiskDocuments.Clear();
        _pendingOpenDiskChecks.Clear();
        _openDiskLifetime.Dispose();
    }

    private static string? PathFor(DocumentTabViewModel document) => document.SourcePath is { } path &&
        Path.IsPathFullyQualified(path) && Path.GetDirectoryName(path) is not null ? path : null;

    private sealed class OpenDiskDocument(DocumentTabViewModel tab)
    {
        internal DocumentTabViewModel Tab { get; } = tab;
        internal long Revision { get; set; }
    }

    private sealed class OpenDiskDirectory(string directory, HashSet<string> paths)
    {
        internal string Directory { get; } = directory;
        internal HashSet<string> Paths = paths;
        internal IDisposable? Subscription;
        internal ConcurrentDictionary<string, byte> Pending { get; } = new(ExplorerPathComparer);
        internal int SignalQueued;
        internal int RescanAll;
    }

    private sealed record OpenDiskCheck(OpenDiskDocument Document, string Path, DocumentDiskBaseline Baseline,
        long PathRevision, long Revision);
}
