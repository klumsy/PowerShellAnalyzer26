using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class OwnedScriptDebuggerViewModel
{
    internal async Task RestartAsync()
    {
        if (!CanRestart || _execution is not { } execution)
        {
            return;
        }

        if (!canLaunchSource())
        {
            _notice = "Restart requires the original unchanged saved script. Reopen the debugger with the current script.";
            Publish();
            return;
        }

        var options = _launchOptions;
        _restartPending = true;
        try
        {
            if (options.Settings?.WorkingDirectory is { } directory)
            {
                Publish();
                if (!await Task.Run(() => Directory.Exists(directory)))
                {
                    _notice = "The configured working directory is no longer available. The current invocation was not stopped.";
                    return;
                }
                if (_closing || !canLaunchSource() || !ReferenceEquals(_execution, execution) || PendingHostPrompt is not null)
                    return;
            }

            var finished = _phase == Phase.Finished;
            var invocation = _invocation;
            var stop = StopId;
            if (!finished && (invocation is null || !await RunActionAsync(
                    stop is { } id ? () => invocation.TryResumeAsync(id, DebugResumeActionKind.Stop) : invocation.TryStopRunningAsync,
                    stop, DebugResumeActionKind.Stop, detach: false)))
            {
                return;
            }

            Publish();
            // The event reader owns the invocation's disposal, not just the display of its final summary.
            await execution;
            if (!_closing)
            {
                BeginLaunch(options);
            }
        }
        finally
        {
            _restartPending = false;
            if (!_closing)
            {
                Publish();
            }
        }
    }

    private void ResetInvocationDisplay(bool copyTracepoints, bool hasTracePlan)
    {
        _verifiedEntry = false;
        _log.Clear();
        _runtimeErrors.Clear();
        Output = string.Empty;
        _immediateTranscript.Clear();
        ImmediateTranscript = string.Empty;
        ClearStop();
        ResetStopHistory();
        Location = "No verified stop yet";
        SelectedTraceCapture = null;
        _traceCaptures.Clear();
        TraceLimitNotice = string.Empty;
        HasTracePlan = hasTracePlan;
        CanShowTracePane = copyTracepoints;
        if (!copyTracepoints)
        {
            IsTracePaneOpen = false;
        }
    }

    private readonly record struct LaunchOptions(bool CopyBreakpoints, bool ReviewConditions, bool CopyTracepoints,
        ScriptLaunchOptions? Settings, bool BreakOnErrors);
}
