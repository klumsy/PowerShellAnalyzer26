namespace PowerShellAnalyzer.Infrastructure;

// Coordinate the app's own handles. The file system still arbitrates external access.
internal sealed class WorkspaceDocumentAccess
{
    private readonly Dictionary<string, Entry> _paths = new(OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    internal async ValueTask<IDisposable> AcquireAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        path = Path.GetFullPath(path);
        Entry entry;
        lock (_paths)
        {
            if (!_paths.TryGetValue(path, out entry!)) _paths.Add(path, entry = new());
            entry.References++;
        }

        try
        {
            await entry.Gate.WaitAsync(token).ConfigureAwait(false);
            return new Lease(this, path, entry);
        }
        catch
        {
            RemoveReference(path, entry);
            throw;
        }
    }

    private void RemoveReference(string path, Entry entry)
    {
        lock (_paths)
        {
            if (--entry.References != 0) return;
            _paths.Remove(path);
            entry.Gate.Dispose();
        }
    }

    private sealed class Entry
    {
        internal readonly SemaphoreSlim Gate = new(1, 1);
        internal int References;
    }

    private sealed class Lease(WorkspaceDocumentAccess access, string path, Entry entry) : IDisposable
    {
        private WorkspaceDocumentAccess? _access = access;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _access, null) is not { } owner) return;
            entry.Gate.Release();
            owner.RemoveReference(path, entry);
        }
    }
}
