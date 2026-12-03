using System.Text;
using Avalonia.Threading;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class OwnedScriptDebuggerViewModel(
    IOwnedScriptDebugLauncher launcher, string sourcePath, string sourceText, Func<bool> canLaunchSource,
    Func<bool, bool, CancellationToken, Task<OwnedScriptDebuggerViewModel.BreakpointCapture?>> captureBreakpoints,
    ICommandTextEditService commandTextEdit)
    : ViewModelBase, IAsyncDisposable
{
    private const int LogLimit = 32_768;
    private const int BatchSize = 64;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly StringBuilder _log = new();
    private IOwnedScriptDebugInvocation? _invocation;
    private (IOwnedScriptDebugInvocation Invocation, HostPromptRequest Request)? _pendingHostPrompt;
    private Task? _execution;
    private Task? _disposal;
    private Phase _phase;
    private string _phaseStatus = "Ready to start";
    private string _notice = "Copies verified lines and saved-script command or variable breakpoints. Conditions require approval.";
    private bool _verifiedEntry;
    private bool _finishedRunCanRestart;
    private bool _actionPending;
    private bool _restartPending;
    private bool _pausePending;
    private LaunchOptions _launchOptions;
    private ScriptLaunchOptions? _pendingLaunchSettings;
    private bool _breakOnErrors;
    private long _launchGeneration;
    private bool _copyWorkspaceBreakpoints = true;
    private bool _reviewBreakpointConditions;
    private Frame? _selectedFrame;
    private IReadOnlyList<Local> _activeLocals = [];
    private TaskCompletionSource<bool>? _conditionReview;
    private volatile bool _closing;

    public string SourcePath { get; } = sourcePath;
    public string SourceName => Path.GetFileName(SourcePath);
    public HostPromptRequest? PendingHostPrompt => _pendingHostPrompt?.Request;
    public string Status => PendingHostPrompt is not null ? "Waiting for input" : _restartPending ? "Restarting" : _phaseStatus;
    public string Notice => PendingHostPrompt is not null ? "Respond to the PowerShell prompt or cancel it to stop the invocation."
        : _restartPending ? "Waiting for the previous private invocation to finish." : _notice;
    public string Output { get; private set; } = string.Empty;
    public OwnedSourceExcerpt? SourceExcerpt { get; private set; }
    public bool IsCapturedSourceUnavailable => StopId is not null && SourceExcerpt is null;
    public string Location { get; private set; } = "No verified stop yet";
    public IReadOnlyList<Frame> Frames { get; private set; } = [];
    public IReadOnlyList<Local> Locals { get; private set; } = [];
    public Frame? SelectedFrame
    {
        get => _selectedFrame;
        set
        {
            if (_closing || _phase != Phase.Paused || ReferenceEquals(_selectedFrame, value) ||
                value is not null && (value.StopId != StopId || !Frames.Any(frame => ReferenceEquals(frame, value))))
            {
                return;
            }

            DisplayFrame(value);
            DismissImmediateCompletion();
            RefreshWatchFrame();
            OnPropertyChanged(nameof(SelectedFrame));
            OnPropertyChanged(nameof(SourceExcerpt));
            OnPropertyChanged(nameof(IsCapturedSourceUnavailable));
            OnPropertyChanged(nameof(InspectedLocation));
            OnPropertyChanged(nameof(IsInspectingCaller));
            OnPropertyChanged(nameof(CanGoToExecutionFrame));
            OnPropertyChanged(nameof(CanRunToCapturedCursor));
            OnPropertyChanged(nameof(CanToggleCapturedSource));
            OnPropertyChanged(nameof(CapturedSourceAction));
            OnPropertyChanged(nameof(IsFullCapturedSource));
            OnPropertyChanged(nameof(Locals));
            OnPropertyChanged(nameof(LocalsHeading));
            OnPropertyChanged(nameof(ImmediateScope));
            OnPropertyChanged(nameof(CanUseImmediateAction));
        }
    }
    public bool IsInspectingCaller => SelectedFrame is { IsActive: false };
    public string InspectedLocation => SelectedFrame is { IsActive: false } frame
        ? $"Caller: {(frame.Location.Length > 0 ? frame.Location : frame.Name)}"
        : string.Empty;
    public string LocalsHeading => IsInspectingCaller ? "Caller Locals" : "Locals";
    private Frame? ActiveFrame => Frames.FirstOrDefault(frame => frame.IsActive);
    public long? StopId { get; private set; }
    public bool CopyWorkspaceBreakpoints
    {
        get => _copyWorkspaceBreakpoints;
        set
        {
            if (SetProperty(ref _copyWorkspaceBreakpoints, value))
            {
                if (!value)
                {
                    ReviewBreakpointConditions = false;
                    CopyWorkspaceTracepoints = false;
                }
                OnPropertyChanged(nameof(CanRequestConditionReview));
            }
        }
    }
    public bool ReviewBreakpointConditions
    {
        get => _reviewBreakpointConditions;
        set => SetProperty(ref _reviewBreakpointConditions, value);
    }
    public bool CanRequestConditionReview => CanLaunch && CopyWorkspaceBreakpoints;
    public bool IsReviewingConditions => !_closing && _phase == Phase.Reviewing;
    public string ConditionReviewText { get; private set; } = string.Empty;
    public bool CanLaunch => !_closing && !_restartPending && _phase == Phase.Ready;
    public bool BreakOnErrors
    {
        get => _breakOnErrors;
        set
        {
            if (CanLaunch) SetProperty(ref _breakOnErrors, value);
        }
    }
    public bool IsBreakOnErrorsLaunch => !CanLaunch && _launchOptions.BreakOnErrors;
    public string LaunchSettingsSummary => _pendingLaunchSettings is { } settings
        ? $"{settings.NamedArguments.EnumerateObject().Count()} named / {settings.PositionalArguments.GetArrayLength()} positional" +
            (settings.WorkingDirectory is null ? "" : " / folder set")
        : "Default arguments";
    internal ScriptLaunchOptions? PendingLaunchSettings => _pendingLaunchSettings;
    internal MainWindowViewModel.ScriptLaunchProfileAccess? LaunchProfiles { get; set; }
    internal bool CanConfigureLaunch => CanLaunch && canLaunchSource();
    public bool CanPause => !_closing && !_restartPending && !_actionPending && !_pausePending && PendingHostPrompt is null &&
        _phase == Phase.Running && _verifiedEntry;
    public bool CanResume => !_closing && !_restartPending && _phase == Phase.Paused && StopId is not null &&
        !_actionPending && !_watchBusy && _immediateEvaluation is null && _immediateCompletion is null && _immediateSignature is null;
    public bool CanStop => CanResume || !_closing && !_restartPending && !_actionPending && PendingHostPrompt is null &&
        _phase == Phase.Running && _verifiedEntry;
    public bool CanRestart => CanStop || !_closing && !_restartPending && !_actionPending && _finishedRunCanRestart && _phase == Phase.Finished;
    public bool CanGoToExecutionFrame => ExecutionFrameToRestore is not null;
    public bool CanDetach => !_closing && !_restartPending && !_actionPending && PendingHostPrompt is null &&
        (CanResume || _phase == Phase.Running && _verifiedEntry);
    internal bool CanReplace => !_restartPending && (_execution?.IsCompleted ?? true);
    internal bool IsCleanupPending => !CanReplace || _disposal is { IsCompleted: false };

    private Frame? ExecutionFrameToRestore =>
        CanResume && SelectedFrame is { } selected && selected.StopId == StopId &&
        ActiveFrame is { } active && active.StopId == StopId && (!selected.IsActive || active.Excerpt is not null) ? active : null;

    internal Frame? GoToExecutionFrame()
    {
        if (ExecutionFrameToRestore is not { } active)
        {
            return null;
        }

        SelectedFrame = active;
        return ReferenceEquals(SelectedFrame, active) ? active : null;
    }

    internal void Launch()
    {
        if (!CanLaunch)
        {
            return;
        }

        BeginLaunch(new(CopyWorkspaceBreakpoints, CopyWorkspaceBreakpoints && ReviewBreakpointConditions,
            CopyWorkspaceBreakpoints && CopyWorkspaceTracepoints, _pendingLaunchSettings, BreakOnErrors));
    }

    internal bool SetLaunchSettings(ScriptLaunchOptions settings)
    {
        if (!CanConfigureLaunch) return false;
        _pendingLaunchSettings = settings.WorkingDirectory is null && !settings.NamedArguments.EnumerateObject().Any() &&
            settings.PositionalArguments.GetArrayLength() == 0 ? null : settings;
        OnPropertyChanged(nameof(LaunchSettingsSummary));
        return true;
    }

    private void BeginLaunch(LaunchOptions options)
    {
        _finishedRunCanRestart = false;
        if (!canLaunchSource())
        {
            SetPhase(Phase.Finished, "Script changed", "Reopen the debugger with the current saved script.");
            Publish();
            return;
        }

        _launchOptions = options;
        SetPhase(Phase.Starting, "Starting", "Waiting for the first verified script stop.");
        _execution = StartAsync(options, ++_launchGeneration, _shutdown.Token);
        Publish();
    }

    internal void DecideConditionReview(bool approved)
    {
        if (IsReviewingConditions)
        {
            _conditionReview?.TrySetResult(approved);
        }
    }

    private async Task StartAsync(LaunchOptions options, long generation, CancellationToken token)
    {
        var (copyBreakpoints, reviewConditions, copyTracepoints, settings, breakOnErrors) = options;
        try
        {
            if (settings?.WorkingDirectory is { } directory && !await Task.Run(() => Directory.Exists(directory), token))
            {
                if (!_closing)
                {
                    SetPhase(Phase.Ready, "Working directory unavailable",
                        "Open Launch Settings to choose another folder. No script was run.");
                    Publish();
                }
                return;
            }
            var captured = copyBreakpoints ? await captureBreakpoints(reviewConditions, copyTracepoints, token) : null;
            if (_closing)
            {
                return;
            }
            if (copyBreakpoints && captured is null)
            {
                if (!canLaunchSource())
                {
                    SetPhase(Phase.Finished, "Script changed", "Reopen the debugger with the current saved script.");
                }
                else
                {
                    SetPhase(Phase.Ready, "Workspace changed",
                        "The original runspace must be selected and idle to copy breakpoints. Clear Copy Workspace Breakpoints to start without them.");
                }
                Publish();
                return;
            }
            var breakpoints = captured?.Breakpoints ?? Array.Empty<OwnedScriptBreakpoint>();
            breakpoints = breakpoints.Where(point => (reviewConditions || point.Condition is null) &&
                (copyTracepoints || point.Tracepoint is null)).ToArray();
            if (captured is not null && reviewConditions && breakpoints.Any(point => point.Condition is not null))
            {
                if (!await ReviewConditionsAsync(captured, token))
                {
                    return;
                }
            }
            if (!canLaunchSource())
            {
                SetPhase(Phase.Finished, "Script changed", "Reopen the debugger with the current saved script.");
                Publish();
                return;
            }

            ResetInvocationDisplay(copyTracepoints, breakpoints.Any(point => point.Tracepoint is not null));
            Publish();
            await Task.Run(() => ReadEventsAsync(breakpoints, settings, breakOnErrors, generation, token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            if (!_closing)
            {
                Fail(error.Message);
            }
        }
    }

    private async Task<bool> ReviewConditionsAsync(BreakpointCapture captured, CancellationToken token)
    {
        ConditionReviewText = string.Join("\n\n", captured.Breakpoints.Where(point => point.Condition is not null)
            .Select(point => $"{char.ToUpperInvariant(point.LocationLabel[0])}{point.LocationLabel[1..]}{(DescribeHitRule(point.HitFilter) is { } rule ? $" ({rule})" : "")}\n{point.Condition}"));
        var decision = _conditionReview = new(TaskCreationOptions.RunContinuationsAsynchronously);
        SetPhase(Phase.Reviewing, "Review breakpoint conditions",
            "These expressions can execute code in the private session. Only approve the conditions shown above.");
        Publish();
        bool approved;
        try
        {
            approved = await decision.Task.WaitAsync(token);
        }
        finally
        {
            _conditionReview = null;
            ConditionReviewText = string.Empty;
        }
        ReviewBreakpointConditions = false;
        if (_closing)
        {
            return false;
        }
        if (!approved)
        {
            SetPhase(Phase.Ready, "Ready to start", "No script or condition was run.");
            Publish();
            return false;
        }
        SetPhase(Phase.Starting, "Starting", "Rechecking the reviewed breakpoint plan.");
        Publish();
        if (await captured.IsCurrent(token) && !_closing)
        {
            return true;
        }
        if (!_closing)
        {
            SetPhase(canLaunchSource() ? Phase.Ready : Phase.Finished, "Review expired",
                "Source, runspace, or breakpoint policy changed. Nothing ran. Review the current conditions before starting.");
            Publish();
        }
        return false;
    }

    internal Task ResumeAsync(DebugResumeActionKind action) => CaptureResumableStop() is { } stop
        ? TryResumeAsync(stop, action) : Task.CompletedTask;

    internal OwnedStopTicket? CaptureResumableStop() => CanResume && _invocation is not null && StopId is { } id
        ? new(_launchGeneration, id) : null;

    internal Task<bool> TryResumeAsync(OwnedStopTicket stop, DebugResumeActionKind action) =>
        CaptureResumableStop() == stop && _invocation is { } invocation
            ? RunActionAsync(() => invocation.TryResumeAsync(stop.Id, action), stop.Id, action, detach: false)
            : Task.FromResult(false);

    internal readonly record struct OwnedStopTicket(long Generation, long Id);

    private Frame? CursorFrame => (SelectedFrame ?? ActiveFrame) is
        { SourcePath.Length: > 0, Excerpt: { IsHistorical: false } } frame && frame.StopId == StopId ? frame : null;

    public bool CanRunToCapturedCursor => CanResume && CursorFrame is not null;

    internal Task RunToCapturedCursorAsync(OwnedSourceExcerpt excerpt, RunToCursorPosition position)
    {
        if (!CanResume || _invocation is not { } invocation || CursorFrame is not { } frame ||
            !ReferenceEquals(SourceExcerpt, excerpt))
        {
            return Task.CompletedTask;
        }

        var result = RunToCursorResult.StopChanged;
        return RunActionAsync(async () => (result = await invocation.RunToCursorAsync(frame.StopId, frame.Index, position,
            _shutdown.Token)) == RunToCursorResult.Started, frame.StopId, DebugResumeActionKind.Continue, detach: false,
            rejection: () => result switch
            {
                RunToCursorResult.NotExecutable => "Place the caret on a different executable statement in captured source.",
                RunToCursorResult.SourceChanged => "The selected frame does not have a verified source for this target.",
                RunToCursorResult.BreakpointUnavailable => "PowerShell could not bind a temporary breakpoint at the cursor.",
                _ => "The invocation or stop changed before Run to Cursor. Nothing was applied."
            });
    }

    internal Task StopAsync() => CanResume ? ResumeAsync(DebugResumeActionKind.Stop)
        : CanStop && _invocation is { } invocation
            ? RunActionAsync(invocation.TryStopRunningAsync, expectedStop: null, DebugResumeActionKind.Stop, detach: false)
            : Task.CompletedTask;

    internal bool TryReplyToHostPrompt(HostPromptRequest prompt, HostPromptResponse response) =>
        GetHostPromptOwner(prompt)?.TryReplyToHostPrompt(prompt.Id, response) == true;

    internal Task<bool> TryCancelHostPromptAsync(HostPromptRequest prompt) =>
        GetHostPromptOwner(prompt)?.TryCancelHostPromptAsync(prompt.Id) ?? Task.FromResult(false);

    private IOwnedScriptDebugInvocation? GetHostPromptOwner(HostPromptRequest prompt) =>
        !_closing && _pendingHostPrompt is { } pending && ReferenceEquals(pending.Request, prompt) &&
        ReferenceEquals(_invocation, pending.Invocation) ? pending.Invocation : null;

    internal async Task PauseAsync()
    {
        if (!CanPause || _invocation is not { } invocation)
        {
            return;
        }

        _actionPending = true;
        Publish();
        try
        {
            var accepted = await invocation.TryPauseAsync();
            if (!_closing && _phase == Phase.Running && ReferenceEquals(_invocation, invocation))
            {
                if (accepted)
                {
                    _pausePending = true;
                    SetRunning(null);
                }
                else if (PendingHostPrompt is null)
                {
                    _notice = "Pause was not armed. The invocation changed or is handling a breakpoint.";
                }
            }
        }
        catch (Exception error)
        {
            if (!_closing && _phase == Phase.Running && PendingHostPrompt is null && ReferenceEquals(_invocation, invocation))
            {
                _notice = $"Could not request pause: {error.Message}";
            }
        }
        finally
        {
            _actionPending = false;
            if (!_closing)
            {
                Publish();
            }
        }
    }

    internal Task DetachAsync()
    {
        var id = StopId;
        return CanDetach && _invocation is { } invocation
            ? RunActionAsync(() => invocation.TryDetachAsync(id), id, action: null, detach: true)
            : Task.CompletedTask;
    }

    private async Task<bool> RunActionAsync(Func<Task<bool>> apply, long? expectedStop, DebugResumeActionKind? action,
        bool detach, Func<string>? rejection = null)
    {
        var invocation = _invocation;
        _actionPending = true;
        Publish();
        try
        {
            var accepted = await apply();
            if (_closing || _phase == Phase.Finished || !ReferenceEquals(_invocation, invocation) ||
                detach && PendingHostPrompt is not null)
            {
                return accepted;
            }
            if (!accepted)
            {
                if (StopId == expectedStop)
                {
                    _notice = rejection?.Invoke() ?? (detach ? "The invocation changed or a debugger step or condition is in flight. Nothing was applied."
                        : "The invocation or stop changed before the request. Nothing was applied.");
                }
            }
            else if (detach)
            {
                ClearStop();
                SetPhase(Phase.Detached, "Detached", "The script is still running. Output continues here until it ends.");
            }
            else if (StopId == expectedStop || expectedStop is null && action == DebugResumeActionKind.Stop)
            {
                ClearStop();
                SetRunning(action);
            }
            return accepted;
        }
        catch (Exception error)
        {
            if (!_closing && _phase != Phase.Finished && StopId == expectedStop && ReferenceEquals(_invocation, invocation) &&
                (!detach || PendingHostPrompt is null))
            {
                _notice = $"Could not apply debugger action: {error.Message}";
            }
            return false;
        }
        finally
        {
            _actionPending = false;
            if (!_closing)
            {
                Publish();
            }
        }
    }

    private async Task ReadEventsAsync(IReadOnlyList<OwnedScriptBreakpoint> breakpoints, ScriptLaunchOptions? settings,
        bool breakOnErrors, long generation, CancellationToken token)
    {
        try
        {
            await using var invocation = await (settings is null && !breakOnErrors
                ? launcher.LaunchAsync(SourcePath, sourceText, breakpoints, token)
                : launcher.LaunchAsync(SourcePath, sourceText, breakpoints, settings, token, breakOnErrors)).ConfigureAwait(false);
            await DispatchAsync(() =>
            {
                if (!_closing && generation == _launchGeneration)
                {
                    _invocation = invocation;
                }
            }, token).ConfigureAwait(false);
            var events = invocation.Events;
            var batch = new List<(SessionEvent Event, CapturedStop? Capture)>(BatchSize);
            while (await events.WaitToReadAsync(token).ConfigureAwait(false))
            {
                while (batch.Count < BatchSize && events.TryRead(out var sessionEvent))
                {
                    batch.Add((sessionEvent, sessionEvent is DebuggerStoppedEvent { StopInfo.StopId: > 0 } stopped
                        ? CaptureStop(stopped.StopInfo) : null));
                }

                await DispatchAsync(() => ApplyEvents(invocation, generation, batch), token).ConfigureAwait(false);
                batch.Clear();
            }

            await DispatchAsync(() =>
            {
                if (generation != _launchGeneration) return;
                _invocation = null;
                if (!_closing && _phase != Phase.Finished)
                {
                    Fail("The PowerShell stream ended without an execution summary.");
                }
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            // Shutdown may occur before a queued failure is shown.
            Dispatcher.UIThread.Post(() =>
            {
                if (!_closing && !token.IsCancellationRequested && generation == _launchGeneration)
                {
                    _invocation = null;
                    Fail(error.Message);
                }
            });
        }
    }

    private static Task DispatchAsync(Action action, CancellationToken token) =>
        Dispatcher.UIThread.InvokeAsync(action, DispatcherPriority.Background, token).GetTask();

    private void ApplyEvents(IOwnedScriptDebugInvocation invocation, long generation, IEnumerable<(SessionEvent Event, CapturedStop? Capture)> events)
    {
        if (_closing || generation != _launchGeneration || !ReferenceEquals(_invocation, invocation))
        {
            return;
        }

        foreach (var (item, capture) in events)
        {
            switch (item)
            {
                case DebuggerStoppedEvent stopped when capture is { StopId: > 0 } && _phase is not (Phase.Detached or Phase.Stopping or Phase.Finished):
                    ShowStop(capture, stopped.Timestamp, generation);
                    break;
                case DebuggerResumedEvent resumed when _phase is not (Phase.Detached or Phase.Stopping or Phase.Finished):
                    ClearStop();
                    SetRunning(resumed.Action);
                    break;
                case OwnedDebuggerConsoleEvent immediate:
                    ApplyImmediateEvent(immediate);
                    break;
                case HostPromptRequestedEvent prompt when _phase is Phase.Starting or Phase.Running:
                    _pendingHostPrompt = (invocation, prompt.Request);
                    break;
                case HostPromptClosedEvent prompt when PendingHostPrompt?.Id == prompt.RequestId:
                    _pendingHostPrompt = null;
                    break;
                case ConsoleTextReceivedEvent console:
                    AppendLog(console.Text);
                    break;
                case ErrorReceivedEvent error:
                    AppendLog(error.Text);
                    if (error.Snapshot is { } snapshot && _runtimeErrors.Count < RuntimeErrorSnapshot.CaptureLimit)
                        _runtimeErrors.Add(snapshot);
                    break;
                case WarningReceivedEvent warning:
                    AppendLog($"WARNING: {warning.Text}");
                    break;
                case ConsoleClearedEvent:
                    _log.Clear();
                    _runtimeErrors.Clear();
                    break;
                case TracepointHitEvent trace when HasTracePlan:
                    RecordTraceCapture(trace);
                    break;
                case TracepointLimitReachedEvent limit when HasTracePlan:
                    TraceLimitNotice = $"Capture limit reached ({limit.Limit:N0}). Further hits were not collected.";
                    break;
                case ExecutionCompletedEvent completed:
                    Finish(completed.Summary);
                    break;
            }
        }

        Output = _log.ToString();
        Publish();
    }

    private static CapturedStop CaptureStop(DebugStopInfo stop)
    {
        var location = $"{Path.GetFileName(stop.ScriptPath)}:{stop.Line}:{stop.Column}";
        var locals = ProjectLocals(stop.Locals, stop.CallStack.Any(item => item.Index == stop.ActiveFrameIndex &&
            item is { IsHostInfrastructure: false, HasVerifiedLocalScope: true }));
        var frames = stop.CallStack.Where(item => !item.IsHostInfrastructure)
            .Take(128).Select(item =>
            {
                var active = item.Index == stop.ActiveFrameIndex;
                var path = active ? stop.ScriptPath : item.ScriptPath;
                var line = active ? stop.Line : item.Line;
                var column = active ? stop.Column : item.Column;
                return new Frame(stop.StopId, item.Index, active ? $"> {item.FunctionName}" : item.FunctionName,
                    item.Line > 0 ? $"{Path.GetFileName(item.ScriptPath)}:{item.Line}" : string.Empty,
                    active, OwnedSourceExcerpt.FromCapture(item.DataTips?.SourceText, line, active, column),
                    active ? locals : ProjectLocals(item.Locals, item.HasVerifiedLocalScope), item.HasVerifiedLocalScope, path, line, column);
            }).ToArray();
        var hit = stop.WasOwnedScriptBreakpoint ? stop.Breakpoints.FirstOrDefault(point => point.HitFilter is not null &&
            point.Line == stop.Line && point.Column == stop.Column && string.Equals(point.Path, stop.ScriptPath,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) : null;
        var rule = DescribeHitRule(hit?.HitFilter);
        return new CapturedStop(stop.StopId, location, frames, locals, stop.WasOwnedScriptBreakpoint, stop.WasPauseRequested,
            stop.WasRunToCursor,
            rule is null ? null : $"hit {hit!.HitCount}, rule: {rule}", DebuggerStopArchive.Project(stop));
    }

    private static IReadOnlyList<Local> ProjectLocals(IReadOnlyList<DebugVariableInfo> locals, bool verified) =>
        locals.Take(256).Select(item =>
        {
            var structure = verified ? item.CapturedStructure : null;
            return new Local(item.Name, (item.IsTypeOnly ? structure?.Summary : null) ?? item.DisplayValue, item.TypeName)
            {
                Change = verified && item is { IsSummary: false, IsTypeOnly: false } ? item.Change : null,
                Structure = structure,
                CapturedVariable = verified && (item.CanSetValue || item.CanEditCollection || structure?.HasSettableMembers == true)
                    ? item : null
            };
        }).ToArray();

    private static string? DescribeHitRule(BreakpointHitFilter? filter) => filter switch
    {
        { Mode: BreakpointHitMode.Exactly } => $"exactly {filter.Count}",
        { Mode: BreakpointHitMode.AtLeast } => $"{filter.Count} or later",
        { Mode: BreakpointHitMode.Multiple } => $"every {filter.Count} hits",
        _ => null
    };

    private void ShowStop(CapturedStop stop, DateTimeOffset timestamp, long generation)
    {
        if (StopId != stop.StopId)
        {
            RetireImmediate();
        }
        _verifiedEntry = true;
        StopId = stop.StopId;
        Location = stop.Location;
        Frames = stop.Frames;
        _activeLocals = stop.Locals;
        DisplayFrame(ActiveFrame);
        var reason = stop.WasRunToCursor ? "Run to Cursor target reached" : stop.WasOwnedScriptBreakpoint ? "Verified workspace breakpoint"
            : stop.WasPauseRequested ? "Pause requested" : "Verified stop";
        var rule = stop.HitDetail is { } detail ? $" ({detail})" : string.Empty;
        RecordStop(stop, reason + rule, timestamp, generation);
        var headline = stop.WasRunToCursor ? reason : $"{reason} {stop.StopId}";
        SetPhase(Phase.Paused, "Paused", $"{headline}{rule}. Locals are captured values, not live evaluations.");
        RefreshWatchFrame();
    }

    private void DisplayFrame(Frame? selection, Local? preferredLocal = null)
    {
        var previousLocals = Locals;
        _selectedFrame = selection;
        var frame = selection ?? ActiveFrame;
        BindCapturedSource(frame);
        Locals = frame?.Locals ?? _activeLocals;
        ProjectVisibleLocals(preserveSelection: ReferenceEquals(previousLocals, Locals), preferredLocal);
    }

    private void Finish(ExecutionSummary summary)
    {
        _finishedRunCanRestart = _verifiedEntry && summary.DebugSourceError is null;
        ClearStop();
        if (summary.DebugSourceError is { Length: > 0 } sourceError)
        {
            SetPhase(Phase.Finished, "Could not verify source", sourceError);
        }
        else if (summary.WasStopped)
        {
            SetPhase(Phase.Finished, "Stopped", "The private PowerShell invocation was stopped.");
        }
        else
        {
            SetPhase(Phase.Finished, summary.Errors.Count == 0 ? "Completed" : "Completed with errors",
                !_verifiedEntry ? "No verified script stop was reported. See output." :
                $"{summary.OutputObjects.Count} outputs, {summary.Errors.Count} errors.");
        }
    }

    private void SetRunning(DebugResumeActionKind? action) =>
        SetPhase(action == DebugResumeActionKind.Stop ? Phase.Stopping : Phase.Running,
            action == DebugResumeActionKind.Stop ? "Stopping" : _pausePending ? "Pause pending" : "Running",
            action == DebugResumeActionKind.Stop ? "Waiting for PowerShell to stop." :
                _pausePending ? "Waiting for a PowerShell step. Pause does not interrupt a blocked native call." :
                "Detach lets the invocation continue without its debugger.");

    private void ClearStop()
    {
        RetireImmediate();
        StopId = null;
        Frames = [];
        _selectedFrame = null;
        Locals = _activeLocals = [];
        ProjectVisibleLocals(preserveSelection: false);
        Location = "No verified stop";
        BindCapturedSource(null);
        RefreshWatchFrame();
    }

    private void SetPhase(Phase phase, string status, string notice)
    {
        _phase = phase;
        if (phase != Phase.Running)
        {
            _pausePending = false;
        }
        if (phase == Phase.Finished)
        {
            _pendingHostPrompt = null;
        }
        _phaseStatus = status;
        _notice = notice;
    }

    private void Fail(string error)
    {
        ClearStop();
        SetPhase(Phase.Finished, "Could not debug script", error);
        Publish();
    }

    private void AppendLog(string text)
    {
        if (text.Length >= LogLimit)
        {
            _log.Clear();
            _log.Append(text.AsSpan(text.Length - LogLimit + 1));
        }
        else
        {
            _log.Append(text);
        }

        _log.Append('\n');
        if (_log.Length > LogLimit)
        {
            _log.Remove(0, _log.Length - LogLimit);
        }
    }

    private void Publish() => OnPropertyChanged(string.Empty);

    public ValueTask DisposeAsync() => new(_disposal ??= DisposeCoreAsync());

    private async Task DisposeCoreAsync()
    {
        _closing = true;
        if (Dispatcher.UIThread.CheckAccess())
        {
            BeginClose();
        }
        else
        {
            await Dispatcher.UIThread.InvokeAsync(BeginClose);
        }
        try
        {
            await _shutdown.CancelAsync().ConfigureAwait(false);
        }
        finally
        {
            try
            {
                await (_execution ?? Task.CompletedTask).ConfigureAwait(false);
            }
            finally
            {
                _shutdown.Dispose();
            }
        }

        void BeginClose()
        {
            _invocation = null;
            ClearStop();
            ResetStopHistory();
            if (_phase != Phase.Finished)
            {
                SetPhase(Phase.Finished, "Closing", "The workbench is releasing the private session.");
            }
            Publish();
        }
    }

    public sealed record Frame(long StopId, int Index, string Name, string Location, bool IsActive, OwnedSourceExcerpt? Excerpt,
        IReadOnlyList<Local> Locals, bool HasVerifiedLocalScope, string? SourcePath, int Line, int Column)
    {
        public string FunctionName => IsActive && Name.StartsWith("> ", StringComparison.Ordinal) ? Name[2..] : Name;
        public string FrameLabel => $"#{Index} {(FunctionName.Length == 0 ? "<script>" : FunctionName)}";
        public string SourceLabel => SourcePath is { Length: > 0 } path && Line > 0 ? $"{Path.GetFileName(path)}:{Line}" : "No source";
        public string SourceTip => SourcePath is { Length: > 0 } path && Line > 0 && Column > 0
            ? $"{path}:{Line}:{Column}" : SourcePath ?? "No captured file";
    }
    public sealed record Local(string Name, string Value, string Type)
    {
        public DebugVariableChange? Change { get; init; }
        public DebugCapturedLocalStructure? Structure { get; init; }
        internal DebugVariableInfo? CapturedVariable { get; init; }
        internal DebugVariableInfo? EditableValue =>
            CapturedVariable is { CanSetValue: true } or { CanEditCollection: true } ? CapturedVariable : null;
        public bool HasCapturedMembers => Structure is { Members.Count: > 0 };
        public bool HasChange => Change is not null;
        public bool HasPreviousValue => Change is { IsNew: false };
        public string? ChangeBadge => Change is null ? null : Change.IsNew ? "New" : "Changed";
        public string? ChangeDescription => HasChange ? $"{ChangeBadge} since previous stop" : null;
        public string? PreviousValueLabel => HasPreviousValue ? $"Previous value ({Change!.PreviousTypeName})" : null;
        public string? PreviousValue => Change?.PreviousDisplayValue;
    }
    private sealed record CapturedStop(
        long StopId, string Location, IReadOnlyList<Frame> Frames, IReadOnlyList<Local> Locals,
        bool WasOwnedScriptBreakpoint, bool WasPauseRequested, bool WasRunToCursor, string? HitDetail, DebuggerStopArchive.StopCapture Recording);
    public sealed record BreakpointCapture(IReadOnlyList<OwnedScriptBreakpoint> Breakpoints, Func<CancellationToken, Task<bool>> IsCurrent);
    private enum Phase { Ready, Reviewing, Starting, Paused, Running, Detached, Stopping, Finished }
}
