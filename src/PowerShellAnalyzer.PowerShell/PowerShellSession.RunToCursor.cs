using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private LineBreakpoint? _runToCursorBreakpoint;
    private RunToCursorRequest? _armedRunToCursor;
    private bool _installingRunToCursorBreakpoint;

    internal async Task<RunToCursorResult> RunToOwnedCursorAsync(OwnedDebugLease lease, long stopId, int frameIndex,
        RunToCursorPosition position, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string path;
        string source;
        bool isExecutionSource;
        (int Line, int Column) current;
        lock (_debugSync)
        {
            if (!CanApply() || _completionDebugStop is not { } stop)
            {
                return RunToCursorResult.StopChanged;
            }

            if (stop.CallStack.FirstOrDefault(frame => frame.Index == frameIndex && !frame.IsHostInfrastructure) is not
                { ScriptPath: { Length: > 0 } capturedPath, DataTips.SourceText: { Length: > 0 } capturedSource } ||
                !Path.IsPathFullyQualified(capturedPath))
            {
                return RunToCursorResult.SourceChanged;
            }

            isExecutionSource = SameCursorSourcePath(stop.ScriptPath, capturedPath);
            if (stop.CallStack.Any(frame => !frame.IsHostInfrastructure &&
                SameCursorSourcePath(frame.ScriptPath, capturedPath) &&
                !string.Equals(frame.DataTips?.SourceText, capturedSource, StringComparison.Ordinal)))
            {
                return RunToCursorResult.SourceChanged;
            }

            (path, source, current) = (capturedPath, capturedSource, (stop.Line, stop.Column));
        }

        var column = await Task.Run(() => ResolveRunToCursorColumn(source, position.Line, position.Column), token)
            .ConfigureAwait(false);
        if (column is null || isExecutionSource && (position.Line, column.Value) == current)
        {
            return RunToCursorResult.NotExecutable;
        }

        DebuggerRequest<RunToCursorResult> work;
        lock (_debugSync)
        {
            if (!CanApply())
            {
                return RunToCursorResult.StopChanged;
            }

            work = new(InstallAndResume, token, static () => RunToCursorResult.StopChanged);
            _debugCommandQueue.Enqueue(work);
        }

        return await work.Completion.Task.ConfigureAwait(false);

        bool CanApply() => stopId > 0 && OwnsRunningInvocation(lease) && !lease.Invocation.PauseArming &&
            !lease.Invocation.HasPausedEvaluation && _attachedStopDebugger is null &&
            _completionDebugStop is { IsAttachedRunspace: false } stop && stop.StopId == stopId &&
            _debugResumeSource?.Task.IsCompleted == false;

        RunToCursorResult InstallAndResume()
        {
            lock (_debugSync)
            {
                if (token.IsCancellationRequested || !CanApply())
                {
                    return RunToCursorResult.StopChanged;
                }

                if (!TryInstallRunToCursorBreakpoint(new(stopId, path, source, position.Line, column.Value)))
                {
                    return RunToCursorResult.BreakpointUnavailable;
                }

                if (!token.IsCancellationRequested && TryResumeOwnedDebugStop(lease, stopId, DebugResumeActionKind.Continue))
                {
                    return RunToCursorResult.Started;
                }

                ClearRunToCursorBreakpoint();
                return RunToCursorResult.StopChanged;
            }
        }
    }

    public async Task<RunToCursorResult> RunToCursorAsync(RunToCursorRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        string runningSource;
        int currentColumn;
        int currentLine;
        bool isCurrentSource;
        lock (_debugSync)
        {
            if (_disposed || _debugResumeSource?.Task.IsCompleted != false ||
                _completionDebugStop is not { IsAttachedRunspace: false } stop || stop.StopId != request.StopId)
            {
                return RunToCursorResult.StopChanged;
            }

            if (!Path.IsPathFullyQualified(request.SourcePath))
            {
                return RunToCursorResult.SourceChanged;
            }

            isCurrentSource = SameCursorSourcePath(stop.ScriptPath, request.SourcePath);
            // Keep the active frame authoritative for its own path. All captured callers
            // on another target path must agree on the running buffer.
            var sources = stop.CallStack.Where(frame => !frame.IsHostInfrastructure &&
                    (!isCurrentSource || frame.Index == stop.ActiveFrameIndex) && SameCursorSourcePath(frame.ScriptPath, request.SourcePath))
                .Select(frame => frame.DataTips?.SourceText).Distinct(StringComparer.Ordinal).Take(2).ToArray();
            if (sources is not [{ Length: > 0 } source])
            {
                return RunToCursorResult.SourceChanged;
            }
            runningSource = source;
            currentColumn = stop.Column;
            currentLine = stop.Line;
        }

        var target = await Task.Run(() => string.Equals(runningSource, request.SourceText, StringComparison.Ordinal)
            ? (SourceMatches: true, Column: ResolveRunToCursorColumn(request.SourceText, request.Line, request.Column))
            : (SourceMatches: false, Column: (int?)null),
            cancellationToken).ConfigureAwait(false);
        if (!target.SourceMatches)
        {
            return RunToCursorResult.SourceChanged;
        }
        if (target.Column is not { } column || (isCurrentSource && (request.Line, column) == (currentLine, currentColumn)))
        {
            return RunToCursorResult.NotExecutable;
        }

        var queued = TryQueueDebuggerOperation(InstallAndResume, cancellationToken, expectedStopId: request.StopId,
            onRetired: static () => RunToCursorResult.StopChanged, requiresNoWorkbenchWatch: true);
        return queued is null ? RunToCursorResult.StopChanged : await queued.ConfigureAwait(false);

        RunToCursorResult InstallAndResume()
        {
            if (!TryInstallRunToCursorBreakpoint(request with { Column = column }))
            {
                return RunToCursorResult.BreakpointUnavailable;
            }

            if (!cancellationToken.IsCancellationRequested && TryResumeDebugger(DebugResumeActionKind.Continue, request.StopId))
            {
                return RunToCursorResult.Started;
            }

            ClearRunToCursorBreakpoint();
            return RunToCursorResult.StopChanged;
        }
    }

    private bool TryInstallRunToCursorBreakpoint(RunToCursorRequest target)
    {
        _installingRunToCursorBreakpoint = true;
        try
        {
            _armedRunToCursor = target;
            _runToCursorBreakpoint = _runspace.Debugger.SetLineBreakpoint(target.SourcePath, target.Line, target.Column, action: null);
            return true;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or RuntimeException)
        {
            ClearRunToCursorBreakpoint();
            return false;
        }
        finally
        {
            _installingRunToCursorBreakpoint = false;
        }
    }

    private static bool SameCursorSourcePath(string? left, string? right) => string.Equals(left, right,
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static int? ResolveRunToCursorColumn(string source, int line, int cursorColumn)
    {
        var columns = FindExecutableStatementStarts(source, line).Select(static position => position.StartColumnNumber)
            .Distinct().Order().ToArray();
        return columns.Length > 0 ? columns.LastOrDefault(column => column <= cursorColumn, columns[0]) : null;
    }

    private static IEnumerable<IScriptExtent> FindExecutableStatementStarts(string source, int? line = null)
    {
        // Avoid discovery directives during this additional, non-executing parse.
        if (line is < 1 || source.Contains("#requires", StringComparison.OrdinalIgnoreCase) ||
            CommandSignatureContext.ParseWithoutDiscovery(source, out _, out var errors) is not { } ast || errors.Length != 0)
        {
            return [];
        }
        return ast.FindAll(node => node is StatementAst and not (FunctionDefinitionAst or TypeDefinitionAst) &&
                node.Parent is NamedBlockAst or StatementBlockAst && (line is null || node.Extent.StartLineNumber == line),
                searchNestedScriptBlocks: true).Select(static node => node.Extent);
    }

    private void ClearRunToCursorBreakpoint()
    {
        try
        {
            // Keep the ID hidden while the SDK publishes its synchronous removal event.
            if (_runToCursorBreakpoint is { } breakpoint && ReferenceEquals(_runspace.Debugger.GetBreakpoint(breakpoint.Id), breakpoint))
            {
                _runspace.Debugger.RemoveBreakpoint(breakpoint);
            }
        }
        catch (Exception error)
        {
            // Never strand execution completion or ownership of the stopped callback.
            WriteEvent(_activeEventWriter, new ErrorReceivedEvent($"Could not clear the Run to Cursor breakpoint: {error.Message}", DateTimeOffset.UtcNow));
        }
        finally
        {
            _runToCursorBreakpoint = null;
            _armedRunToCursor = null;
        }
    }
}
