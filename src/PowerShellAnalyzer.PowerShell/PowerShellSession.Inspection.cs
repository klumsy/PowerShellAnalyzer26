using System.Runtime.CompilerServices;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private readonly ConditionalWeakTable<ObjectInspectionSnapshot, InspectionOwner> _inspectorSnapshotOwners = new();

    public Task<ObjectInspectionSnapshot?> InspectObjectAsync(object target, bool previewOnly, DebugStopInfo? debuggerStop,
        int debuggerFrame, CancellationToken cancellationToken = default, bool evaluateDeferred = false) =>
        InspectObjectAsync(target, previewOnly, debuggerStop, debuggerFrame, cancellationToken, evaluateDeferred, local: null);

    public Task<ObjectInspectionSnapshot?> InspectDebuggerLocalAsync(DebugStopInfo stop, int frame, DebugVariableInfo local,
        CancellationToken cancellationToken = default, bool evaluateDeferred = false) => local.RawValue is { } target
            ? InspectObjectAsync(target, previewOnly: false, stop, frame, cancellationToken, evaluateDeferred, local)
            : Task.FromResult<ObjectInspectionSnapshot?>(null);

    private async Task<ObjectInspectionSnapshot?> InspectObjectAsync(object target, bool previewOnly, DebugStopInfo? debuggerStop,
        int debuggerFrame, CancellationToken cancellationToken, bool evaluateDeferred, DebugVariableInfo? local)
    {
        ArgumentNullException.ThrowIfNull(target);
        cancellationToken.ThrowIfCancellationRequested();

        ObjectInspectionSnapshot InspectOwnedObject()
        {
            if (evaluateDeferred && debuggerStop is null)
            {
                RetireInspectorCollectionDrafts();
            }
            var snapshot = RunPrivateInspectorOperation(() => _objectInspection.Inspect(target,
                cancellationToken: cancellationToken, evaluateDeferred: evaluateDeferred));
            if (debuggerStop is null)
            {
                snapshot = CaptureCollectionEdits(target, snapshot, cancellationToken);
                if (!evaluateDeferred) snapshot = CaptureNestedNoteEdits(target, snapshot, cancellationToken);
            }
            else if (!evaluateDeferred && local is not null && CaptureDebuggerNestedRoot(debuggerStop, debuggerFrame, local, target) is { } root)
            {
                snapshot = CaptureNestedNoteEdits(target, snapshot, cancellationToken, root);
            }
            return RememberInspectionOwner(snapshot, new(target, debuggerStop, debuggerFrame));
        }

        ObjectInspectionSnapshot InspectPreview() =>
            _objectInspection.Inspect(target, previewOnly: true, cancellationToken: cancellationToken);

        if (debuggerStop is not null)
        {
            var queued = TryQueueDebuggerOperation<ObjectInspectionSnapshot?>(() =>
            {
                if (!TryClaimInspectorStop(debuggerStop))
                {
                    return null;
                }
                // A debugger thread is not automatically the caller's execution context.
                return !previewOnly && _attachedStopDebugger is null && debuggerFrame == debuggerStop.ActiveFrameIndex
                    ? InspectOwnedObject()
                    : InspectPreview();
            }, cancellationToken, invalidatesSignatures: !previewOnly && evaluateDeferred);
            return queued is null ? null : await queued.ConfigureAwait(false);
        }

        if (previewOnly)
        {
            return await Task.Run(InspectPreview, cancellationToken).ConfigureAwait(false);
        }

        await _executionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_pipelineSync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
            }
            return await Task.Run(InspectOwnedObject, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _executionGate.Release();
        }
    }

    public async Task<ObjectInspectionSnapshot?> ReadInspectorPropertyAsync(object target, ObjectInspectionSnapshot snapshot,
        string propertyName, DebugStopInfo? debuggerStop, int debuggerFrame, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_inspectorSnapshotOwners.TryGetValue(snapshot, out var owner) || !ReferenceEquals(owner.Target, target) ||
            !ReferenceEquals(owner.Stop, debuggerStop) || owner.Frame != debuggerFrame ||
            !snapshot.SummaryEntries.Any(entry => entry.Name == propertyName && entry.CanReadLive))
        {
            return null;
        }

        ObjectInspectionSnapshot? ReadProperty() =>
            RunPrivateInspectorOperation(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (debuggerStop is null)
                {
                    RetireInspectorCollectionDrafts();
                }
                var updated = _objectInspection.ReadDeferredProperty(target, snapshot, propertyName, cancellationToken);
                if (updated is null)
                {
                    return null;
                }
                TransferCollectionEdits(snapshot, updated);
                if (debuggerStop is null) updated = CaptureNestedNoteEdits(target, updated, cancellationToken);
                else if (_nestedNoteAuthorities.TryGetValue(snapshot, out var authority) && authority.Debugger is { } root)
                {
                    _nestedNoteAuthorities.Remove(snapshot);
                    updated = ClearNestedNoteAffordances(updated);
                    if (TryMatchDebuggerNestedRoot(root)) updated = CaptureNestedNoteEdits(target, updated, cancellationToken, root);
                }
                return RememberInspectionOwner(updated, owner);
            });

        if (debuggerStop is not null)
        {
            if (debuggerStop.IsAttachedRunspace || debuggerFrame != debuggerStop.ActiveFrameIndex)
            {
                return null;
            }

            var request = TryQueueDebuggerOperation(
                () => TryClaimInspectorStop(debuggerStop) && _attachedStopDebugger is null ? ReadProperty() : null,
                cancellationToken, invalidatesSignatures: true, expectedStopId: debuggerStop.StopId,
                onRetired: static () => null);
            return request is null ? null : await request.ConfigureAwait(false);
        }

        // An explicit read must not wait behind a newly started pipeline.
        if (!await _executionGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        try
        {
            lock (_pipelineSync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
            }
            return await Task.Run(ReadProperty, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _executionGate.Release();
        }
    }

    private ObjectInspectionSnapshot RememberInspectionOwner(ObjectInspectionSnapshot snapshot, InspectionOwner owner)
    {
        if (owner.Stop is null) CaptureStoredInspectorEdits(owner.Target, snapshot);
        if (snapshot.SummaryEntries.Any(static entry => entry.CanReadLive))
        {
            _inspectorSnapshotOwners.AddOrUpdate(snapshot, owner);
        }
        return snapshot;
    }

    private sealed record InspectionOwner(object Target, DebugStopInfo? Stop, int Frame);

    private T RunPrivateInspectorOperation<T>(Func<T> operation)
    {
        var previous = Runspace.DefaultRunspace;
        var wasIgnoringBreaks = _suppressInspectorBreakpoint;
        bool wasSuppressed;
        lock (_consoleSync)
        {
            wasSuppressed = _suppressWatchHostOutput;
            _suppressWatchHostOutput = true;
        }

        try
        {
            Runspace.DefaultRunspace = _runspace;
            _suppressInspectorBreakpoint = true;
            return RunWithoutBreakpoints(operation);
        }
        finally
        {
            Runspace.DefaultRunspace = previous;
            _suppressInspectorBreakpoint = wasIgnoringBreaks;
            lock (_consoleSync)
            {
                _suppressWatchHostOutput = wasSuppressed;
            }
        }
    }

    private T RunWithoutBreakpoints<T>(Func<T> operation)
    {
        var previousMode = _runspace.Debugger.DebugMode;
        try
        {
            _runspace.Debugger.SetDebugMode(DebugModes.None);
            return operation();
        }
        finally
        {
            _runspace.Debugger.SetDebugMode(previousMode);
        }
    }

    public async Task SetInspectablePropertyAsync(object target, string propertyName, object? value,
        CancellationToken cancellationToken = default, DebugStopInfo? debuggerStop = null, int debuggerFrame = 0)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);
        cancellationToken.ThrowIfCancellationRequested();

        bool WriteProperty()
        {
            cancellationToken.ThrowIfCancellationRequested();
            return RunPrivateInspectorOperation(() =>
            {
                var property = PSObject.AsPSObject(target).Properties[propertyName];
                if (property is not { IsSettable: true })
                {
                    throw new InvalidOperationException("This property is no longer writable.");
                }

                property.Value = value;
                if (debuggerStop is null)
                {
                    RetireInspectorCollectionDrafts();
                }
                return true;
            });
        }

        if (debuggerStop is not null)
        {
            if (debuggerFrame != debuggerStop.ActiveFrameIndex)
            {
                throw new InvalidOperationException("Select the active debugger frame to edit properties.");
            }

            var debuggerWrite = TryQueueDebuggerOperation(() =>
            {
                if (!TryClaimInspectorStop(debuggerStop))
                {
                    throw new InvalidOperationException("The selected debugger stop has changed.");
                }
                if (_attachedStopDebugger is not null)
                {
                    throw new InvalidOperationException("Properties are read-only in the attached runspace.");
                }
                return WriteProperty();
            }, cancellationToken, invalidatesSignatures: true)
                ?? throw new InvalidOperationException("The selected debugger stop is no longer active.");
            await debuggerWrite.ConfigureAwait(false);
            return;
        }

        // Never defer an edit until an unrelated running pipeline has finished.
        if (!await _executionGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("Pause or finish the running command before editing values.");
        }

        try
        {
            lock (_pipelineSync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
            }
            await Task.Run(WriteProperty, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _executionGate.Release();
        }
    }

    private bool TryClaimInspectorStop(DebugStopInfo stop)
    {
        // Resume and inspection share the stop lock. Once claimed, the callback cannot
        // leave the stop until that request returns; a queued request cannot claim after resume.
        lock (_debugSync)
        {
            return !_disposed && ReferenceEquals(_completionDebugStop, stop) && _debugResumeSource?.Task.IsCompleted == false;
        }
    }
}
