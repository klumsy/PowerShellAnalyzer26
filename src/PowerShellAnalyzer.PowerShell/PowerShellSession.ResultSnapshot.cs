using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    public async Task<ResultSnapshot?> CaptureResultSnapshotAsync(IReadOnlyList<object?> outputs, int total,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (GetCollectionEditStamp() is not { } stamp) return null;

        // Share the gate with reads, edits, and pipelines. The immutable snapshot can then be searched without it.
        await _executionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                if (!IsCurrent()) return null;
                var snapshot = ResultSnapshotProjection.Capture(outputs, total, cancellationToken);
                return IsCurrent() ? snapshot : null;
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _executionGate.Release();
        }

        bool IsCurrent() => GetCollectionEditStamp() == stamp && IsCollectionRunspaceIdle();
    }
}
