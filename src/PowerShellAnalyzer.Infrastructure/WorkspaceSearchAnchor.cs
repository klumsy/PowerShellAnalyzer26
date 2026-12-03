using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

internal abstract class WorkspaceSearchAnchor : IDisposable
{
    internal abstract void CheckCurrent(CancellationToken token);
    internal abstract string? GetRelativePath(string path);
    internal abstract string GetCanonicalPath(string relative);
    internal abstract WorkspaceFileSnapshot Scan(string folder, Func<string, bool> includeDirectory,
        Func<string, bool> includeFile, CancellationToken token, Func<string, bool, bool>? includePath);
    internal abstract FileStream? OpenRead(string relative, CancellationToken token, out FileWitness witness,
        out IDisposable? retainedParent);
    internal abstract bool IsVisibleFile(string relative, FileWitness witness);

    internal FileWitness? ProbeFile(string relative, CancellationToken token)
    {
        using var stream = OpenRead(relative, token, out var witness, out var retainedParent);
        using var parent = retainedParent;
        return stream is not null && IsVisibleFile(relative, witness) ? witness : null;
    }

    public abstract void Dispose();

    internal readonly record struct FileWitness(WorkspaceSearchFileIdentity Identity, bool CaseInsensitive);
}
