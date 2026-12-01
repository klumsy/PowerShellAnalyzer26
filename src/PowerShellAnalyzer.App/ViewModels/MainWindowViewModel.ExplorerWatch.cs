using Avalonia.Threading;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private const int MaxExplorerWatchDirectories = 64;
    private static readonly TimeSpan ExplorerWatchDelay = TimeSpan.FromMilliseconds(240);
    private ExplorerWatch? _explorerWatch;
    private bool _autoRefreshFileExplorer;
    private long _explorerDocumentOperationRevision;

    public bool AutoRefreshFileExplorer
    {
        get => _autoRefreshFileExplorer;
        set
        {
            if (SetProperty(ref _autoRefreshFileExplorer, value))
            {
                SyncExplorerWatches();
            }
        }
    }

    private void SyncExplorerWatches()
    {
        if (_isDisposing || !AutoRefreshFileExplorer || !IsFileExplorerVisible || !CanRefreshFileExplorer())
        {
            StopExplorerWatches();
            return;
        }

        if (_explorerWatch is not { } watch || watch.Root != WorkspaceFolderPath || watch.TreeRevision != _workspaceTreeRevision)
        {
            StopExplorerWatches();
            _explorerWatch = watch = new(WorkspaceFolderPath, _workspaceTreeRevision);
        }
        if (watch.SyncQueued)
        {
            return;
        }

        watch.SyncQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            watch.SyncQueued = false;
            if (!IsCurrentExplorerWatch(watch))
            {
                return;
            }

            var paths = EnumerateFileExplorerItems(FileExplorerItems)
                .Where(item => item.IsDirectory && (item.IsExpanded || item.ChildrenLoaded))
                .Select(item => item.FullPath).Prepend(watch.Root).Distinct(ExplorerPathComparer)
                .Take(MaxExplorerWatchDirectories).ToHashSet(ExplorerPathComparer);
            foreach (var path in watch.Directories.Keys.Where(path => !paths.Contains(path)).ToArray())
            {
                if (watch.Directories.Remove(path, out var removed))
                {
                    ReleaseExplorerWatch(removed.Subscription);
                }
            }
            foreach (var path in paths)
            {
                var registration = new ExplorerDirectoryRegistration(path);
                if (watch.Directories.TryAdd(path, registration))
                {
                    _ = RegisterExplorerWatchAsync(watch, registration);
                }
            }
        }, DispatcherPriority.Background);
    }

    private async Task RegisterExplorerWatchAsync(ExplorerWatch watch, ExplorerDirectoryRegistration registration)
    {
        try
        {
            var subscription = await _workspaceFileService.WatchDirectoryEntriesAsync(watch.Root, registration.Path,
                Signal, watch.Token).ConfigureAwait(false);
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (!OwnsRegistration())
                {
                    ReleaseExplorerWatch(subscription);
                    return;
                }
                registration.Subscription = subscription;
                if (subscription is not null)
                {
                    // Reconcile a change that may have happened between reading the tree and starting the watch.
                    watch.NeedsRefresh = true;
                    ScheduleExplorerWatchRefresh(watch);
                }
            });
        }
        catch (OperationCanceledException) when (watch.Token.IsCancellationRequested)
        {
        }
        catch (Exception error) when (IsExplorerListingError(error) || error is NotSupportedException)
        {
            // Manual Refresh remains available if the filesystem cannot be watched.
        }

        void Signal()
        {
            if (watch.Token.IsCancellationRequested || Interlocked.Exchange(ref registration.SignalQueued, 1) == 1)
            {
                return;
            }
            Dispatcher.UIThread.Post(() =>
            {
                Interlocked.Exchange(ref registration.SignalQueued, 0);
                if (OwnsRegistration())
                {
                    watch.NeedsRefresh = true;
                    ScheduleExplorerWatchRefresh(watch);
                }
            }, DispatcherPriority.Background);
        }

        bool OwnsRegistration() => IsCurrentExplorerWatch(watch) &&
            watch.Directories.TryGetValue(registration.Path, out var current) && ReferenceEquals(current, registration);
    }

    private void ScheduleExplorerWatchRefresh(ExplorerWatch watch)
    {
        if (!IsCurrentExplorerWatch(watch) || watch.Timer is not null || watch.IsRefreshing || !watch.NeedsRefresh ||
            _documentFileOperationInProgress || !watch.Directories.Values.Any(item => item.Subscription is not null))
        {
            return;
        }

        watch.Timer = DispatcherTimer.RunOnce(() =>
        {
            watch.Timer = null;
            _ = RefreshFromExplorerWatchAsync(watch);
        }, ExplorerWatchDelay, DispatcherPriority.Background);
    }

    private async Task RefreshFromExplorerWatchAsync(ExplorerWatch watch)
    {
        if (!IsCurrentExplorerWatch(watch) || _documentFileOperationInProgress)
        {
            return;
        }
        if (RefreshFileExplorerCommand.IsRunning)
        {
            ScheduleExplorerWatchRefresh(watch);
            return;
        }
        watch.NeedsRefresh = false;
        watch.IsRefreshing = true;
        var operation = _explorerDocumentOperationRevision;
        var directories = watch.Directories.Values.Where(item => item.Subscription is not null)
            .Select(item => item.Path).ToHashSet(ExplorerPathComparer);
        try
        {
            await RefreshFileExplorerAsync(watch.Token, move: null, new ExplorerAutomaticRefresh(directories,
                () => IsCurrentExplorerWatch(watch) && operation == _explorerDocumentOperationRevision));
        }
        finally
        {
            watch.IsRefreshing = false;
            ScheduleExplorerWatchRefresh(watch);
        }
    }

    private void InvalidateExplorerWatchForDocumentOperation()
    {
        _explorerDocumentOperationRevision++;
        if (_explorerWatch is { IsRefreshing: true } watch)
        {
            watch.NeedsRefresh = true;
        }
    }

    private void ResumeExplorerWatchAfterDocumentOperation()
    {
        if (_explorerWatch is { } watch)
        {
            SyncExplorerWatches();
            ScheduleExplorerWatchRefresh(watch);
        }
    }

    private bool IsCurrentExplorerWatch(ExplorerWatch watch) => !_isDisposing && ReferenceEquals(_explorerWatch, watch) &&
        watch.Root == WorkspaceFolderPath && watch.TreeRevision == _workspaceTreeRevision;

    private void StopExplorerWatches()
    {
        if (_explorerWatch is not { } watch)
        {
            return;
        }
        _explorerWatch = null;
        watch.Lifetime.Cancel();
        watch.Timer?.Dispose();
        foreach (var registration in watch.Directories.Values)
        {
            ReleaseExplorerWatch(registration.Subscription);
        }
        watch.Directories.Clear();
        watch.Lifetime.Dispose();
    }

    private static void ReleaseExplorerWatch(IDisposable? subscription)
    {
        if (subscription is not null)
        {
            _ = Task.Run(subscription.Dispose);
        }
    }

    private sealed record ExplorerAutomaticRefresh(HashSet<string> Directories, Func<bool> IsCurrent);

    private sealed class ExplorerWatch
    {
        public ExplorerWatch(string root, long revision)
        {
            Root = root;
            TreeRevision = revision;
            Token = Lifetime.Token;
        }

        public string Root { get; }
        public long TreeRevision { get; }
        public CancellationTokenSource Lifetime { get; } = new();
        public CancellationToken Token { get; }
        public Dictionary<string, ExplorerDirectoryRegistration> Directories { get; } = new(ExplorerPathComparer);
        public bool SyncQueued { get; set; }
        public bool IsRefreshing { get; set; }
        public bool NeedsRefresh { get; set; }
        public IDisposable? Timer { get; set; }
    }

    private sealed class ExplorerDirectoryRegistration(string path)
    {
        public string Path { get; } = path;
        public IDisposable? Subscription { get; set; }
        public int SignalQueued;
    }
}
