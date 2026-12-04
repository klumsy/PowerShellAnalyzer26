using System.Collections.ObjectModel;
using System.Collections;
using System.Globalization;
using System.Management.Automation;
using System.Management.Automation.Host;
using System.Management.Automation.Language;
using System.Management.Automation.Runspaces;
using System.Text.RegularExpressions;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession : IPowerShellSession, IRunspacePromptInfoSource
{
    private const string UnverifiedCallerScope = "PowerShell could not verify the selected caller's scope. Select the stopped frame to evaluate code.";

    private static readonly Regex AnsiSequenceRegex = new(@"\x1B\[[0-9;?]*[ -/]*[@-~]", RegexOptions.Compiled);
    private static readonly ObjectDisplayTextService CapturedOutputLabels = new();
    // These whole-line commands must reach the debugger without the caller-scope wrapper.
    private static readonly HashSet<string> NativeDebuggerResumeCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "c", "continue", "s", "stepInto", "v", "stepOver", "o", "stepOut", "q", "quit", "exit"
    };
    private static readonly JsonSerializerOptions HelpJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };
    private static long s_nextDebugStopId;
    private readonly SemaphoreSlim _executionGate = new(1, 1);
    private readonly object _pipelineSync = new();
    private readonly object _debugSync = new();
    private readonly object _consoleSync = new();
    private readonly Queue<IDebuggerRequest> _debugCommandQueue = new();
    private readonly object _breakpointSync = new();
    private readonly Dictionary<int, (BreakpointInfo Info, Breakpoint Native)> _breakpoints = new();
    private readonly StringBuilder _pendingConsoleLine = new();
    private List<string>? _capturedConsoleLines;
    private bool _suppressWatchHostOutput;
    private volatile bool _suppressInspectorBreakpoint;
    private readonly SessionPsHost _host;
    private readonly Runspace _runspace;
    private readonly SessionState _watchSessionState;
    private readonly IObjectInspectionService _objectInspection;
    private Dictionary<string, object?> _debugVariableValues = new(StringComparer.OrdinalIgnoreCase);
    private DebugStopInfo? _currentDebugStopInfo;
    private DebugStopInfo? _completionDebugStop;
    private volatile System.Management.Automation.PowerShell? _activePowerShell;
    private Guid? _activeForegroundExecutionId;
    private int _executionRequests;
    private long _executionRequestVersion;
    private System.Management.Automation.PowerShell? _pipelineStopRequested;
    private volatile ExecutionEventStream? _activeEventWriter;
    private readonly DebuggerLocalChangeTracker _debuggerLocalChanges = new();
    private volatile DebuggerEntry? _debuggerEntry;
    private volatile bool _wasStoppedInDebugger;
    private TaskCompletionSource<DebugResumeActionKind>? _debugResumeSource;
    private bool _isDebuggerStopped;
    private volatile bool _disposed;

    public PowerShellSession(string name, IObjectInspectionService? objectInspection = null)
        : this(name, objectInspection, preloadBundledManagement: false)
    {
    }

    internal PowerShellSession(string name, IObjectInspectionService? objectInspection, bool preloadBundledManagement)
    {
        Name = name;
        _objectInspection = objectInspection ?? new ObjectInspectionService();
        _host = new SessionPsHost(this);
        _runspace = RunspaceFactory.CreateRunspace(_host, InitialSessionState.CreateDefault2());
        AnalyzerRunspaces.Add(_runspace, this);
        _runspace.Open();
        _watchSessionState = InitializeInternalCommands(preloadBundledManagement);
        _runspace.Debugger.SetDebugMode(DebugModes.LocalScript);
        _runspace.Debugger.DebuggerStop += HandleDebuggerStop;
        _runspace.Debugger.BreakpointUpdated += HandleBreakpointUpdated;
    }

    public string Name { get; }

    public Guid? ActiveLocalRunspaceId => !_disposed && _runspace.RunspaceStateInfo.State == RunspaceState.Opened
        ? _runspace.InstanceId : null;

    internal Runspace NativeRunspace => _runspace;

    public Task<ChannelReader<SessionEvent>> ExecuteAsync(ExecutionRequest request, CancellationToken cancellationToken = default) =>
        ExecuteCoreAsync(request, ownedInvocation: null, cancellationToken);

    private async Task<ChannelReader<SessionEvent>> ExecuteCoreAsync(
        ExecutionRequest request, OwnedDebugInvocation? ownedInvocation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var pickerAttach = request.LocalRunspaceAttach;
        var processAttach = pickerAttach?.HostProcess is not null;
        if (pickerAttach is not null && (pickerAttach.InstanceId == Guid.Empty || pickerAttach.NativeId <= 0 ||
            request.Kind != ExecutionKind.Script || request.StartInDebugger || request.StepAtEntry || request.AddToHistory ||
            request.SourcePath is not null || ownedInvocation is not null))
        {
            throw new ArgumentException("Local attach requires an exact target and a dedicated controller invocation.", nameof(request));
        }
        if (request.StepAtEntry && request.Kind != ExecutionKind.File)
        {
            throw new ArgumentException("Stepping at entry requires a file execution.", nameof(request));
        }

        if (request.LineBreakpointTargets is { Count: > 0 } && request.Kind != ExecutionKind.File)
        {
            throw new ArgumentException("Source breakpoint bindings require a file execution.", nameof(request));
        }

        if (request.ExpectedSavedFileText is not null && (request.Kind != ExecutionKind.File || request.FileTextOverride is not null))
        {
            throw new ArgumentException("Saved file verification requires a native file execution.", nameof(request));
        }
        if (request.LineBreakpointTargets?.Any(target => target.ExactStatement) == true &&
            (!request.StartInDebugger || request.ExpectedSavedFileText is null && request.FileTextOverride is null))
            throw new ArgumentException("Statement breakpoint bindings require a verified editor debug launch.", nameof(request));

        if (request.ScriptLaunch is not null && (request.Kind != ExecutionKind.File || request.AddToHistory ||
            (request.ExpectedSavedFileText is null && request.FileTextOverride is null)))
        {
            throw new ArgumentException("Configured launches require verified script source and do not enter history.", nameof(request));
        }
        if (request.BreakOnErrors && (!request.StartInDebugger || request.Kind != ExecutionKind.File ||
            (request.ExpectedSavedFileText is null && request.FileTextOverride is null)))
        {
            throw new ArgumentException("Break on Errors requires a verified local script debug launch.", nameof(request));
        }

        if (request.CursorTarget is not null && (request.Kind != ExecutionKind.File || request.StepAtEntry ||
            (request.ExpectedSavedFileText is null && request.FileTextOverride is null)))
        {
            throw new ArgumentException("Run to Cursor requires a verified file source and no entry stop.", nameof(request));
        }

        if (request.DebugSelection is not null && (request.DebugSelection is not NativeDebugSelectionPlan selection ||
            selection.Source != request.FileTextOverride || selection.Path != request.SourcePath ||
            selection.SelectedText != request.ScriptText || !request.StartInDebugger || !request.StepAtEntry ||
            request.ScriptLaunch is not null || request.AddToHistory || ownedInvocation is not null))
            throw new ArgumentException("Debugging a selection requires its exact captured source and entry stop.", nameof(request));

        if (request.FileTextOverride is not null || request.ExpectedSavedFileText is not null ||
            request.StepAtEntry || request.LineBreakpointTargets is { Count: > 0 })
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(request.SourcePath);
        }
        var expectedDebugPath = request.ExpectedSavedFileText is null ? null : Path.GetFullPath(request.SourcePath!);
        if (request.DebugLaunchId is { } launchId &&
            (launchId == Guid.Empty || request.Kind != ExecutionKind.File || !request.StartInDebugger ||
                (expectedDebugPath is null && request.FileTextOverride is null) ||
                request.CursorTarget is not null || ownedInvocation is not null))
        {
            throw new ArgumentException("A restartable launch ID requires a verified local file or captured editor buffer.", nameof(request));
        }

        Task reservation;
        lock (_pipelineSync)
        {
            if (ownedInvocation is null)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (pickerAttach is not null && _executionRequests != 0)
            {
                throw new InvalidOperationException("The selected controller runspace is busy. Choose an idle workbench tab.");
            }
            if (ownedInvocation is not null)
            {
                AdmitOwnedDebugInvocation(ownedInvocation);
                if (cancellationToken.IsCancellationRequested)
                {
                    RetireOwnedDebugInvocation(ownedInvocation);
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }
            else
            {
                RetirePreparedOwnedDebugInvocation();
            }
            reservation = _executionGate.WaitAsync(cancellationToken);
            _executionRequests++;
            _executionRequestVersion++;
        }
        try
        {
            await reservation.ConfigureAwait(false);
        }
        catch
        {
            lock (_pipelineSync)
            {
                _executionRequests--;
                RetireOwnedDebugInvocation(ownedInvocation);
            }
            throw;
        }
        lock (_pipelineSync)
        {
            if (_disposed)
            {
                _executionRequests--;
                RetireOwnedDebugInvocation(ownedInvocation);
                _executionGate.Release();
                throw new ObjectDisposedException(nameof(PowerShellSession));
            }
        }

        var events = new ExecutionEventStream();

        var errors = new List<string>();
        var powerShell = System.Management.Automation.PowerShell.Create();
        _tracepointHits = 0;
        powerShell.Runspace = _runspace;
        // Record the submitted source, not the wrapper used for formatting and debugging.
        powerShell.HistoryString = request.ScriptText;
        var isParagraph = request.Kind == ExecutionKind.Paragraph;
        var editorSourcePath = request is
        {
            Kind: ExecutionKind.Script, SourcePath: { } sourcePath, FileTextOverride: null, ExpectedSavedFileText: null,
            StartInDebugger: false, StepAtEntry: false, BreakOnErrors: false, ScriptLaunch: null
        } && Path.IsPathFullyQualified(sourcePath) ? sourcePath : null;
        // Interactive input must see the original runspace status and parse as its own script,
        // not after a generated assignment inside a dot-sourced block.
        var directSource = isParagraph || request is
        {
            Kind: ExecutionKind.SingleLine or ExecutionKind.Selection or ExecutionKind.Region,
            FileTextOverride: null, ExpectedSavedFileText: null, StartInDebugger: false, StepAtEntry: false
        };
        var wrapper = pickerAttach is not null ? null : directSource ?
            new ExecutionWrapper(request.ScriptText, 0, request.ScriptText.Length, false) : BuildExecutionScript(request, editorSourcePath is not null);
        if (!isParagraph && wrapper is not null)
        {
            powerShell.AddScript(wrapper.Script, useLocalScope: request.ExpectedSavedFileText is not null ||
                request.ScriptLaunch is not null || request.BreakOnErrors || request.DebugSelection is not null);
        }

        void CaptureOutput(PSObject? item) =>
            events.PublishData(new CapturedOutputEvent(item, DateTimeOffset.UtcNow));

        var stopped = false;
        ResetPendingConsoleBuffer();
        var errorBody = wrapper is not null && wrapper.Script.AsSpan(wrapper.BodyStart, wrapper.BodyEnd - wrapper.BodyStart)
            .SequenceEqual(request.ScriptText) && request.FileTextOverride is null && request.ExpectedSavedFileText is null
            ? request.ScriptText : null;
        var errorCapture = new RuntimeErrorCapture(wrapper?.Script, wrapper?.BodyStart ?? 0, errorBody,
            request.Kind == ExecutionKind.Script ? request.SourcePath : null);

        powerShell.Streams.Error.DataAdded += (_, eventArgs) =>
        {
            var record = powerShell.Streams.Error[eventArgs.Index];
            if (processAttach && ReferenceEquals(_pipelineStopRequested, powerShell) &&
                (record.Exception is PipelineStoppedException || record.CategoryInfo.Reason == nameof(PipelineStoppedException)))
                return;
            var text = record.ToString();
            if (events.PublishData(new ErrorReceivedEvent(text, DateTimeOffset.UtcNow) { Snapshot = errorCapture.Capture(record, text) }))
                errors.Add(text);
        };

        powerShell.Streams.Warning.DataAdded += (_, eventArgs) =>
        {
            var record = powerShell.Streams.Warning[eventArgs.Index];
            events.PublishData(new WarningReceivedEvent(record.Message, DateTimeOffset.UtcNow));
        };

        powerShell.Streams.Verbose.DataAdded += (_, eventArgs) =>
        {
            var record = powerShell.Streams.Verbose[eventArgs.Index];
            events.PublishData(new VerboseReceivedEvent(record.Message, DateTimeOffset.UtcNow));
        };

        powerShell.Streams.Debug.DataAdded += (_, eventArgs) =>
        {
            var record = powerShell.Streams.Debug[eventArgs.Index];
            events.PublishData(new DebugReceivedEvent(record.Message, DateTimeOffset.UtcNow));
        };

        powerShell.Streams.Information.DataAdded += (_, eventArgs) =>
        {
            var record = powerShell.Streams.Information[eventArgs.Index];
            var text = SensitiveOutputDisplay.GetMarker(record.MessageData) ?? record.MessageData?.ToString() ?? string.Empty;
            events.PublishData(new InformationReceivedEvent(text, DateTimeOffset.UtcNow));
        };

        powerShell.Streams.Progress.DataAdded += (_, eventArgs) =>
        {
            var record = powerShell.Streams.Progress[eventArgs.Index];
            events.PublishData(new ProgressUpdatedEvent(
                new ProgressUpdate(
                    record.ActivityId,
                    record.Activity,
                    record.StatusDescription,
                    record.PercentComplete,
                    record.SecondsRemaining,
                    record.RecordType == ProgressRecordType.Completed)
                {
                    ParentActivityId = record.ParentActivityId,
                    CurrentOperation = record.CurrentOperation
                },
                DateTimeOffset.UtcNow));
        };

        WriteEvent(events, new ExecutionStartedEvent(request.DisplayName ?? request.Kind.ToString(), DateTimeOffset.UtcNow));

        var lockDuringAuthorization = OperatingSystem.IsWindows() && expectedDebugPath is not null;
        var debuggerEntry = request.StepAtEntry || lockDuringAuthorization
            ? new DebuggerEntry(wrapper!.Script,
                request.StepAtEntry, lockDuringAuthorization ? expectedDebugPath : null)
            : null;
        var hostInteraction = request.AllowHostInteraction && !processAttach
            ? new HostInteraction(events, cancellationToken, ownedInvocation?.Lease) : null;
        lock (_pipelineSync)
        {
            if (ownedInvocation is not null)
            {
                lock (_debugSync)
                {
                    ownedInvocation.Pipeline = powerShell;
                    ownedInvocation.OwnerCancellation = cancellationToken;
                    _activeOwnedDebugInvocation = ownedInvocation;
                }
            }
            _activeEventWriter = events;
            _activePowerShell = powerShell;
            _activeForegroundExecutionId = ownedInvocation is null && pickerAttach is null && request is
                { StartInDebugger: false, StepAtEntry: false, DebugLaunchId: null, DebugSelection: null }
                ? request.ForegroundExecutionId : null;
            _activeDebugLaunchId = request.DebugLaunchId;
            _hostInteraction = hostInteraction;
            _activeExecutionWrapper = wrapper;
            _debuggerEntry = debuggerEntry;
            _wasStoppedInDebugger = false;
        }

        // Keep preview generation out of the runspace's execution context (ETS can invoke script code).
        _ = Task.Run(() => ProjectExecutionEventsAsync(events, request.CaptureOutputHistory && pickerAttach is null && !processAttach));
        _ = Task.Run(() =>
        {
            IReadOnlyList<BreakpointInfo>? previousBindings = null;
            string? selectionBindingPath = null;
            string? debugSourceError = null;
            LaunchLocation? launchLocation = null;
            var pickerAttachReserved = false;
            Runspace? processBridge = null;
            using var processOutput = processAttach ? new PSDataCollection<PSObject>() : null;
            try
            {
                _host.SetOutputColumns(request.ConsoleOutputColumns);
                using var entryCancellation = debuggerEntry is null ? default :
                    cancellationToken.Register(() => TryStopDebuggerEntry(debuggerEntry));
                using var hostCancellation = hostInteraction is null ? default :
                    cancellationToken.Register(() => CancelHostInteraction(hostInteraction));

                if (pickerAttach is not null)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!PickerAttachReservations.TryAdd(pickerAttach.InstanceId, 0))
                    {
                        throw new InvalidOperationException("This runspace already has a pending or active attach.");
                    }
                    pickerAttachReserved = true;
                    if (processAttach)
                    {
                        processBridge = PrepareProcessAttach(powerShell, pickerAttach, cancellationToken);
                        processOutput!.DataAdded += (_, _) =>
                        {
                            foreach (var item in processOutput.ReadAll()) CaptureOutput(item);
                        };
                    }
                    else
                    {
                        var target = ResolvePickerAttachTarget(pickerAttach);
                        _activePickerAttachTarget = target;
                        powerShell.AddCommand(AttachNativeRunspace)
                            .AddParameter(nameof(Microsoft.PowerShell.Commands.DebugRunspaceCommand.Runspace), target)
                            .AddParameter("Confirm", false).AddParameter("WhatIf", false);
                    }
                }
                else if (isParagraph)
                {
                    if (request.ParagraphInvocationPlan is null)
                    {
                        powerShell.AddScript(request.ScriptText, useLocalScope: false);
                    }
                    else if (request.ParagraphInvocationPlan is NativeParagraphInvocationPlan plan &&
                        string.Equals(plan.Text, request.ScriptText, StringComparison.Ordinal))
                    {
                        powerShell.AddCommand(new CmdletInfo("Invoke-Command", typeof(Microsoft.PowerShell.Commands.InvokeCommandCommand)))
                            .AddParameter("ScriptBlock", plan.Script.GetScriptBlock()).AddParameter("NoNewScope");
                    }
                    else
                    {
                        throw new InvalidOperationException("The paragraph no longer matches its parsed command context.");
                    }
                }
                else if (editorSourcePath is not null)
                {
                    if (LaunchCanceled())
                    {
                        stopped = true;
                        return;
                    }
                    powerShell.AddArgument(CompileEditorScript(request.ScriptText, editorSourcePath));
                }

                RunToCursorRequest? cursorTarget = null;
                if (request.CursorTarget is { } cursor)
                {
                    var source = (request.FileTextOverride ?? request.ExpectedSavedFileText)!;
                    var column = ResolveRunToCursorColumn(source, cursor.Line, cursor.Column) ??
                        throw new DebugSourceVerificationException("Run to Cursor needs an executable statement in the script.");
                    cursorTarget = new(0, Path.GetFullPath(request.SourcePath!), source, cursor.Line, column);
                }

                if (request.FileTextOverride is not null)
                {
                    if (request.DebugSelection is NativeDebugSelectionPlan selectedSource)
                    {
                        powerShell.AddArgument(((ScriptBlockAst)selectedSource.Script.Copy()).GetScriptBlock());
                    }
                    else
                    {
                        // Keep the saved file's identity for breakpoint binding and $PSScriptRoot.
                        var ast = Parser.ParseInput(request.FileTextOverride, request.SourcePath!, out _, out var parseErrors);
                        if (parseErrors.Length > 0) throw new ParseException(parseErrors);
                        powerShell.AddArgument(ast.GetScriptBlock());
                    }
                }
                else if (request.ExpectedSavedFileText is not null)
                {
                    if (lockDuringAuthorization)
                    {
                        debuggerEntry!.SourceLease = OpenDebugSourceLease(expectedDebugPath!);
                    }
                    powerShell.AddArgument(CaptureVerifiedDebugSource(expectedDebugPath!, request.ExpectedSavedFileText));
                }
                if (request.ScriptLaunch is { } scriptLaunch)
                {
                    AddLaunchArguments(powerShell, scriptLaunch);
                    if (scriptLaunch.WorkingDirectory is { } directory)
                    {
                        if (!Directory.Exists(directory))
                            throw new InvalidOperationException("The script working directory no longer exists or is inaccessible.");
                        launchLocation = CaptureLaunchLocation();
                        SetLaunchLocation("FileSystem::" + directory);
                    }
                }
                if (wrapper?.ErrorPolicy is { } errorPolicy)
                    powerShell.AddArgument(errorPolicy);

                // Add by type, without registering a command in the user's runspace.
                if (!processAttach)
                    powerShell.AddCommand(CapturePipelineOutputCommand.CommandInfo)
                        .AddParameter(nameof(CapturePipelineOutputCommand.Capture), (Action<PSObject?>)CaptureOutput)
                        .AddCommand("Microsoft.PowerShell.Core\\Out-Default");

                var ownedBreakpointLocations = ResolveOwnedScriptBreakpoints(ownedInvocation);
                // The cancellation callback also takes _pipelineSync. Read the token directly
                // after native setup, since a synchronous breakpoint observer can hold this lock.
                bool LaunchCanceled() => _disposed || ReferenceEquals(_pipelineStopRequested, powerShell) ||
                    (ownedInvocation is not null && OwnedLaunchDisposalRequested) ||
                    cancellationToken.IsCancellationRequested || debuggerEntry?.StopRequested == true ||
                    powerShell.InvocationStateInfo.State == PSInvocationState.Stopped;

                IAsyncResult asyncResult;
                lock (_pipelineSync)
                {
                    if (LaunchCanceled())
                    {
                        stopped = true;
                        return;
                    }

                    if (request.LineBreakpointTargets is { Count: > 0 } targets)
                    {
                        if (request.FileTextOverride is not null)
                        {
                            previousBindings = CaptureTrackedLineBindings(targets);
                        }
                        else if (targets.Any(target => target.ExactStatement))
                        {
                            previousBindings = CaptureTrackedLineBindings(targets.Where(target => target.ExactStatement).ToArray());
                        }
                        BindTrackedLineBreakpoints(request.SourcePath!, targets);
                    }

                    if (request.DebugSelection is NativeDebugSelectionPlan debugSelection)
                    {
                        NativeDebugSelectionBinding.RequeueBreakpoints(_runspace.Debugger, debugSelection.Path);
                        selectionBindingPath = debugSelection.Path;
                    }

                    if (cursorTarget is not null && !TryInstallRunToCursorBreakpoint(cursorTarget))
                    {
                        throw new DebugSourceVerificationException("PowerShell could not bind a temporary breakpoint at the cursor.");
                    }

                    if (ownedInvocation is not null)
                    {
                        InstallOwnedScriptBreakpoints(ownedInvocation, ownedBreakpointLocations);
                    }

                    if (LaunchCanceled())
                    {
                        stopped = true;
                        return;
                    }

                    if (debuggerEntry is not null)
                    {
                        _runspace.Debugger.SetDebuggerStepMode(true);
                    }

                    if (LaunchCanceled() || (ownedInvocation is not null && !TryCommitOwnedLaunch(ownedInvocation, cancellationToken)))
                    {
                        stopped = true;
                        return;
                    }
                    if (_activePickerAttachTarget is { } target && !IsAvailableAttachTarget(target))
                    {
                        throw new InvalidOperationException("The selected runspace changed before the debugger could attach.");
                    }

                    var settings = new PSInvocationSettings { AddToHistory = request.AddToHistory };
                    asyncResult = processOutput is null
                        ? powerShell.BeginInvoke<PSObject>(null, settings, null, null)
                        : powerShell.BeginInvoke<PSObject, PSObject>(null, processOutput, settings, null, null);
                }

                if (processBridge is not null)
                    WriteEvent(events, new InformationReceivedEvent(
                        $"Attaching to PowerShell process {pickerAttach!.HostProcess!.ProcessId}. Waiting for a PowerShell statement.", DateTimeOffset.UtcNow));
                using var processCancellation = processBridge is null ? default : cancellationToken.Register(
                    () => _ = StopAsync());
                if (_activePickerAttachTarget is { } attachTarget)
                {
                    ArmPickerBreakWhenAttached(powerShell, asyncResult, attachTarget, entry => WriteEvent(events, entry));
                }
                powerShell.EndInvoke(asyncResult);
                stopped = events.DataAdmissionStopped || processAttach && ReferenceEquals(_pipelineStopRequested, powerShell);
            }
            catch (PipelineStoppedException)
            {
                stopped = true;
            }
            catch (OperationCanceledException) when (processAttach && cancellationToken.IsCancellationRequested)
            {
                stopped = true;
            }
            catch (DebugSourceVerificationException error)
            {
                debugSourceError = error.Message;
                errors.Add(error.Message);
                WriteEvent(events, new ErrorReceivedEvent(error.Message, DateTimeOffset.UtcNow));
            }
            catch (RuntimeException runtimeException)
            {
                if (processAttach && ReferenceEquals(_pipelineStopRequested, powerShell) &&
                    (powerShell.InvocationStateInfo.State == PSInvocationState.Stopped ||
                        runtimeException.ErrorRecord?.CategoryInfo.Reason == nameof(PipelineStoppedException)))
                    stopped = true;
                else
                {
                    errors.Add(runtimeException.Message);
                    WriteEvent(events, new ErrorReceivedEvent(runtimeException.Message, DateTimeOffset.UtcNow)
                    {
                        Snapshot = errorCapture.Capture(runtimeException.ErrorRecord, runtimeException.Message)
                    });
                }
            }
            catch (Exception exception)
            {
                errors.Add(exception.Message);
                WriteEvent(events, new ErrorReceivedEvent(exception.Message, DateTimeOffset.UtcNow));
            }
            finally
            {
                _host.SetOutputColumns(null);
                lock (_pipelineSync)
                {
                    if (pickerAttachReserved)
                    {
                        DisarmPickerAttachBreak();
                        _activePickerAttachTarget = null;
                        _activeProcessAttachBridge = null;
                        PickerAttachReservations.TryRemove(pickerAttach!.InstanceId, out _);
                    }
                    // Retire the invocation before resetting stepping so a delayed pause worker
                    // cannot re-arm it between here and the next execution.
                    _activePowerShell = null;
                    _activeForegroundExecutionId = null;
                    _activeDebugLaunchId = null;
                    _hostInteraction?.Retire();
                    _hostInteraction = null;
                    RetireOwnedDebugInvocation(ownedInvocation);
                    _executionRequests--;
                }
                debuggerEntry?.ReleaseSourceLease();
                ClearRunToCursorBreakpoint();
                if (ownedInvocation is not null)
                {
                    try
                    {
                        ClearOwnedScriptBreakpoints(ownedInvocation);
                    }
                    catch (Exception error)
                    {
                        errors.Add(error.Message);
                        WriteEvent(events, new ErrorReceivedEvent(error.Message, DateTimeOffset.UtcNow));
                    }
                }
                var resetError = ownedInvocation?.UsedLocalPause == true
                    ? OwnedDebuggerLocalPause.Disarm(_runspace.Debugger, ownedInvocation.PauseStepOutPending) : ResetDebuggerStepping();
                if (resetError is not null)
                {
                    var message = $"Could not reset debugger stepping: {resetError}";
                    errors.Add(message);
                    WriteEvent(events, new ErrorReceivedEvent(message, DateTimeOffset.UtcNow));
                }

                if (selectionBindingPath is not null)
                {
                    try
                    {
                        NativeDebugSelectionBinding.RequeueBreakpoints(_runspace.Debugger, selectionBindingPath);
                    }
                    catch (Exception error)
                    {
                        errors.Add(error.Message);
                        WriteEvent(events, new ErrorReceivedEvent(error.Message, DateTimeOffset.UtcNow));
                    }
                }

                if (previousBindings is not null)
                {
                    try
                    {
                        RestoreTrackedLineBindings(previousBindings);
                    }
                    catch (Exception error)
                    {
                        errors.Add(error.Message);
                        WriteEvent(events, new ErrorReceivedEvent(error.Message, DateTimeOffset.UtcNow));
                    }
                }

                if (launchLocation is { } previousLocation)
                {
                    try
                    {
                        if (previousLocation.FileSystem != previousLocation.Current)
                            SetLaunchLocation(previousLocation.FileSystem);
                        SetLaunchLocation(previousLocation.Current);
                    }
                    catch (Exception error)
                    {
                        var message = $"Could not restore the PowerShell working location: {error.Message}";
                        errors.Add(message);
                        WriteEvent(events, new ErrorReceivedEvent(message, DateTimeOffset.UtcNow));
                    }
                }

                FlushPendingConsoleBuffer();

                if (ownedInvocation?.SourceVerificationError is { } sourceError)
                {
                    debugSourceError = sourceError;
                    errors.Add(sourceError);
                }
                WriteEvent(events, new PipelineFinishedEvent(request.ScriptText,
                    stopped || _wasStoppedInDebugger, errors.AsReadOnly(), DateTimeOffset.UtcNow, debugSourceError));
                events.Complete();
                lock (_pipelineSync)
                {
                    lock (_debugSync)
                    {
                        if (ReferenceEquals(_pipelineStopRequested, powerShell))
                        {
                            _pipelineStopRequested = null;
                        }
                        _debuggerPauseRequested = false;
                    }
                    _activeExecutionWrapper = null;
                    _debuggerEntry = null;
                }

                try
                {
                    powerShell.Dispose();
                    if (processBridge is not null)
                    {
                        processBridge.Debugger.DebuggerStop -= HandleDebuggerStop;
                        processBridge.Dispose();
                    }
                }
                finally
                {
                    _debuggerLocalChanges.Reset();
                    if (ReferenceEquals(_activeEventWriter, events))
                        _activeEventWriter = null;
                    _executionGate.Release();
                }
            }
        });

        return events.Reader;
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_disposed && _activeProcessAttachBridge is not null && _completionDebugStop is { } current)
            return DetachProcessOrStopControllerAsync(current, cancellationToken);

        return StopControllerAsync();
    }

    private async Task DetachProcessOrStopControllerAsync(DebugStopInfo stop, CancellationToken cancellationToken)
    {
        if (!await TryDetachDebuggerAsync(stop, cancellationToken).ConfigureAwait(false))
            await StopControllerAsync().ConfigureAwait(false);
    }

    private Task StopControllerAsync()
    {
        System.Management.Automation.PowerShell? activePipeline;
        lock (_pipelineSync)
        {
            _hostInteraction?.Retire();
            _activeEventWriter?.StopDataAdmission();
            if (_debuggerEntry is { } entry)
            {
                entry.StopRequested = true;
            }
            lock (_debugSync)
            {
                if (_activeProcessAttachBridge is null && _debugResumeSource?.TrySetResult(DebugResumeActionKind.Stop) == true)
                {
                    InterruptWorkbenchCompletionOnResume();
                    return Task.CompletedTask;
                }
                activePipeline = _pipelineStopRequested = _activePowerShell;
                if (_activeProcessAttachBridge is not null)
                    _debugResumeSource?.TrySetResult(DebugResumeActionKind.Continue);
            }
        }

        if (activePipeline is null)
        {
            return Task.CompletedTask;
        }

        return StopPipelineAsync(activePipeline);
    }

    private Task StopPipelineAsync(System.Management.Automation.PowerShell activePipeline) => Task.Run(() =>
    {
        IAsyncResult? stop = null;
        lock (_pipelineSync)
        {
            if (ReferenceEquals(_activePowerShell, activePipeline))
            {
                _activeEventWriter?.StopDataAdmission();
                DisarmPendingPauseBeforeStop();
                stop = activePipeline.BeginStop(null, null);
            }
        }

        if (stop is not null)
        {
            activePipeline.EndStop(stop);
        }
    });

    private bool TryStopDebuggerEntry(DebuggerEntry expectedEntry)
    {
        lock (_pipelineSync)
        {
            if (_debuggerEntry is not { } entry || _activePowerShell is not { } pipeline ||
                !ReferenceEquals(expectedEntry, entry))
            {
                return false;
            }

            entry.StopRequested = true;
            _activeEventWriter?.StopDataAdmission();
            lock (_debugSync)
            {
                _pipelineStopRequested = pipeline;
                if (_debugResumeSource?.TrySetResult(DebugResumeActionKind.Stop) == true)
                {
                    InterruptWorkbenchCompletionOnResume();
                    return true;
                }
            }

            if (pipeline.InvocationStateInfo.State == PSInvocationState.Running)
            {
                // Do not wait here: a debugger stop may be entering the handler on the pipeline thread.
                DisarmPendingPauseBeforeStop();
                pipeline.BeginStop(null, null);
            }

            return true;
        }
    }

    public Task<IReadOnlyList<ParseIssue>> ParseAsync(string scriptText, CancellationToken cancellationToken = default) =>
        PowerShellScriptParseService.ParseOnWorkerAsync(scriptText, cancellationToken);

    public Task<IReadOnlyList<CompletionItem>> CompleteAsync(
        string scriptText,
        int cursorIndex,
        CancellationToken cancellationToken = default) =>
        CompleteAsync(scriptText, cursorIndex, editor: false, cancellationToken);

    public Task<IReadOnlyList<CompletionItem>> CompleteEditorAsync(
        string scriptText,
        int cursorIndex,
        CancellationToken cancellationToken = default) =>
        CompleteAsync(scriptText, cursorIndex, editor: true, cancellationToken);

    public Task<IReadOnlyList<CompletionItem>> CompleteEditorAsync(
        WorkspaceCompletionRequest request, CancellationToken cancellationToken = default) =>
        CompleteAsync(request.Caller.Text, request.CaretOffset, editor: true, cancellationToken, request);

    public Task<IReadOnlyList<CompletionItem>> CompleteDraftIndexAsync(string text, int caret,
        CancellationToken cancellationToken = default) => Task.Run<IReadOnlyList<CompletionItem>>(async () =>
    {
        if (_isDebuggerStopped) return [];
        await _executionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_isDebuggerStopped) return [];
            var source = PowerShellScriptParseService.MaskWorkspaceModulePreamble(text);
            return DraftObjectMemberCompletion.CompleteIndex(source, caret, HasLiveDraftVariable, cancellationToken) ?? [];
        }
        finally
        {
            _executionGate.Release();
        }
    }, cancellationToken);

    private bool HasLiveDraftVariable(VariablePath path) => _watchSessionState.PSVariable.Get(path.UserPath) is not null;

    private Task<IReadOnlyList<CompletionItem>> CompleteAsync(
        string scriptText,
        int cursorIndex,
        bool editor,
        CancellationToken cancellationToken,
        WorkspaceCompletionRequest? workspace = null)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // The gate can be acquired synchronously, so it does not by itself move completion off the caller's thread.
        return Task.Run(() => CompleteInternalAsync(scriptText, cursorIndex, editor, cancellationToken, workspace), cancellationToken);
    }

    public async Task<IReadOnlyList<CompletionItem>> CompletePausedDebuggerAsync(
        DebugStopInfo stop,
        string scriptText,
        int cursorIndex,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stop);
        ArgumentNullException.ThrowIfNull(scriptText);
        ArgumentOutOfRangeException.ThrowIfNegative(cursorIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(cursorIndex, scriptText.Length);
        cancellationToken.ThrowIfCancellationRequested();

        DebuggerRequest<IReadOnlyList<CompletionItem>> request;
        lock (_debugSync)
        {
            if (!IsCompletionStopCurrentLocked(stop))
            {
                return [];
            }

            _pausedSignatureRevision++;
            request = new(CompleteDraft, cancellationToken);
            _debugCommandQueue.Enqueue(request);
        }

        try
        {
            var items = await request.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return IsCompletionStopCurrent(stop) ? items : [];
        }
        catch (InvalidOperationException) when (!IsCompletionStopCurrent(stop))
        {
            // The stop loop discarded the queued request on resume.
            return [];
        }

        IReadOnlyList<CompletionItem> CompleteDraft()
        {
            if (!IsCompletionStopCurrent(stop) || _attachedStopDebugger is not null)
            {
                return [];
            }

            if (PausedIndexKeySlice.TryCreateConsoleSlot(scriptText, cursorIndex) is not { } key)
            {
                return CompleteWorkbenchAtStop(stop, cancellationToken, track =>
                    CompleteInDebugger(scriptText, cursorIndex, cancellationToken, trackCommand: track, trackNamedCommand: true));
            }

            return stop is { ActiveFrameIndex: 0, IsAttachedRunspace: false } &&
                stop.CallStack.FirstOrDefault() is { Index: 0, HasVerifiedLocalScope: true, IsHostInfrastructure: false } &&
                IsCompletionStopCurrent(stop) ? CapturePausedIndexKeys(key, cancellationToken) : [];
        }
    }

    private bool IsCompletionStopCurrent(DebugStopInfo stop)
    {
        lock (_debugSync)
        {
            return IsCompletionStopCurrentLocked(stop);
        }
    }

    private bool IsCompletionStopCurrentLocked(DebugStopInfo stop) =>
        _activeOwnedDebugInvocation is null && ReferenceEquals(_completionDebugStop, stop) && _debugResumeSource?.Task.IsCompleted == false;

    private const string StoredCompletionReceiver = "${__psaStoredCompletionReceiver}";

    private IReadOnlyList<CompletionItem> CompleteInDebugger(string scriptText, int cursorIndex, CancellationToken cancellationToken,
        object? storedReceiver = null, Func<string?, bool>? trackCommand = null, bool trackNamedCommand = false)
    {
        return SplatVariableCompletion.Complete(scriptText, cursorIndex, Complete, cancellationToken) ?? Complete(scriptText, cursorIndex);

        IReadOnlyList<CompletionItem> Complete(string text, int caret) =>
            CompleteInDebuggerCore(text, caret, cancellationToken, storedReceiver, trackCommand, trackNamedCommand);
    }

    private IReadOnlyList<CompletionItem> CompleteInDebuggerCore(string scriptText, int cursorIndex, CancellationToken cancellationToken,
        object? storedReceiver, Func<string?, bool>? trackCommand, bool trackNamedCommand)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_attachedStopDebugger is not null)
        {
            // The attached runspace owns its completers and breakpoint configuration.
            return [];
        }

        // Match SDK debugger completion: the draft is an argument, never a debugger command or script.
        PSCommand command;
        if (storedReceiver is null && (trackCommand is null || trackNamedCommand))
        {
            // A wrapper would create a new $local: scope. The unique command string
            // identifies the nested pipeline without changing the SDK's frame binding.
            var commandName = trackCommand is null ? "TabExpansion2" : new string("TabExpansion2".AsSpan());
            if (trackCommand?.Invoke(commandName) == true)
                return [];

            command = new PSCommand().AddCommand(commandName)
                .AddParameter("inputScript", scriptText)
                .AddParameter("cursorColumn", cursorIndex);
        }
        else
        {
            var script = new string(("param(" + StoredCompletionReceiver + ", $completionText, $completionCaret) " +
                "TabExpansion2 -inputScript $completionText -cursorColumn $completionCaret").AsSpan());
            if (trackCommand?.Invoke(script) == true)
            {
                return [];
            }
            command = new PSCommand().AddScript(script, useLocalScope: true).AddArgument(storedReceiver)
                .AddArgument(scriptText).AddArgument(cursorIndex);
        }
        using var output = new PSDataCollection<PSObject>();
        try
        {
            RunWithoutBreakpoints(() => _runspace.Debugger.ProcessCommand(command, output));
            if (output.Count != 1 || output[0].BaseObject is not CommandCompletion completion)
            {
                return [];
            }

            var items = ProjectCompletions(completion);
            MarkArgumentCompletionBoundaries(scriptText, cursorIndex, items, cancellationToken);
            return items;
        }
        catch (RuntimeException)
        {
            return [];
        }
        finally
        {
            trackCommand?.Invoke(null);
        }
    }

    public async Task<HelpContent> GetHelpAsync(string commandName, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (commandName.StartsWith(PowerShellProviderTopics.Prefix, StringComparison.OrdinalIgnoreCase))
            return await ReadProviderHelpAsync(commandName, cancellationToken).ConfigureAwait(false);

        var conceptUri = PowerShellConceptTopics.GetReferenceUri(commandName);
        var values = await InvokeObjectsAsync(BuildStructuredHelpScript(commandName, conceptUri is not null), cancellationToken,
            gateTimeout: TimeSpan.FromMilliseconds(250)).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (values.Count == 0 && conceptUri is not null)
            return PowerShellConceptTopics.MissingLocalReference(commandName, conceptUri);
        var json = string.Join(Environment.NewLine, values.Select(static item => item?.ToString()));

        var help = JsonSerializer.Deserialize<HelpContent>(json, HelpJsonOptions)
            ?? throw new InvalidOperationException($"Failed to deserialize structured help for '{commandName}'.");

        var normalized = NormalizeHelpContent(help, commandName);
        return conceptUri is null ? normalized : normalized with
        {
            CommandType = "Concept",
            OnlineHelpUri = normalized.OnlineHelpUri ?? (PowerShellConceptTopics.Suggested.Any(topic =>
                string.Equals(topic.Name, commandName, StringComparison.OrdinalIgnoreCase)) ? conceptUri : null),
            IsPartialLocalHelp = false
        };
    }

    private SessionState InitializeInternalCommands(bool preloadBundledManagement)
    {
        using var powerShell = System.Management.Automation.PowerShell.Create();
        powerShell.Runspace = _runspace;
        if (preloadBundledManagement) LoadBundledManagementModule(powerShell);
        powerShell.AddScript(BuildInternalCommandBootstrap(), useLocalScope: false);
        powerShell.Invoke();
        powerShell.Commands.Clear();
        powerShell.AddScript("$ExecutionContext.SessionState", useLocalScope: false);
        return (SessionState)powerShell.Invoke().Single().BaseObject;
    }

    private static void LoadBundledManagementModule(System.Management.Automation.PowerShell powerShell)
    {
        const string module = "Microsoft.PowerShell.Management";
        if (Path.GetDirectoryName(typeof(PSObject).Assembly.Location) is not { Length: > 0 } sdkDirectory) return;
        var manifest = Path.Combine(sdkDirectory, "Modules", module, module + ".psd1");
        if (!File.Exists(manifest)) return;

        // Use the host's SDK bundle, not a similarly named module on PSModulePath.
        powerShell.AddCommand("Microsoft.PowerShell.Core\\Import-Module").AddParameter("Name", manifest)
            .AddParameter("ErrorAction", ActionPreference.SilentlyContinue);
        try { powerShell.Invoke(); }
        catch (RuntimeException) { /* The host can still run without an available loader binding. */ }
        finally
        {
            powerShell.Commands.Clear();
            powerShell.Streams.Error.Clear();
        }
    }

    private static string BuildInternalCommandBootstrap()
    {
        return """
        function global:Prompt {
            'PSA26>'
        }

        function global:Invoke-PSAClearHost {
            $rawUi = $Host.UI.RawUI
            $fill = [System.Management.Automation.Host.BufferCell]::new(' ', $rawUi.ForegroundColor, $rawUi.BackgroundColor, [System.Management.Automation.Host.BufferCellType]::Complete)
            $rectangle = [System.Management.Automation.Host.Rectangle]::new(0, 0, $rawUi.BufferSize.Width - 1, $rawUi.BufferSize.Height - 1)
            $rawUi.SetBufferContents($rectangle, $fill)
            $rawUi.CursorPosition = [System.Management.Automation.Host.Coordinates]::new(0, 0)
        }

        Set-Alias clear-host Invoke-PSAClearHost -Scope Global -ErrorAction SilentlyContinue
        Set-Alias cls Invoke-PSAClearHost -Scope Global -ErrorAction SilentlyContinue

        function global:Format-PSAHtmlDocument {
            [CmdletBinding()]
            param(
                [Parameter(Mandatory = $true)]
                [string]$Title,

                [Parameter(Mandatory = $true)]
                [string]$BodyHtml
            )

            @(
                '<!DOCTYPE html>'
                '<html lang="en">'
                '<head>'
                '  <meta charset="utf-8" />'
                "  <title>$Title</title>"
                '  <style>'
                "    body { font-family: 'Segoe UI', sans-serif; margin: 0; padding: 18px; background: #f3f4f6; color: #111827; }"
                '    .surface { max-width: 1100px; margin: 0 auto; background: white; border: 1px solid #d1d5db; border-radius: 10px; overflow: hidden; }'
                '    header { padding: 14px 18px; border-bottom: 1px solid #e5e7eb; background: #f9fafb; }'
                '    h1 { margin: 0; font-size: 20px; }'
                '    .content { padding: 18px; }'
                "    pre, code { font-family: 'Cascadia Code', Consolas, monospace; }"
                '    pre { margin: 0; white-space: pre-wrap; line-height: 1.45; }'
                '    table { width: 100%; border-collapse: collapse; }'
                '    th, td { border: 1px solid #d1d5db; padding: 8px 10px; text-align: left; }'
                '    th { background: #f9fafb; }'
                '  </style>'
                '</head>'
                '<body>'
                '  <div class="surface">'
                "    <header><h1>$Title</h1></header>"
                "    <div class='content'>$BodyHtml</div>"
                '  </div>'
                '</body>'
                '</html>'
            ) -join [Environment]::NewLine
        }

        function global:Out-PSAhtml {
            [CmdletBinding()]
            param(
                [Parameter(ValueFromPipeline = $true)]
                $InputObject,

                [string]$Title = 'PowerShell Analyzer HTML'
            )

            begin {
                $items = [System.Collections.Generic.List[object]]::new()
            }

            process {
                [void]$items.Add($InputObject)
            }

            end {
                if ($items.Count -eq 0) { return }

                if ($items.Count -eq 1 -and $items[0] -is [string]) {
                    $text = [string]$items[0]
                    if ($text -match '<\s*(html|body|div|span|table|tr|td|th|p|pre|code|ul|ol|li|h[1-6]|a|section|article|header|footer)\b') {
                        $text
                        return
                    }

                    $encoded = [System.Net.WebUtility]::HtmlEncode($text)
                    Format-PSAHtmlDocument -Title $Title -BodyHtml "<pre>$encoded</pre>"
                    return
                }

                $fragment = $items | ConvertTo-Html -Fragment | Out-String -Width 240

                Format-PSAHtmlDocument -Title $Title -BodyHtml $fragment
            }
        }

        function global:Out-PSAchart {
            [CmdletBinding()]
            param(
                [Parameter(ValueFromPipeline = $true)]
                $InputObject
            )

            process {
                $InputObject
            }
        }

        function global:Get-HelpAsHtml {
            [CmdletBinding()]
            param(
                [Parameter(Mandatory = $true, Position = 0)]
                [string]$Command
            )

            Get-Help $Command -Full | Out-PSAhtml -Title "$Command Help"
        }

        Set-Alias -Name gethelpAsHtml -Value Get-HelpAsHtml -Scope Global
        """;
    }

    public async Task<IReadOnlyList<ProviderEntry>> GetDrivesAsync(CancellationToken cancellationToken = default)
    {
        var records = await InvokeObjectsAsync(
            """
            Microsoft.PowerShell.Management\Get-PSDrive |
                Microsoft.PowerShell.Core\ForEach-Object {
                    $rootAddress = if ($_.Name -eq '/' -and $_.Provider.Name -eq 'FileSystem') {
                        $_.Root
                    } elseif ($_.Root.Length -eq 0) {
                        $_.Name + ':'
                    } elseif ($_.Provider.Name -eq 'FileSystem') {
                        $_.Name + ':' + [IO.Path]::DirectorySeparatorChar
                    } else {
                        $_.Name + ':\'
                    }
                    $provider = $null
                    $drive = $null
                    $literal = $null
                    try {
                        $path = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($rootAddress, [ref]$provider, [ref]$drive)
                        if ($null -ne $provider -and $null -ne $path) {
                            if ($provider.Name -eq 'FileSystem') { $path = [IO.Path]::TrimEndingDirectorySeparator($path) }
                            $literal = $provider.ToString() + '::' + $path
                        }
                    } catch { }
                    [pscustomobject]@{
                        Name = $_.Name; Root = $_.Root; Description = $_.Description; ProviderName = $_.Provider.Name
                        CurrentLocation = $_.CurrentLocation
                        LocationPath = if ($_.Name -ne '/') { $rootAddress }
                        DisplayPath = if ($_.Provider.Name -eq 'FileSystem') { $_.Root } else { $rootAddress }
                        PSPath = $literal
                    }
                }
            """,
            cancellationToken).ConfigureAwait(false);

        return records
            .Select(record => new ProviderEntry(
                GetStringProperty(record, "Name"),
                GetStringProperty(record, "DisplayPath"),
                true,
                GetStringProperty(record, "ProviderName"),
                GetStringProperty(record, "Root"),
                GetStringProperty(record, "Description"),
                record)
            {
                LiteralProviderPath = ReadLiteralProviderPath(record),
                LocationPath = ReadProviderPath(record, "LocationPath") ?? ReadLiteralProviderPath(record)
            })
            .ToArray();
    }

    public async Task<IReadOnlyList<ProviderEntry>> GetChildrenAsync(string path, CancellationToken cancellationToken = default)
    {
        var records = await InvokeObjectsAsync(
            """
            param($containerPath)
            $driveQualified = $containerPath -match '^[^:/\\]+:([/\\]|$)'
            Microsoft.PowerShell.Management\Get-ChildItem -Force -ErrorAction Stop -LiteralPath $containerPath |
                Microsoft.PowerShell.Utility\Select-Object Name, PSChildName, FullName, PSPath, PSIsContainer,
                    @{Name='ProviderName';Expression={$_.PSProvider.Name}},
                    @{Name='LocationPath';Expression={
                        if ($driveQualified -and $_.PSChildName) {
                            if ($containerPath.EndsWith(':')) { $containerPath + $_.PSChildName }
                            else { try { $ExecutionContext.SessionState.Path.Combine($containerPath, $_.PSChildName) } catch { $null } }
                        }
                    }},
                    @{Name='SizeBytes';Expression={if ($_ -is [System.IO.FileInfo]) { $_.Length } else { $null }}},
                    @{Name='LastModifiedUtc';Expression={if ($_ -is [System.IO.FileSystemInfo]) { $_.LastWriteTimeUtc } else { $null }}}
            """,
            cancellationToken, argument: path).ConfigureAwait(false);

        return records
            .Select(record => new ProviderEntry(
                GetStringProperty(record, "PSChildName") is { Length: > 0 } childName ? childName : GetStringProperty(record, "Name"),
                GetStringProperty(record, "FullName", GetStringProperty(record, "PSPath")),
                GetBoolProperty(record, "PSIsContainer"),
                GetStringProperty(record, "ProviderName"),
                null,
                null,
                record)
            {
                LiteralProviderPath = ReadLiteralProviderPath(record),
                LocationPath = ReadProviderPath(record, "LocationPath") ?? ReadLiteralProviderPath(record),
                SizeBytes = ReadProviderMetadata<long>(record, "SizeBytes"),
                LastModifiedUtc = ReadProviderMetadata<DateTime>(record, "LastModifiedUtc")
            })
            .ToArray();
    }

    private static string? ReadLiteralProviderPath(PSObject record) =>
        ReadProviderPath(record, "PSPath");

    private static string? ReadProviderPath(PSObject record, string name) =>
        GetStringProperty(record, name) is { Length: > 0 } path ? path : null;

    private static T? ReadProviderMetadata<T>(PSObject record, string name) where T : struct
    {
        var value = record.Properties[name]?.Value;
        // File timestamps can carry ETS formatting metadata; use the native value for sorting.
        return (value is PSObject wrapper ? wrapper.BaseObject : value) is T typed ? typed : null;
    }

    public async Task<string> GetPromptTextAsync(CancellationToken cancellationToken = default) =>
        (await GetPromptInfoAsync(cancellationToken).ConfigureAwait(false)).Text;

    public async Task<RunspacePromptInfo> GetPromptInfoAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await _executionGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            using var powerShell = System.Management.Automation.PowerShell.Create();
            powerShell.Runspace = _runspace;
            powerShell.AddScript("$PSStyle.OutputRendering = 'PlainText'; & prompt", useLocalScope: false);

            return await Task.Run(ReadPrompt, cancellationToken).ConfigureAwait(false);

            RunspacePromptInfo ReadPrompt()
            {
                string promptText;
                try
                {
                    var result = RunWithoutBreakpoints(() => powerShell.Invoke());
                    promptText = NormalizePromptText(string.Concat(result.Select(static item => item?.BaseObject?.ToString() ?? string.Empty)));
                }
                catch (RuntimeException)
                {
                    promptText = string.Empty;
                }

                var text = string.IsNullOrWhiteSpace(promptText) ? BuildFallbackPrompt() : promptText;
                try
                {
                    var current = _runspace.SessionStateProxy.Path.CurrentLocation;
                    // The Unix filesystem root has no drive-qualified spelling.
                    var path = current.Drive is null && current.Provider.Name == "FileSystem" ? current.ProviderPath : current.Path;
                    return new(text, path);
                }
                catch (RuntimeException)
                {
                    return new(text);
                }
            }
        }
        finally
        {
            _executionGate.Release();
        }
    }

    public Task<BreakpointInfo?> ToggleLineBreakpointAsync(
        string sourcePath,
        int line,
        int column = 0,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(line);
        return RunBreakpointOperationAsync<BreakpointInfo?>(() =>
        {
            var existing = _runspace.Debugger.GetBreakpoints()
                .OfType<LineBreakpoint>()
                .FirstOrDefault(breakpoint =>
                    string.Equals(breakpoint.Script, sourcePath, StringComparison.OrdinalIgnoreCase) &&
                    breakpoint.Line == line &&
                    breakpoint.Column == column);

            if (existing is not null)
            {
                _runspace.Debugger.RemoveBreakpoint(existing);
                return null;
            }

            return AddOwnedLineBreakpoint(sourcePath, line, column);
        }, cancellationToken);
    }

    public Task<BreakpointInfo> AddLineBreakpointAsync(string sourcePath, int line, CancellationToken cancellationToken = default,
        bool deferBinding = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(line);
        return RunBreakpointOperationAsync(() => AddOwnedLineBreakpoint(sourcePath, line, 0, deferBinding), cancellationToken);
    }

    private BreakpointInfo AddOwnedLineBreakpoint(string sourcePath, int line, int column, bool deferBinding = false) =>
        RegisterWorkspaceBreakpoint(() => _runspace.Debugger.SetLineBreakpoint(sourcePath, line, column, action: null),
            enabled: true, suppressBinding: deferBinding);

    public IReadOnlyList<BreakpointInfo> GetBreakpointSnapshot()
    {
        lock (_breakpointSync)
        {
            // Hits do not raise BreakpointUpdated, and an action can hit without stopping.
            return _breakpoints.Values.Select(static entry => entry.Info with { HitCount = entry.Native.HitCount }).ToArray();
        }
    }

    public Task<bool> SetBreakpointEnabledAsync(int breakpointId, bool enabled, CancellationToken cancellationToken = default) =>
        RunBreakpointOperationAsync(() => SetBreakpointEnabled(breakpointId, enabled), cancellationToken);

    public Task<bool> TrySetBreakpointEnabledAsync(int breakpointId, bool enabled, BreakpointEditContext context,
        CancellationToken cancellationToken = default) =>
        TryEditBreakpointAsync(() => SetBreakpointEnabled(breakpointId, enabled), context, cancellationToken);

    public Task<bool> RemoveBreakpointAsync(int breakpointId, CancellationToken cancellationToken = default) =>
        RunBreakpointOperationAsync(() => RemoveBreakpoint(breakpointId), cancellationToken);

    public Task<bool> TryRemoveBreakpointAsync(int breakpointId, BreakpointEditContext context,
        CancellationToken cancellationToken = default) =>
        TryEditBreakpointAsync(() => RemoveBreakpoint(breakpointId), context, cancellationToken);

    private bool RemoveBreakpoint(int breakpointId) => _runspace.Debugger.GetBreakpoint(breakpointId) is { } breakpoint &&
        _runspace.Debugger.RemoveBreakpoint(breakpoint);

    private Task<T> RunBreakpointOperationAsync<T>(Func<T> operation, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (TryQueueDebuggerOperation(operation, cancellationToken) is { } pausedOperation)
                {
                    return await pausedOperation.ConfigureAwait(false);
                }

                // Do not wait for an active pipeline to complete: it may stop at a breakpoint.
                if (await _executionGate.WaitAsync(25, cancellationToken).ConfigureAwait(false))
                {
                    try
                    {
                        lock (_pipelineSync)
                        {
                            ObjectDisposedException.ThrowIf(_disposed, this);
                        }

                        return operation();
                    }
                    finally
                    {
                        _executionGate.Release();
                    }
                }

                if (TryQueueDebuggerOperation(operation, cancellationToken) is { } newStopOperation)
                {
                    return await newStopOperation.ConfigureAwait(false);
                }

                lock (_pipelineSync)
                {
                    if (_activePowerShell is not null)
                    {
                        throw new InvalidOperationException("Pause or finish the script before changing breakpoints.");
                    }
                }
            }
        }, cancellationToken);

    public Task ResumeDebuggerAsync(DebugResumeActionKind action, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (action == DebugResumeActionKind.Stop && _activeProcessAttachBridge is not null && _completionDebugStop is { } processStop)
            return DetachDebuggerAsync(processStop, cancellationToken);

        if (!TryResumeDebugger(action))
        {
            throw new InvalidOperationException("The debugger is not currently stopped.");
        }

        return Task.CompletedTask;
    }

    public Task<bool> TryResumeDebuggerAsync(
        DebugResumeActionKind action, long expectedStopId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (action == DebugResumeActionKind.Stop && _activeProcessAttachBridge is not null)
            return _completionDebugStop is { } processStop && processStop.StopId == expectedStopId
                ? TryDetachDebuggerAsync(processStop, cancellationToken) : Task.FromResult(false);
        return Task.FromResult(TryResumeDebugger(action, expectedStopId));
    }

    public Task<ExecutionSummary> ExecuteDebuggerCommandAsync(
        string commandText,
        int frameIndex = 0,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commandText);
        cancellationToken.ThrowIfCancellationRequested();

        return TryQueueDebuggerOperation(
            () => ExecuteDebuggerCommandWhileStopped(commandText, frameIndex) ??
                throw new InvalidOperationException("The debugger is already resuming."), cancellationToken,
            invalidatesSignatures: true, debuggerConsole: true)
            ?? Task.FromException<ExecutionSummary>(new InvalidOperationException("The debugger is not currently stopped."));
    }

    public Task<bool> TryExecuteDebuggerCommandAsync(DebuggerConsoleRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.CommandText);
        cancellationToken.ThrowIfCancellationRequested();

        return TryQueueInterruptibleDebuggerConsoleAsync(request, cancellationToken) ?? TryQueueDebuggerOperation(
            () => ExecuteDebuggerCommandWhileStopped(request.CommandText, request.FrameIndex, request) is not null,
            cancellationToken, invalidatesSignatures: true, expectedStopId: request.StopId, onRetired: static () => false,
            debuggerConsole: true)
            ?? Task.FromResult(false);
    }

    public async Task<DebuggerWatchResult> EvaluatePausedWatchAsync(
        string expression,
        int frameIndex,
        DebuggerWatchEvaluationMode mode,
        CancellationToken cancellationToken = default) =>
        await EvaluatePausedWatchCoreAsync(null, expression, frameIndex, mode, cancellationToken).ConfigureAwait(false)
        ?? throw new InvalidOperationException("The debugger is not currently stopped.");

    public Task<DebuggerWatchResult?> TryEvaluatePausedWatchAsync(
        long expectedStopId, string expression, int frameIndex, DebuggerWatchEvaluationMode mode,
        CancellationToken cancellationToken = default) =>
        EvaluatePausedWatchCoreAsync(expectedStopId, expression, frameIndex, mode, cancellationToken);

    private async Task<DebuggerWatchResult?> EvaluatePausedWatchCoreAsync(
        long? expectedStopId, string expression, int frameIndex, DebuggerWatchEvaluationMode mode,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        cancellationToken.ThrowIfCancellationRequested();
        if (mode is not (DebuggerWatchEvaluationMode.Automatic or DebuggerWatchEvaluationMode.Explicit))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        TaskCompletionSource<DebugResumeActionKind>? stop;
        lock (_debugSync)
        {
            stop = _debugResumeSource;
            if (_disposed || _activeOwnedDebugInvocation is not null || stop?.Task.IsCompleted != false ||
                (expectedStopId is { } stopId && _completionDebugStop?.StopId != stopId))
            {
                return null;
            }
        }

        // Parse away from the stopped runspace, with no access to its execution context.
        var parsed = mode == DebuggerWatchEvaluationMode.Automatic
            ? await Task.Run(() => AutomaticWatchExpression.Parse(expression), cancellationToken).ConfigureAwait(false)
            : null;
        DebuggerWatchResult? EvaluateAtStop()
        {
            if (mode == DebuggerWatchEvaluationMode.Explicit)
            {
                if (_attachedStopDebugger is not null)
                {
                    return new DebuggerWatchResult([], ["Use the Debug Console to evaluate code in the attached runspace."]);
                }

                return IsUnverifiedCallerScope(frameIndex)
                    ? new DebuggerWatchResult([], [UnverifiedCallerScope])
                    : EvaluatePausedWatchWhileStopped(expression, frameIndex);
            }

            DebuggerWatchResult ReadStored() => AutomaticWatchExpression.Read(parsed,
                (VariablePath path, out object? value) => TryReadStoredWatchVariable(path, frameIndex, out value));
            return _attachedStopDebugger is null ? RunPrivateInspectorOperation(ReadStored) : ReadStored();
        }

        var request = TryQueueDebuggerOperation(EvaluateAtStop, cancellationToken, stop,
            invalidatesSignatures: mode == DebuggerWatchEvaluationMode.Explicit, expectedStopId: expectedStopId,
            onRetired: expectedStopId.HasValue ? static () => null : null,
            requiresNoWorkbenchWatch: mode == DebuggerWatchEvaluationMode.Explicit);
        return request is null ? null : await request.ConfigureAwait(false);
    }

    private Task<T>? TryQueueDebuggerOperation<T>(Func<T> operation, CancellationToken cancellationToken,
        TaskCompletionSource<DebugResumeActionKind>? expectedStop = null, bool invalidatesSignatures = false,
        long? expectedStopId = null, Func<T>? onRetired = null, bool requiresNoWorkbenchWatch = false, bool debuggerConsole = false)
    {
        lock (_debugSync)
        {
            if (_disposed || _activeOwnedDebugInvocation is not null ||
                (requiresNoWorkbenchWatch || debuggerConsole) &&
                    (_workbenchWatchEvaluation is not null || _workbenchConsoleEvaluation is not null) ||
                _debugResumeSource?.Task.IsCompleted != false ||
                (expectedStop is not null && !ReferenceEquals(_debugResumeSource, expectedStop)) ||
                (expectedStopId is { } stopId && _completionDebugStop?.StopId != stopId))
            {
                return null;
            }

            if (invalidatesSignatures)
            {
                _pausedSignatureRevision++;
            }
            var request = new DebuggerRequest<T>(operation, cancellationToken, onRetired);
            if (debuggerConsole)
            {
                _admittedDebuggerConsoleCommands++;
            }
            _debugCommandQueue.Enqueue(request);
            var completed = request.Completion.Task;
            return (debuggerConsole ? ReleaseConsoleAdmissionAsync(completed) : completed).WaitAsync(cancellationToken);
        }

        async Task<T> ReleaseConsoleAdmissionAsync(Task<T> completion)
        {
            try
            {
                return await completion.ConfigureAwait(false);
            }
            finally
            {
                lock (_debugSync)
                {
                    _admittedDebuggerConsoleCommands--;
                }
            }
        }
    }

    public async Task<ExecutionSummary> ExecuteWatchExpressionAsync(
        string expression,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        cancellationToken.ThrowIfCancellationRequested();

        var outputObjects = new List<object?>();
        var errors = new List<string>();

        await _executionGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            RetireInspectorCollectionDrafts();
            using var powerShell = System.Management.Automation.PowerShell.Create();
            powerShell.Runspace = _runspace;
            // Avoid command lookup, including module-qualified names. Preserve the old argument
            // binding's conversion of PowerShell's no-output sentinel to a single null.
            powerShell.AddScript($"(({expression}) ?? $null)", useLocalScope: true);

            string? terminatingError = null;
            try
            {
                var result = await Task.Run(() => RunWithoutBreakpoints(() => powerShell.Invoke()), cancellationToken).ConfigureAwait(false);
                outputObjects.AddRange(result.Select(UnwrapPsObject));
            }
            catch (RuntimeException exception) when (exception is not PipelineStoppedException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                terminatingError = exception.ErrorRecord?.ToString() ?? exception.Message;
            }
            errors.AddRange(powerShell.Streams.Error.Select(static error => error.ToString()));
            if (terminatingError is not null && !errors.Contains(terminatingError, StringComparer.Ordinal))
            {
                errors.Add(terminatingError);
            }
        }
        finally
        {
            _executionGate.Release();
        }

        return new ExecutionSummary(
            expression,
            WasStopped: false,
            outputObjects.AsReadOnly(),
            errors.AsReadOnly());
    }

    private readonly object _disposalSync = new();
    private Task? _disposeTask;

    public ValueTask DisposeAsync()
    {
        lock (_disposalSync)
            return new(_disposeTask ??= DisposeCoreAsync());
    }

    private async Task DisposeCoreAsync()
    {
        // Workbench close cancels the owner token, but a direct handle disposal has no token
        // to signal. Veto a pending owned launch before waiting for synchronous SDK Set observers.
        lock (_ownedLaunchSync)
        {
            _ownedLaunchDisposalRequested = true;
        }
        lock (_pipelineSync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _activeEventWriter?.StopDataAdmission();
            RetirePreparedOwnedDebugInvocation();
        }

        await StopForDisposalAsync().ConfigureAwait(false);
        await _executionGate.WaitAsync().ConfigureAwait(false);

        try
        {
            TracepointAction.Unregister(this);
            _runspace.Debugger.DebuggerStop -= HandleDebuggerStop;
            _runspace.Debugger.BreakpointUpdated -= HandleBreakpointUpdated;
            await Task.Run(() => _runspace.Dispose()).ConfigureAwait(false);
        }
        finally
        {
            _executionGate.Dispose();
        }
    }

    private async Task<IReadOnlyList<PSObject>> InvokeObjectsAsync(
        string scriptText, CancellationToken cancellationToken, TimeSpan? gateTimeout = null, string? argument = null)
    {
        if (!await _executionGate.WaitAsync(gateTimeout ?? Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("The runspace is busy. Wait for the pipeline to finish and try again.");
        }

        try
        {
            using var powerShell = System.Management.Automation.PowerShell.Create();
            powerShell.Runspace = _runspace;
            powerShell.AddScript(scriptText, useLocalScope: true);
            if (argument is not null) powerShell.AddArgument(argument);

            var result = await Task.Run(() => RunWithoutBreakpoints(() => powerShell.Invoke()), cancellationToken).ConfigureAwait(false);
            return result;
        }
        finally
        {
            _executionGate.Release();
        }
    }

    private async Task<IReadOnlyList<CompletionItem>> CompleteInternalAsync(
        string scriptText,
        int cursorIndex,
        bool editor,
        CancellationToken cancellationToken,
        WorkspaceCompletionRequest? workspace)
    {
        if (_isDebuggerStopped)
        {
            return Array.Empty<CompletionItem>();
        }

        var modulePreamble = editor
            ? WorkspaceModuleCompletion.MaskForCommandCompletion(scriptText, cursorIndex) : null;
        if (modulePreamble is not null)
        {
            // The SDK must not parse a local module directive while offering
            // passive completion. The masked text has the original editor offsets.
            scriptText = modulePreamble.Text;
        }

        await _executionGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            using var completionPowerShell = System.Management.Automation.PowerShell.Create();
            completionPowerShell.Runspace = _runspace;

            var items = RunWithoutBreakpoints(() =>
            {
                if (editor && workspace is not null &&
                    SplatKeyCompletion.MightCompleteWorkspaceSplat(workspace.Caller.Text, cursorIndex) &&
                    SplatKeyCompletion.CompleteWorkspace(workspace,
                        WorkspaceModuleCompletion.MaskWorkspacePreamble(workspace.Caller.Text)?.Text ?? workspace.Caller.Text,
                        (proof, initializerOffset) => ReadWorkspaceSplatParameters(proof, initializerOffset, HasLiveCommand,
                            ConfirmWorkspaceBindings, cancellationToken), cancellationToken) is { } workspaceSplat)
                    return workspaceSplat;

                if (editor && workspace is not null && WorkspaceScriptInvocation.Complete(workspace,
                        path => HasWorkspaceScriptOverride(_runspace.SessionStateProxy.InvokeCommand, path), cancellationToken,
                        WorkspaceRelativePath.MightAppear(workspace.Caller.Text) ? ReadWorkspaceScriptDirectory() : null) is { } localScript)
                {
                    return localScript;
                }
                if (RequiresDirectiveCompletion.Complete(scriptText, cursorIndex, Complete) is { } requires)
                {
                    return requires;
                }
                if (UsingPreambleCompletion.Complete(scriptText, cursorIndex, Complete) is { } usingPreamble)
                {
                    return usingPreamble;
                }
                var conditionalKeys = IndexKeyCompletion.CompleteEmptyConditionalSlot(scriptText, cursorIndex, Complete, cancellationToken);
                if (conditionalKeys is { Length: > 0 })
                {
                    return conditionalKeys;
                }
                if (SplatVariableCompletion.Complete(scriptText, cursorIndex, Complete, cancellationToken) is { } splats)
                {
                    return splats;
                }
                if (editor && workspace is not null && modulePreamble?.UsesVerifiedTypeRoute == true &&
                    WorkspaceModuleTypeCompletion.Complete(workspace, modulePreamble, ReadWorkspaceRequirementContext(modulePreamble, workspace.Caller.Text),
                        ConfirmWorkspaceBindings, Complete, cancellationToken) is { } types)
                {
                    return types;
                }
                // Native qualified completion can auto-load an unimported module. Prefer the verified binding.
                if (editor && workspace is not null && WorkspaceModuleCompletion.CompleteVerified(workspace, scriptText, modulePreamble,
                        HasLiveCommand, ConfirmWorkspaceBindings, Complete, cancellationToken, ReadWorkspaceRequirementContext(modulePreamble, workspace.Caller.Text)) is { } verified)
                {
                    return verified;
                }
                if (editor && WorkspaceModuleCompletion.BlocksQualifiedNativeFallback(modulePreamble, cursorIndex))
                    return [];

                if (ObjectEventNameCompletion.TryComplete(workspace?.Caller.Text ?? scriptText, cursorIndex, _runspace,
                        ReadLiveMethodReceiver, HasLiveDraftVariable, FindContextCommand, WitnessObjectEventSource,
                        HasNoModuleInvocationDefaults, cancellationToken) is { } eventNames)
                    return eventNames;

                CompletionItem[]? nativeEditor = null;
                CompletionItem[] ReadNativeEditor() => nativeEditor ??=
                    EditorDraftCompletion.Complete(scriptText, cursorIndex, Complete, HasLiveCommand, cancellationToken);
                if (LiteralArgumentHints.CompleteDraft(workspace?.Caller.Text ?? scriptText, cursorIndex, _runspace,
                        editor ? ReadNativeEditor : () => Complete(scriptText, cursorIndex), HasLiveCommand,
                        name => HasNoModuleInvocationDefaults() ? WitnessDraftOutputBinding(name, []) : null, cancellationToken) is { } literalHints)
                    return literalHints;
                if (HasNoModuleInvocationDefaults() && SourceOutputCompletion.TryComplete(scriptText, cursorIndex, workspace, editor,
                        (proof, receiver) => ReadWorkspaceOutputDeclaration(proof, receiver, HasLiveCommand, ConfirmWorkspaceBindings, cancellationToken),
                        HasLiveDraftVariable, WitnessDraftOutputBinding, editor ? ReadNativeEditor : () => Complete(scriptText, cursorIndex),
                        FindContextCommand, Complete, WitnessOutputConsumer, WitnessStockOutputBinding, TryWitnessStoredNotes,
                        TryWitnessShouldProcess, TryWitnessCollectionMethod,
                        new(ReadRequirementDirectory, CanUseWorkspaceDataPath), cancellationToken) is { } outputMembers)
                    return outputMembers;
                if (conditionalKeys is not null)
                    return DraftIndex() ?? conditionalKeys;

                if (HasNoModuleInvocationDefaults() && DraftObjectMemberCompletion.CompleteXml(workspace?.Caller.Text ?? scriptText,
                        cursorIndex, workspace, HasLiveDraftVariable, editor ? ReadNativeEditor : () => Complete(scriptText, cursorIndex),
                        FindContextCommand, WitnessStockOutputBinding, new(ReadRequirementDirectory, CanUseWorkspaceDataPath),
                        TryWitnessXmlMembers, cancellationToken) is { } xml)
                    return xml;

                var baseline = editor ? ReadNativeEditor() : Complete(scriptText, cursorIndex);
                if (baseline.Length == 0 && DraftIndex() is { Length: > 0 } draftKeys)
                    return draftKeys;
                baseline = DraftObjectMemberCompletion.Append(scriptText, cursorIndex, baseline,
                    HasLiveDraftVariable, cancellationToken);
                if (editor)
                {
                    baseline = DraftClrEventCompletion.Append(scriptText, cursorIndex, baseline, _runspace,
                        ReadLiveMethodReceiver, cancellationToken);
                }
                if (editor && workspace is not null)
                {
                    baseline = DotSourcedCompletion.Append(workspace, baseline, HasLiveCommand, cancellationToken,
                        new(graph => ConfirmDotSourcedLoaders(_runspace.SessionStateProxy.InvokeCommand, graph, cancellationToken),
                            WitnessDotSourcedLoaders));
                    baseline = WorkspaceModuleCompletion.Append(workspace, scriptText, modulePreamble, baseline,
                        HasLiveCommand, ConfirmWorkspaceBindings,
                        cancellationToken, ReadWorkspaceRequirementContext(modulePreamble, workspace.Caller.Text));
                }

                baseline = LiveModuleQualifierCompletion.CompleteIfMissing(
                    scriptText, cursorIndex, baseline, ReadLoadedModules, cancellationToken);
                baseline = SplatKeyCompletion.CompleteIfMissing(
                    scriptText, cursorIndex, baseline, FindContextCommand, cancellationToken, editor ? HasLiveCommand : null);
                if (baseline.Length == 0 && ClrMemberSuffixCompletion.TryComplete(workspace?.Caller.Text ?? scriptText, cursorIndex, _runspace,
                        ReadLiveMethodReceiver, HasLiveDraftVariable, Complete, WitnessClrReceiver, cancellationToken) is { } repaired)
                    return repaired;
                return CalculatedPipelineCompletion.CompleteIfMissing(
                    workspace?.Caller.Text ?? scriptText, cursorIndex, baseline, FindContextCommand, cancellationToken,
                    WitnessPipelineShape, HasLiveDraftVariable);
            });

            InvocationOperatorCompletion.MarkVerifiedTargets(scriptText, items, cancellationToken);
            LiteralArgumentHints.QuoteLive(workspace?.Caller.Text ?? scriptText, cursorIndex, _runspace, items,
                name => ResolveLoadedCommand(_runspace.SessionStateProxy.InvokeCommand, name, cancellationToken, out _, preferLive: true) as FunctionInfo,
                HasNoModuleInvocationDefaults, WitnessLiveArgumentHints, cancellationToken);
            LiteralParameterValueCompletion.MarkVerifiedValues(scriptText, items, FindLiveFunction, cancellationToken);
            IndexKeyCompletion.EscapeLiteralKeys(scriptText, cursorIndex, items, cancellationToken);
            MarkArgumentCompletionBoundaries(scriptText, cursorIndex, items, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return items;

            CompletionItem[] Complete(string text, int caret) =>
                ProjectCompletions(CommandCompletion.CompleteInput(text, caret, options: null, completionPowerShell));

            CompletionItem[]? DraftIndex() =>
                DraftObjectMemberCompletion.CompleteIndex(scriptText, cursorIndex, HasLiveDraftVariable, cancellationToken);

            IEnumerable<PSModuleInfo> ReadLoadedModules()
            {
                using var query = System.Management.Automation.PowerShell.Create();
                query.Runspace = _runspace;
                // A CmdletInfo bypasses user command lookup. Without -ListAvailable this only enumerates imports.
                query.AddCommand(new CmdletInfo("Get-Module", typeof(Microsoft.PowerShell.Commands.GetModuleCommand)));
                return query.Invoke<PSModuleInfo>();
            }

            bool HasLiveCommand(string name) => HasEditorCompletionCommand(_runspace.SessionStateProxy.InvokeCommand, name);

            IDefinitionDiskWitness? WitnessDraftOutputBinding(string name, IReadOnlyList<VariablePath> receivers) => HasLiveCommand(name) ? null :
                new OutputTypeWitness(null, async token => await ConfirmDefinitionAsync(commands =>
                    HasNoModuleInvocationDefaults() && !HasEditorCompletionCommand(commands, name) &&
                    !receivers.Any(HasLiveDraftVariable) ? name : null,
                    token).ConfigureAwait(false) is not null);

            IDefinitionDiskWitness WitnessStockOutputBinding(IReadOnlyList<SourceOutputCompletion.StockOutputBinding> bindings,
                IReadOnlyList<VariablePath> receivers,
                SourceOutputCompletion.WorkspaceDataPath? path) =>
                new OutputTypeWitness(null, async token => await ConfirmDefinitionAsync(commands =>
                    HasNoModuleInvocationDefaults() && !receivers.Any(HasLiveDraftVariable) &&
                    (path is null || CanUseWorkspaceDataPath(path)) &&
                    bindings.All(binding => ResolveLoadedCommand(commands, binding.Name, token, out _, preferLive: true) is
                        CmdletInfo cmdlet && cmdlet.ImplementingType == binding.ImplementingType) ? bindings : null,
                    token).ConfigureAwait(false) is not null);

            IDefinitionDiskWitness WitnessClrReceiver(Func<Type?> resolve, Type expected) =>
                new OutputTypeWitness(null, async token => await ConfirmDefinitionAsync(_ =>
                    resolve() == expected ? expected : null, token).ConfigureAwait(false) is not null);

            IDefinitionDiskWitness WitnessLiveArgumentHints(string name, ScriptBlock expected) =>
                new OutputTypeWitness(null, async token => await ConfirmDefinitionAsync(commands =>
                    HasNoModuleInvocationDefaults() && ResolveLoadedCommand(commands, name, token, out _, preferLive: true) is FunctionInfo function &&
                    ReferenceEquals(function.ScriptBlock, expected) ? name : null, token).ConfigureAwait(false) is not null);

            IDefinitionDiskWitness WitnessObjectEventSource(string name, Func<string, bool> isDraftName, Func<bool> hasSameSource) =>
                new OutputTypeWitness(null, async token => await ConfirmDefinitionAsync(commands =>
                    HasNoModuleInvocationDefaults() &&
                    ResolveLoadedCommand(commands, name, token, out _, preferLive: true, isDraftName: isDraftName) is CmdletInfo cmdlet &&
                    cmdlet.ImplementingType == typeof(Microsoft.PowerShell.Commands.RegisterObjectEventCommand) &&
                    hasSameSource() ? name : null, token).ConfigureAwait(false) is not null);

            IDefinitionDiskWitness WitnessPipelineShape(IReadOnlyList<CalculatedPipelineCompletion.StageBinding> bindings,
                Func<string, bool> isDraftName, VariablePath? receiver) => new OutputTypeWitness(null, async token =>
                    await ConfirmDefinitionAsync(commands => (receiver is null || !HasLiveDraftVariable(receiver)) && bindings.All(binding =>
                        ResolveLoadedCommand(commands, binding.Name, token, out _, preferLive: true, isDraftName: isDraftName) is
                            CmdletInfo cmdlet && cmdlet.ImplementingType == binding.ImplementingType) ? bindings : null,
                        token).ConfigureAwait(false) is not null);

            bool ConfirmWorkspaceBindings(WorkspaceModuleCompletion.ModuleBindings bindings) =>
                ConfirmNativeWorkspaceModuleCommands(_runspace.SessionStateProxy.InvokeCommand, bindings, cancellationToken);

            CommandInfo? FindContextCommand(string name, Func<string, bool> isDraftName) =>
                ResolveLoadedCommand(_runspace.SessionStateProxy.InvokeCommand, name, cancellationToken, out _,
                    preferLive: true, isDraftName: isDraftName);

            FunctionInfo? FindLiveFunction(string name) =>
                ResolveLoadedCommand(_runspace.SessionStateProxy.InvokeCommand, name, cancellationToken, out _) as FunctionInfo;
        }
        finally
        {
            _executionGate.Release();
        }
    }

    // Exact enumeration avoids lookup hooks and module auto-loading. For native
    // commands inspect only existence/visibility, not Definition or script metadata.
    internal static bool HasEditorCompletionCommand(CommandInvocationIntrinsics commands, string name) =>
        commands.GetCommands(name, CommandTypes.Alias | CommandTypes.Function | CommandTypes.Filter | CommandTypes.Cmdlet |
                CommandTypes.Configuration | CommandTypes.Application | CommandTypes.ExternalScript, nameIsPattern: false)
            .Any(static command => command.Visibility == SessionStateEntryVisibility.Public);

    private static void MarkArgumentCompletionBoundaries(string scriptText, int cursorIndex, CompletionItem[] items,
        CancellationToken cancellationToken)
    {
        ArrayValueCompletionBoundary.MarkOccupiedInsertions(scriptText, cursorIndex, items, cancellationToken);
        NamedArgumentCompletionBoundary.MarkInsertions(scriptText, cursorIndex, items, cancellationToken);
        NamedArgumentCompletionBoundary.MarkReplacements(scriptText, cursorIndex, items, cancellationToken);
    }

    private static CompletionItem[] ProjectCompletions(CommandCompletion completion) =>
        completion.CompletionMatches.Select(item => new CompletionItem(
            item.CompletionText,
            item.ListItemText,
            item.ToolTip,
            completion.ReplacementIndex,
            completion.ReplacementLength,
            (CompletionKind)item.ResultType)).ToArray();

    private void HandleDebuggerStop(object? sender, DebuggerStopEventArgs eventArgs)
    {
        // Background queries and private property accessors have no user execution to resume.
        var writer = _activeEventWriter;
        var pipeline = _activePowerShell;
        if (writer is null || pipeline is null || _suppressInspectorBreakpoint)
        {
            eventArgs.ResumeAction = DebuggerResumeAction.Continue;
            return;
        }
        if (_disposed)
        {
            lock (_debugSync)
            {
                if (_activeOwnedDebugInvocation is not { EntryPublished: false })
                {
                    eventArgs.ResumeAction = DebuggerResumeAction.Continue;
                    return;
                }
            }
        }

        var provenance = ClassifyDebuggerStop(sender, eventArgs, out var attachedDebugger);
        if (provenance == DebuggerStopProvenance.Unverified)
        {
            if (!TryRejectUnverifiedOwnedBreakpoint())
            {
                eventArgs.ResumeAction = DebuggerResumeAction.Continue;
            }
            return;
        }

        var isLocal = provenance == DebuggerStopProvenance.Local;
        var entry = _debuggerEntry;
        OwnedDebugInvocation? ownedInvocation;
        lock (_debugSync)
        {
            ownedInvocation = _activeOwnedDebugInvocation;
            if (isLocal && _activeExecutionWrapper?.ErrorPolicy is not null && _debugResumeSource?.Task.IsCompleted == false)
            {
                // An evaluation inside the paused frame can inherit Break. Do not replace the owning stop.
                eventArgs.ResumeAction = DebuggerResumeAction.Continue;
                return;
            }
            if (TryStopUnpublishedOwnedEntry(ownedInvocation))
            {
                return;
            }
            if (_disposed)
            {
                eventArgs.ResumeAction = DebuggerResumeAction.Continue;
                return;
            }
            if (isLocal && entry?.TryApplyRequestedStop(eventArgs) == true)
            {
                _wasStoppedInDebugger = true;
                return;
            }
            if (ownedInvocation is not null && (!isLocal || !OwnsBoundInvocation(ownedInvocation, pipeline) || ownedInvocation.StopChosen ||
                ownedInvocation.Lease is not { Completion.IsCompleted: false }))
            {
                if (isLocal && OwnsBoundInvocation(ownedInvocation, pipeline) && _runToCursorBreakpoint is { } retired &&
                    eventArgs.Breakpoints.Any(point => point.Id == retired.Id))
                {
                    ClearRunToCursorBreakpoint();
                }
                eventArgs.ResumeAction = DebuggerResumeAction.Continue;
                return;
            }
        }

        if (TrySkipPauseInfrastructureStep(eventArgs, attachedDebugger, ownedInvocation))
        {
            return;
        }

        if (isLocal && entry?.WrapperScript is { } wrapperScript)
        {
            // Verify the actual stopped frame, not just a missing file path or a wrapper somewhere in the stack.
            if (GetWrapperStepPosition(eventArgs, wrapperScript) is not null)
            {
                eventArgs.ResumeAction = DebuggerResumeAction.StepInto;
                return;
            }

            entry.WrapperScript = null;
        }

        if (isLocal && _activeExecutionWrapper is { ErrorPolicy: not null } errorWrapper &&
            GetWrapperStepPosition(eventArgs, errorWrapper.Script) is not null)
        {
            // A terminating error can break again as it unwinds through each generated scope.
            lock (_debugSync)
            {
                var stopping = ReferenceEquals(_pipelineStopRequested, pipeline);
                eventArgs.ResumeAction = stopping ? DebuggerResumeAction.Stop : DebuggerResumeAction.Continue;
                _wasStoppedInDebugger |= stopping;
            }
            return;
        }

        if (isLocal && entry?.LeasePath is { } leasePath && string.Equals(leasePath, eventArgs.InvocationInfo.ScriptName,
                StringComparison.OrdinalIgnoreCase) && entry.ReleaseSourceLease() && !entry.StopAtEntry &&
                !_debuggerPauseRequested && eventArgs.Breakpoints.Count == 0)
        {
            // This first native stop was requested only to hold the file through authorization.
            eventArgs.ResumeAction = DebuggerResumeAction.Continue;
            return;
        }

        if (ownedInvocation is { EntryPublished: false } &&
            !SameCursorSourcePath(eventArgs.InvocationInfo.ScriptName, ownedInvocation.Request.SourcePath))
        {
            // Do not offer an earlier bootstrap or module-load callback as the saved script's entry stop.
            eventArgs.ResumeAction = DebuggerResumeAction.StepInto;
            return;
        }

        var imported = ownedInvocation?.NativeBreakpoints.Where(binding => !binding.IsTracepoint &&
            eventArgs.Breakpoints.Any(hit => ReferenceEquals(hit, binding.Point))).ToArray() ?? [];
        if (ownedInvocation is not null && Array.Exists(imported, static point => point.ActionSource is not null))
        {
            lock (_debugSync)
            {
                if (Array.Find(imported, point => point.ActionSource is not null &&
                    (ownedInvocation.EvaluatingCondition is not null || point.AdmittedHitCount != point.Point.HitCount)) is { } unadmitted)
                {
                    // Guard failures do not need a locals snapshot. In particular, a condition may have
                    // changed language mode so the SDK can no longer run debugger commands.
                    if (_disposed || !OwnsBoundInvocation(ownedInvocation, pipeline) || ownedInvocation.Lease is not { Completion.IsCompleted: false })
                    {
                        eventArgs.ResumeAction = DebuggerResumeAction.Continue;
                    }
                    else if (ReferenceEquals(_pipelineStopRequested, pipeline) || entry?.TryApplyRequestedStop(eventArgs) == true)
                    {
                        eventArgs.ResumeAction = DebuggerResumeAction.Stop;
                        _wasStoppedInDebugger = true;
                    }
                    else
                    {
                        RejectOwnedBreakpoint(ownedInvocation, unadmitted);
                    }
                    return;
                }
            }
        }

        var cursor = _runToCursorBreakpoint;
        var requestedCursor = _armedRunToCursor;
        var reachedCursor = isLocal && cursor is not null && requestedCursor is not null &&
            eventArgs.InvocationInfo.ScriptLineNumber == cursor.Line && eventArgs.InvocationInfo.OffsetInLine == cursor.Column &&
            SameCursorSourcePath(eventArgs.InvocationInfo.ScriptName, cursor.Script) &&
            eventArgs.Breakpoints.Any(breakpoint => breakpoint.Id == cursor.Id);
        ClearRunToCursorBreakpoint();
        if (ownedInvocation is not null && cursor is not null)
        {
            reachedCursor = reachedCursor && OwnedDebuggerNativeContext.GetSequencePoint(eventArgs.InvocationInfo) is { } hit &&
                SameCursorSourcePath(hit.File, cursor.Script) && (hit.StartLineNumber, hit.StartColumnNumber) == (cursor.Line, cursor.Column) &&
                string.Equals(hit.StartScriptPosition.GetFullScript(), requestedCursor!.SourceText, StringComparison.Ordinal);
            if (!reachedCursor && eventArgs.Breakpoints.Count == 1 && eventArgs.Breakpoints[0].Id == cursor.Id)
            {
                // A reloaded file can match the native breakpoint but must not advance the Locals baseline.
                lock (_debugSync)
                {
                    if (ReferenceEquals(_pipelineStopRequested, pipeline) || entry?.TryApplyRequestedStop(eventArgs) == true)
                    {
                        eventArgs.ResumeAction = DebuggerResumeAction.Stop;
                        _wasStoppedInDebugger = true;
                    }
                    else
                    {
                        eventArgs.ResumeAction = DebuggerResumeAction.Continue;
                    }
                }
                return;
            }
        }
        // A default can step into a real frame before the next default's frameless sequence point.
        var parameterStop = ownedInvocation is not null ? TryBuildOwnedParameterDefaultStop(ownedInvocation, eventArgs) : null;
        var steppedTrace = ownedInvocation is not null && parameterStop is null
            ? SnapshotSteppedTrace(ownedInvocation, eventArgs, writer)
            : null;
        var ownedWatchScopes = ownedInvocation is not null && parameterStop is null ? new Dictionary<int, PSVariable[]>() : null;
        var stopInfo = ReferenceEquals(sender, _activeProcessAttachBridge?.Debugger) && attachedDebugger is not null
            ? BuildProcessAttachStop(eventArgs, attachedDebugger)
            : parameterStop ?? BuildDebugStopInfo(eventArgs, attachedDebugger, hiddenBreakpointId: cursor?.Id,
                readOnlySnapshot: ownedInvocation is not null, ownedWatchScopes: ownedWatchScopes);
        if (reachedCursor)
        {
            var runningSource = stopInfo.CallStack.FirstOrDefault(frame => frame.Index == stopInfo.ActiveFrameIndex)?.DataTips?.SourceText;
            stopInfo = stopInfo with { WasRunToCursor = ownedInvocation is not null ||
                string.Equals(runningSource, requestedCursor!.SourceText, StringComparison.Ordinal) };
        }
        var resumeSource = new TaskCompletionSource<DebugResumeActionKind>(TaskCreationOptions.RunContinuationsAsynchronously);
        var attachedCallbackExit = attachedDebugger is null ? null : new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_debugSync)
        {
            if (TryStopUnpublishedOwnedEntry(ownedInvocation))
            {
                _debugVariableValues.Clear();
                return;
            }

            // The controller may have ended since the stop was raised. Do not park a late callback.
            if (_disposed || !ReferenceEquals(pipeline, _activePowerShell))
            {
                eventArgs.ResumeAction = DebuggerResumeAction.Continue;
                _debugVariableValues.Clear();
                return;
            }

            // A Stop issued while the controller was running must not strand a late child callback.
            if (ReferenceEquals(_pipelineStopRequested, pipeline))
            {
                eventArgs.ResumeAction = isLocal ? DebuggerResumeAction.Stop : DebuggerResumeAction.Continue;
                _wasStoppedInDebugger |= isLocal;
                _debugVariableValues.Clear();
                return;
            }

            if (isLocal && entry?.TryApplyRequestedStop(eventArgs) == true)
            {
                _wasStoppedInDebugger = true;
                _debugVariableValues.Clear();
                return;
            }

            if (ownedInvocation is not null)
            {
                if (!OwnsBoundInvocation(ownedInvocation, pipeline) || ownedInvocation.Lease is not { Completion.IsCompleted: false })
                {
                    eventArgs.ResumeAction = DebuggerResumeAction.Continue;
                    _debugVariableValues.Clear();
                    return;
                }

                if (!ownedInvocation.EntryPublished && !stopInfo.CallStack.Any(frame =>
                    frame.Index == stopInfo.ActiveFrameIndex && !frame.IsHostInfrastructure &&
                    SameCursorSourcePath(frame.ScriptPath, ownedInvocation.Request.SourcePath) &&
                    string.Equals(frame.DataTips?.SourceText, ownedInvocation.Request.ExpectedSavedFileText, StringComparison.Ordinal)))
                {
                    const string entryError = "The owned debugger could not verify its saved-script entry stop.";
                    ownedInvocation.SourceVerificationError = entryError;
                    eventArgs.ResumeAction = DebuggerResumeAction.Stop;
                    _wasStoppedInDebugger = true;
                    _debugVariableValues.Clear();
                    WriteEvent(writer, new ErrorReceivedEvent(entryError, DateTimeOffset.UtcNow));
                    return;
                }

                foreach (var point in imported)
                {
                    if (!IsVerifiedOwnedBreakpoint(ownedInvocation, stopInfo, eventArgs, point.Point))
                    {
                        // A native path match can be a different version loaded by this script.
                        // Fail this owned run explicitly rather than losing a concurrent Step or parking on stale text.
                        RejectOwnedBreakpoint(ownedInvocation, point);
                        return;
                    }
                }
                if (imported.Length != 0)
                {
                    foreach (var point in imported)
                    {
                        point.AdmittedHitCount = null;
                    }
                    stopInfo = stopInfo with { WasOwnedScriptBreakpoint = true };
                }

                if (!ownedInvocation.EntryPublished)
                {
                    ownedInvocation.EntryExecutionThread = Thread.CurrentThread;
                    ownedInvocation.EntryPublished = true;
                }
                ownedInvocation.ParameterDefaultStop = parameterStop is not null ? eventArgs.InvocationInfo : null;
                ownedInvocation.PauseStepOutPending = false;
            }

            stopInfo = stopInfo with
            {
                StopId = Interlocked.Increment(ref s_nextDebugStopId),
                WasPauseRequested = _debuggerPauseRequested
            };
            _debuggerPauseRequested = false;
            _pendingPickerAttachBreak = null;
            if (parameterStop is not null)
            {
                _debugVariableValues.Clear();
            }
            _debugResumeSource = resumeSource;
            _isDebuggerStopped = true;
            _currentDebugStopInfo = stopInfo;
            _completionDebugStop = stopInfo;
            _ownedWatchScopes = ownedWatchScopes;
            _attachedStopDebugger = attachedDebugger;
            _attachedCallbackExit = attachedCallbackExit;
            // Admission and publication are one decision; a running detach cannot slip between them.
            WriteEvent(writer, new DebuggerStoppedEvent(stopInfo, DateTimeOffset.UtcNow));
        }

        // Caller holds _debugSync. Admission may have committed before shutdown, but no
        // user statement may run without a live lease continuing the verified entry.
        bool TryStopUnpublishedOwnedEntry(OwnedDebugInvocation? invocation)
        {
            if (!isLocal || invocation is not { EntryPublished: false } || !OwnsBoundInvocation(invocation, pipeline) ||
                (!OwnedLaunchDisposalRequested && !invocation.OwnerCancellation.IsCancellationRequested))
            {
                return false;
            }
            eventArgs.ResumeAction = DebuggerResumeAction.Stop;
            _wasStoppedInDebugger = true;
            return true;
        }

        bool TryRejectUnverifiedOwnedBreakpoint()
        {
            // The verified entry identifies the execution thread. The controller's stored
            // event and the actual copied point identify the native failure, even if the
            // action could not attest a condition result. This does not grant control.
            lock (_debugSync)
            {
                if (!ReferenceEquals(_activeOwnedDebugInvocation?.EntryExecutionThread, Thread.CurrentThread))
                {
                    return false;
                }
            }
            var debugger = _runspace.Debugger;
            if (!ReferenceEquals(sender, debugger) || eventArgs.InvocationInfo is not { } position ||
                debugger.GetDebuggerStopArgs() is not { } nativeStop || !ReferenceEquals(nativeStop.InvocationInfo, position))
            {
                return false;
            }
            lock (_debugSync)
            {
                if (_disposed || _activeOwnedDebugInvocation is not { } invocation || !OwnsBoundInvocation(invocation, pipeline) ||
                    !ReferenceEquals(invocation.EntryExecutionThread, Thread.CurrentThread) ||
                    invocation.StopChosen || invocation.Lease is not { Completion.IsCompleted: false })
                {
                    return false;
                }
                var copied = invocation.NativeBreakpoints.FirstOrDefault(binding => !binding.IsTracepoint &&
                    eventArgs.Breakpoints.Any(point => ReferenceEquals(point, binding.Point)) &&
                    nativeStop.Breakpoints.Any(point => ReferenceEquals(point, binding.Point)));
                if (copied is null)
                {
                    return false;
                }
                if (ReferenceEquals(_pipelineStopRequested, pipeline) || OwnedLaunchDisposalRequested ||
                    invocation.OwnerCancellation.IsCancellationRequested || _debuggerEntry?.TryApplyRequestedStop(eventArgs) == true)
                {
                    eventArgs.ResumeAction = DebuggerResumeAction.Stop;
                    _wasStoppedInDebugger = true;
                }
                else
                {
                    RejectOwnedBreakpoint(invocation, copied);
                }
                return true;
            }
        }

        void RejectOwnedBreakpoint(OwnedDebugInvocation invocation, OwnedScriptBreakpointBinding binding)
        {
            var sourceError = $"The owned debugger could not verify the saved-source breakpoint at {binding.LocationLabel}.";
            invocation.RetireCondition();
            invocation.SourceVerificationError = sourceError;
            eventArgs.ResumeAction = DebuggerResumeAction.Stop;
            _wasStoppedInDebugger = true;
            _debugVariableValues.Clear();
            WriteEvent(writer, new ErrorReceivedEvent(sourceError, DateTimeOffset.UtcNow));
        }

        DebugResumeActionKind action;
        var errorPolicy = isLocal ? _activeExecutionWrapper?.ErrorPolicy : null;
        var policyAtStop = errorPolicy?.Value;

        try
        {
            // The wrapper owns this variable. Evaluations inside a stop must not inherit its Break action.
            if (policyAtStop is ActionPreference.Break)
                errorPolicy!.Value = ActionPreference.Continue;
            while (true)
            {
                IDebuggerRequest? request;
                lock (_debugSync)
                {
                    if (resumeSource.Task.IsCompleted)
                    {
                        action = resumeSource.Task.GetAwaiter().GetResult();
                        // The snapshot is scoped to this callback, not a line or a native hit
                        // count. Detach also returns Continue, but retires the lease first.
                        if ((action is DebugResumeActionKind.Continue or DebugResumeActionKind.StepInto or
                                DebugResumeActionKind.StepOver or DebugResumeActionKind.StepOut) &&
                            steppedTrace is { } trace && !stopInfo.WasPauseRequested && CanCaptureOwnedTracepoint(trace.Binding, writer))
                        {
                            PublishTracepoint(writer, trace.Point, trace.Registration, trace.Values);
                        }
                        break;
                    }

                    _debugCommandQueue.TryDequeue(out request);
                }

                if (request is null)
                {
                    Thread.Sleep(15);
                    continue;
                }

                request.Execute();
            }
        }
        finally
        {
            if (policyAtStop is ActionPreference.Break && errorPolicy!.Value is ActionPreference.Continue)
                errorPolicy.Value = policyAtStop;
            lock (_debugSync)
            {
                _debugResumeSource = null;
                _isDebuggerStopped = false;
                _currentDebugStopInfo = null;
                _completionDebugStop = null;
                _ownedWatchScopes = null;
                _debuggerLocalEditSlots = null;
                _ownedLocalNotes = null;
                _ownedLocalNoteDrafts.Clear();
                _ownedLocalCollectionDrafts.Clear();
                _attachedStopDebugger = null;
                _attachedCallbackExit = null;
                _debugVariableValues.Clear();
                while (_debugCommandQueue.TryDequeue(out var request))
                {
                    request.Retire();
                }
            }
        }

        eventArgs.ResumeAction = action switch
        {
            DebugResumeActionKind.StepInto => DebuggerResumeAction.StepInto,
            DebugResumeActionKind.StepOut => DebuggerResumeAction.StepOut,
            DebugResumeActionKind.StepOver => DebuggerResumeAction.StepOver,
            DebugResumeActionKind.Stop => DebuggerResumeAction.Stop,
            _ => DebuggerResumeAction.Continue
        };

        if (action == DebugResumeActionKind.Stop)
        {
            // Native debugger Stop can end the script without a PipelineStoppedException.
            _wasStoppedInDebugger = true;
        }

        WriteEvent(writer, new DebuggerResumedEvent(action, DateTimeOffset.UtcNow)
        {
            RunToCursorLine = action == DebugResumeActionKind.Continue ? _runToCursorBreakpoint?.Line : null
        });
        attachedCallbackExit?.TrySetResult();
    }

    private sealed class DebuggerEntry(string? wrapperScript, bool stopAtEntry, string? leasePath)
    {
        public string? WrapperScript { get; set; } = wrapperScript;
        public bool StopAtEntry { get; } = stopAtEntry;
        public string? LeasePath { get; } = leasePath;
        public FileStream? SourceLease;
        public volatile bool StopRequested;

        public bool ReleaseSourceLease()
        {
            var lease = Interlocked.Exchange(ref SourceLease, null);
            lease?.Dispose();
            return lease is not null;
        }

        public bool TryApplyRequestedStop(DebuggerStopEventArgs eventArgs)
        {
            if (!StopRequested)
            {
                return false;
            }

            eventArgs.ResumeAction = DebuggerResumeAction.Stop;
            return true;
        }
    }

    private void HandleBreakpointUpdated(object? sender, BreakpointUpdatedEventArgs eventArgs)
    {
        if (_installingRunToCursorBreakpoint && eventArgs.UpdateType == BreakpointUpdateType.Set && eventArgs.Breakpoint is LineBreakpoint cursor)
        {
            _runToCursorBreakpoint = cursor;
            return;
        }
        if (_runToCursorBreakpoint?.Id == eventArgs.Breakpoint.Id)
        {
            return;
        }

        if (_registeringWorkspaceBreakpoint && _pendingWorkspaceBreakpoint is null &&
            eventArgs.UpdateType == BreakpointUpdateType.Set)
        {
            _pendingWorkspaceBreakpoint = eventArgs.Breakpoint;
            return;
        }

        if (eventArgs.Breakpoint.Id == _replacingBreakpointId ||
            eventArgs.Breakpoint.Id == _pendingWorkspaceBreakpoint?.Id)
        {
            return;
        }

        if (eventArgs.UpdateType is BreakpointUpdateType.Enabled or BreakpointUpdateType.Disabled &&
            GetWorkspaceBreakpointState(eventArgs.Breakpoint) is { } state)
        {
            UpdateWorkspaceBreakpointState(state with { DesiredEnabled = eventArgs.UpdateType == BreakpointUpdateType.Enabled });
            return;
        }

        if (eventArgs.UpdateType == BreakpointUpdateType.Set &&
            GetWorkspaceBreakpointState(eventArgs.Breakpoint) is null)
        {
            _workspaceBreakpoints.Remove(eventArgs.Breakpoint.Id);
        }

        var breakpoint = ToBreakpointInfo(eventArgs.Breakpoint);
        var removed = eventArgs.UpdateType == BreakpointUpdateType.Removed;
        lock (_breakpointSync)
        {
            if (removed)
            {
                _breakpoints.Remove(breakpoint.Id);
                _workspaceBreakpoints.Remove(breakpoint.Id);
            }
            else
            {
                _breakpoints[breakpoint.Id] = (breakpoint, eventArgs.Breakpoint);
            }
        }

        WriteEvent(_activeEventWriter, new BreakpointChangedEvent(
            breakpoint,
            removed,
            DateTimeOffset.UtcNow));
    }

    private DebugStopInfo BuildDebugStopInfo(DebuggerStopEventArgs eventArgs, Debugger? attachedDebugger, bool newStop = true,
        int? hiddenBreakpointId = null, bool readOnlySnapshot = false, Dictionary<int, PSVariable[]>? ownedWatchScopes = null)
    {
        var owner = attachedDebugger ?? _runspace.Debugger;
        var callStack = owner.GetCallStack().ToArray();
        var callStackFrames = new List<DebugCallStackFrameInfo>(callStack.Length);
        var frameLocals = new IReadOnlyList<DebugVariableInfo>[callStack.Length];
        var verifiedScopes = new bool[callStack.Length];
        PSVariable[]? activeScope = null;
        var dataTipSources = new Dictionary<string, DebuggerDataTipSource>(StringComparer.Ordinal);

        for (var index = 0; index < callStack.Length; index++)
        {
            var frame = callStack[index];
            if (attachedDebugger is null)
            {
                var (scoped, locals) = RunWithoutBreakpoints(() =>
                {
                    var variables = GetVerifiedDebuggerScope(index + 1, frame);
                    return (variables, variables is null ? null : CaptureStoredLocals(variables));
                });
                frameLocals[index] = locals ?? CaptureStoredFrameLocals(frame);
                verifiedScopes[index] = scoped is not null;
                if (scoped is not null)
                {
                    ownedWatchScopes?.Add(index, scoped);
                }
                if (index == 0)
                {
                    activeScope = scoped;
                }
            }
            else
            {
                frameLocals[index] = CaptureStoredFrameLocals(frame);
                verifiedScopes[index] = true;
            }
        }
        _debuggerLocalChanges.Annotate(owner, callStack, frameLocals, verifiedScopes, newStop);

        var localStructure = new DebuggerLocalStructureCapture(allowMemberWatch: attachedDebugger is null);
        for (var index = 0; index < callStack.Length; index++)
        {
            var frame = callStack[index];
            var locals = frameLocals[index];
            DebugDataTipSnapshot? dataTips = null;
            if (!string.IsNullOrEmpty(frame.ScriptName) && frame.Position is { } position &&
                position.StartScriptPosition.GetFullScript() is { Length: > 0 } source)
            {
                if (!dataTipSources.TryGetValue(source, out var dataTipSource))
                {
                    dataTipSources[source] = dataTipSource = new DebuggerDataTipSource(source);
                }

                dataTips = dataTipSource.Capture(position.StartOffset, locals);
            }

            callStackFrames.Add(new DebugCallStackFrameInfo(
                index,
                frame.FunctionName,
                frame.ScriptName,
                frame.ScriptLineNumber,
                frame.Position?.StartColumnNumber ?? eventArgs.InvocationInfo.OffsetInLine,
                frame.GetScriptLocation(),
                [])
                { DataTips = dataTips, HasVerifiedLocalScope = verifiedScopes[index] });
        }

        MarkHostCallStackFrames(attachedDebugger, callStack, callStackFrames);
        var activeFrameIndex = FindActiveFrameIndex(callStackFrames, eventArgs);
        // Only the verified active owned frame contributes write capabilities to the detached tree.
        var ownsEditableScope = activeFrameIndex == 0 && activeScope is not null &&
            !callStackFrames[0].IsHostInfrastructure && OwnsEditableLocalScope(callStack[0]);
        var editableScope = ownsEditableScope && ownedWatchScopes is not null
            ? activeScope!.ToDictionary(variable => variable.Name, StringComparer.OrdinalIgnoreCase) : null;
        for (var index = 0; index < callStackFrames.Count; index++)
        {
            var projected = ProjectDebuggerLocals(frameLocals[index], verifiedScopes[index] ? localStructure : null,
                readOnlySnapshot || attachedDebugger is not null, index == 0 ? editableScope : null);
            callStackFrames[index] = callStackFrames[index] with { Locals = projected };
        }
        Dictionary<DebugVariableInfo, DebuggerLocalEditSlot>? localEditSlots = null;
        if (ownsEditableScope && (!readOnlySnapshot || ownedWatchScopes is not null))
        {
            localEditSlots = new(ReferenceEqualityComparer.Instance);
            var editableLocals = CaptureEditableDebuggerLocals(activeScope!, frameLocals[0], callStackFrames[0].Locals, localEditSlots);
            callStackFrames[0] = callStackFrames[0] with { Locals = editableLocals };
        }
        var activeLocals = activeFrameIndex >= 0 && activeFrameIndex < frameLocals.Length
            ? frameLocals[activeFrameIndex]
            : Array.Empty<DebugVariableInfo>();
        var publishedLocals = activeFrameIndex >= 0 && activeFrameIndex < callStackFrames.Count
            ? callStackFrames[activeFrameIndex].Locals
            : activeLocals;
        var values = activeLocals
            .GroupBy(static local => local.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(static group => group.Key, static group => group.Last().RawValue, StringComparer.OrdinalIgnoreCase);
        var activeFrame = activeFrameIndex >= 0 && activeFrameIndex < callStack.Length
            ? callStack[activeFrameIndex]
            : callStack.FirstOrDefault();

        lock (_debugSync)
        {
            _debugVariableValues = values;
            _debuggerLocalEditSlots = localEditSlots;
            _ownedLocalNotes = editableScope is null ? null : localStructure.EditableNotes;
        }

        return new DebugStopInfo(
            eventArgs.InvocationInfo.ScriptName ?? string.Empty,
            eventArgs.InvocationInfo.ScriptLineNumber,
            eventArgs.InvocationInfo.OffsetInLine,
            activeFrame?.FunctionName ?? string.Empty,
            eventArgs.InvocationInfo.InvocationName ?? string.Empty,
            activeFrameIndex,
            eventArgs.Breakpoints.Where(breakpoint => breakpoint.Id != hiddenBreakpointId)
                .Select(breakpoint => ToBreakpointInfo(breakpoint, includeWorkspaceMetadata: attachedDebugger is null)).ToArray(),
            callStackFrames,
            publishedLocals) { IsAttachedRunspace = attachedDebugger is not null };
    }

    private PSVariable[]? GetVerifiedDebuggerScope(int scopeIndex, CallStackFrame frame)
    {
        using var output = new PSDataCollection<PSObject>();
        var command = new PSCommand()
            .AddScript("param($cmd, $index) & $cmd -Scope $index -ErrorAction Ignore", useLocalScope: true)
            .AddArgument(s_getDebuggerScopeVariableCommand)
            .AddArgument(scopeIndex);
        _runspace.Debugger.ProcessCommand(command, output);

        var variables = output.Select(static item => item.BaseObject).OfType<PSVariable>().ToArray();
        // Call stack depth is not scope depth across dot-sourced blocks and module boundaries.
        var invocation = variables.FirstOrDefault(static variable =>
            string.Equals(variable.Name, "MyInvocation", StringComparison.OrdinalIgnoreCase) && IsStoredDebuggerVariable(variable));
        return invocation is not null && ReferenceEquals(invocation.Value, frame.InvocationInfo)
            ? variables
            : null;
    }

    private static IReadOnlyList<DebugVariableInfo> CaptureStoredFrameLocals(CallStackFrame frame) =>
        CaptureStoredLocals(frame.GetFrameVariables().Values);

    private static IReadOnlyList<DebugVariableInfo> CaptureStoredLocals(IEnumerable<PSVariable> variables)
    {
        var locals = new List<DebugVariableInfo>();
        foreach (var variable in variables)
        {
            if (HiddenDebuggerLocals.Contains(variable.Name) || !IsStoredDebuggerVariable(variable))
            {
                continue;
            }

            locals.Add(DebuggerLocalPreview.Capture(variable.Name, variable.Value));
        }

        return locals.OrderBy(static local => local.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static bool IsStoredDebuggerVariable(PSVariable variable)
    {
        // Value is virtual. Read only stored variables and the engine's tuple-backed locals.
        return variable.GetType() == typeof(PSVariable) || IsTupleDebuggerLocal(variable);
    }

    private static int FindActiveFrameIndex(
        IReadOnlyList<DebugCallStackFrameInfo> frames,
        DebuggerStopEventArgs eventArgs)
    {
        for (var index = 0; index < frames.Count; index++)
        {
            var frame = frames[index];
            if (string.Equals(frame.ScriptPath ?? string.Empty, eventArgs.InvocationInfo.ScriptName ?? string.Empty, StringComparison.OrdinalIgnoreCase) &&
                frame.Line == eventArgs.InvocationInfo.ScriptLineNumber)
            {
                return index;
            }
        }

        for (var index = 0; index < frames.Count; index++)
        {
            var frame = frames[index];
            if (string.Equals(frame.FunctionName, eventArgs.InvocationInfo.InvocationName, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        return frames.Count > 0 ? frames.Count - 1 : 0;
    }

    private bool TryResumeDebugger(DebugResumeActionKind action, long? expectedStopId = null)
    {
        lock (_debugSync)
        {
            if (_activeOwnedDebugInvocation is not null || _workbenchWatchEvaluation is not null || _workbenchConsoleEvaluation is not null ||
                (expectedStopId is { } stopId && (_disposed || _completionDebugStop?.StopId != stopId)))
            {
                return false;
            }

            if (_debugResumeSource?.TrySetResult(action) != true)
                return false;

            if (action == DebugResumeActionKind.Stop)
                _activeEventWriter?.StopDataAdmission();

            InterruptWorkbenchCompletionOnResume();
            return true;
        }
    }

    private static string GetVariableName(KeyValuePair<string, PSVariable> entry) => entry.Key;

    private static object? GetVariableValue(KeyValuePair<string, PSVariable> entry) => entry.Value.Value;

    private static string GetVariableName(DictionaryEntry entry) => entry.Key?.ToString() ?? string.Empty;

    private static object? GetVariableValue(DictionaryEntry entry) =>
        entry.Value is PSVariable variable ? variable.Value : entry.Value;

    internal void WriteHostText(string text, bool appendNewLine)
    {
        var writer = _activeEventWriter;
        var canWait = CanWaitForHostOutput();
        string normalized;
        string prefix;
        int lastNewline;
        lock (_consoleSync)
        {
            if (_suppressWatchHostOutput)
            {
                return;
            }

            normalized = StripAnsiSequences(text).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            if (_ownedImmediateOutput is { } immediate)
            {
                immediate.Write(normalized, appendNewLine);
                return;
            }
            if (appendNewLine)
                normalized += "\n";

            lastNewline = normalized.LastIndexOf('\n');
            if (lastNewline < 0)
            {
                _pendingConsoleLine.Append(normalized);
                return;
            }

            prefix = _pendingConsoleLine.ToString();
            _pendingConsoleLine.Clear();
            _pendingConsoleLine.Append(normalized.AsSpan(lastNewline + 1));
            if (!canWait || _capturedConsoleLines is not null)
            {
                PublishLines(waitForReader: false);
                return;
            }
        }

        // A single host write can contain many lines. Don't stage it as a list of events
        // before admission, and never wait for the reader under _consoleSync.
        PublishLines(waitForReader: true);

        void PublishLines(bool waitForReader)
        {
            for (var start = 0; start <= lastNewline;)
            {
                var end = normalized.IndexOf('\n', start);
                var line = start == 0 && prefix.Length != 0
                    ? string.Concat(prefix, normalized.AsSpan(0, end))
                    : normalized[start..end];
                var update = new ConsoleTextReceivedEvent(line, DateTimeOffset.UtcNow);
                if (waitForReader)
                {
                    if (writer?.PublishData(update) != true)
                    {
                        lock (_consoleSync)
                        {
                            if (ReferenceEquals(writer, _activeEventWriter) && writer?.DataAdmissionStopped == true)
                                _pendingConsoleLine.Clear();
                        }
                        return;
                    }
                }
                else
                {
                    CaptureConsoleLineLocked(line);
                    WriteEvent(writer, update);
                }
                start = end + 1;
            }
        }
    }

    internal void ClearHostText()
    {
        var writer = _activeEventWriter;
        var canWait = CanWaitForHostOutput();
        lock (_consoleSync)
        {
            if (_suppressWatchHostOutput)
            {
                return;
            }
            if (_ownedImmediateOutput is { } immediate)
            {
                immediate.Clear();
                return;
            }

            _pendingConsoleLine.Clear();
            canWait &= _capturedConsoleLines is null;
            _capturedConsoleLines?.Clear();
        }

        PublishHostOutput(writer, new ConsoleClearedEvent(DateTimeOffset.UtcNow), canWait);
    }

    // Debugger evaluations can be canceled without stopping their parked pipeline.
    private bool CanWaitForHostOutput() =>
        !_isDebuggerStopped && !Monitor.IsEntered(_pipelineSync) && !Monitor.IsEntered(_debugSync);

    private static void PublishHostOutput(ExecutionEventStream? owner, SessionEvent output, bool canWait)
    {
        if (canWait)
            owner?.PublishData(output);
        else
            owner?.PublishControl(output);
    }

    private ScriptBlock CompileEditorScript(string text, string sourcePath)
    {
        // Parse only after explicit execution has reserved the target runspace. A using
        // directive can load modules, and must resolve them relative to the editor file.
        var previous = Runspace.DefaultRunspace;
        try
        {
            Runspace.DefaultRunspace = _runspace;
            var ast = Parser.ParseInput(text, sourcePath, out _, out var errors);
            return errors.Length == 0 ? ast.GetScriptBlock() : throw new ParseException(errors);
        }
        finally
        {
            Runspace.DefaultRunspace = previous;
        }
    }

    private static ExecutionWrapper BuildExecutionScript(ExecutionRequest request, bool editorDocument)
    {
        const string formatting = "$PSStyle.OutputRendering = 'PlainText'\n";
        if (editorDocument)
        {
            // Dot-source the captured draft without injecting a user-visible variable.
            const string invocation = formatting + ". ($args[0])";
            return new(invocation, formatting.Length, invocation.Length, IsFileInvocation: true);
        }

        var hasCapturedSource = request.FileTextOverride is not null || request.ExpectedSavedFileText is not null;
        var arguments = request.ScriptLaunch is not null ? "$__psaDebugScript, $__psaNamed, $__psaPositional" : "$__psaDebugScript";
        if (request.BreakOnErrors)
            arguments += ", $__psaErrorPolicy";
        var parameters = hasCapturedSource ? "param(" + arguments + ")\n" : "";
        var prefix = parameters + formatting +
            (request.BreakOnErrors ? "$ExecutionContext.SessionState.PSVariable.Set($__psaErrorPolicy)\n" : "") + ". {\n";
        var body = request.ScriptLaunch is not null ? "& $__psaDebugScript @__psaNamed @__psaPositional" :
            hasCapturedSource ? "& $__psaDebugScript" : request.ScriptText;
        return new ExecutionWrapper(prefix + body + "\n}", prefix.Length, prefix.Length + body.Length,
            request.Kind == ExecutionKind.File,
            request.BreakOnErrors ? new PSVariable("ErrorActionPreference", ActionPreference.Break) : null);
    }

    private sealed record CapturedOutputEvent(PSObject? Input, DateTimeOffset Timestamp) : SessionEvent(Timestamp);
    private sealed record PipelineFinishedEvent(string ScriptText, bool WasStopped, IReadOnlyList<string> Errors,
        DateTimeOffset Timestamp, string? DebugSourceError)
        : SessionEvent(Timestamp);

    private static Task ProjectExecutionEventsAsync(ExecutionEventStream events, bool recordOutput)
    {
        var outputObjects = new List<object?>();
        var archive = recordOutput ? new PipelineOutputRecorder() : null;
        return events.ProjectAsync(Project);

        SessionEvent Project(SessionEvent sessionEvent)
        {
            if (sessionEvent is CapturedOutputEvent captured)
            {
                object? value = captured.Input;
                string text;
                try
                {
                    value = UnwrapPsObject(captured.Input);
                    text = captured.Input is null ? string.Empty : CapturedOutputLabels.DescribePassiveIdentity(captured.Input);
                }
                catch (Exception)
                {
                    text = value?.GetType().Name ?? string.Empty;
                }

                outputObjects.Add(value);
                archive?.Add(value, text);
                return new OutputReceivedEvent(text, value, captured.Timestamp);
            }
            if (sessionEvent is ConsoleClearedEvent)
            {
                archive?.Clear();
            }
            if (sessionEvent is PipelineFinishedEvent finished)
            {
                var summary = new ExecutionSummary(finished.ScriptText, finished.WasStopped, outputObjects.AsReadOnly(), finished.Errors)
                {
                    DebugSourceError = finished.DebugSourceError,
                    CapturedOutput = archive?.Finish()
                };
                return new ExecutionCompletedEvent(summary, finished.Timestamp);
            }
            return sessionEvent;
        }
    }

    private static object? UnwrapPsObject(object? value)
    {
        while (value is PSObject psObject)
        {
            if (ShouldPreservePsObject(psObject))
            {
                return psObject;
            }

            value = psObject.BaseObject;
        }

        return value;
    }

    private static bool ShouldPreservePsObject(PSObject psObject)
    {
        if (psObject.BaseObject is PSCustomObject)
        {
            return true;
        }

        foreach (var property in psObject.Properties)
        {
            if (property is null)
            {
                continue;
            }

            if (property.MemberType is PSMemberTypes.NoteProperty or PSMemberTypes.ScriptProperty or PSMemberTypes.AliasProperty)
            {
                return true;
            }
        }

        return false;
    }

    private void ResetPendingConsoleBuffer()
    {
        lock (_consoleSync)
        {
            _pendingConsoleLine.Clear();
        }
    }

    private void FlushPendingConsoleBuffer()
    {
        lock (_consoleSync)
        {
            if (_pendingConsoleLine.Length == 0)
            {
                return;
            }

            var line = _pendingConsoleLine.ToString();
            CaptureConsoleLineLocked(line);
            WriteEvent(_activeEventWriter, new ConsoleTextReceivedEvent(line, DateTimeOffset.UtcNow));
            _pendingConsoleLine.Clear();
        }
    }

    private void BeginConsoleCapture()
    {
        lock (_consoleSync)
        {
            _capturedConsoleLines = [];
        }
    }

    private IReadOnlyList<string> EndConsoleCapture()
    {
        lock (_consoleSync)
        {
            var lines = _capturedConsoleLines?.ToArray() ?? [];
            _capturedConsoleLines = null;
            return lines;
        }
    }

    private void CaptureConsoleLineLocked(string line)
    {
        _capturedConsoleLines?.Add(line);
    }

    private static string StripAnsiSequences(string text) => AnsiSequenceRegex.Replace(text, string.Empty);

    private static string NormalizePromptText(string text) =>
        StripAnsiSequences(text)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Trim('\n');

    private string BuildFallbackPrompt()
    {
        try
        {
            if (_runspace.SessionStateProxy.GetVariable("PWD") is PathInfo currentPath &&
                !string.IsNullOrWhiteSpace(currentPath.Path))
            {
                return $"PS {currentPath.Path}> ";
            }
        }
        catch (Exception)
        {
        }

        return "PS> ";
    }

    private static string GetOutputDisplayText(object? value)
    {
        if (value is null)
        {
            return string.Empty;
        }

        if (value is string text)
        {
            return text;
        }

        var directText = SafeObjectToString(value);
        var type = value.GetType();
        if (!string.IsNullOrWhiteSpace(directText) &&
            !string.Equals(directText, type.FullName, StringComparison.Ordinal) &&
            !string.Equals(directText, type.Name, StringComparison.Ordinal))
        {
            return directText;
        }

        var psProperties = PSObject.AsPSObject(value).Properties
            .Where(static property => property is not null && property.IsGettable)
            .Take(6)
            .Select(property =>
            {
                try
                {
                    return $"{property.Name}={SafeObjectToString(property.Value)}";
                }
                catch (Exception exception)
                {
                    return $"{property.Name}=<error: {exception.Message}>";
                }
            })
            .Where(static textValue => !string.IsNullOrWhiteSpace(textValue))
            .ToArray();

        if (psProperties.Length > 0)
        {
            return string.Join("; ", psProperties);
        }

        var properties = type.GetProperties()
            .Where(static property => property.GetIndexParameters().Length == 0)
            .Take(6)
            .Select(property =>
            {
                try
                {
                    return $"{property.Name}={SafeObjectToString(property.GetValue(value))}";
                }
                catch (Exception exception)
                {
                    return $"{property.Name}=<error: {exception.Message}>";
                }
            })
            .Where(static textValue => !string.IsNullOrWhiteSpace(textValue))
            .ToArray();

        return properties.Length > 0
            ? string.Join("; ", properties)
            : type.Name;
    }

    private static string SafeObjectToString(object? value)
    {
        try
        {
            return SensitiveOutputDisplay.GetMarker(value) ?? value?.ToString() ?? string.Empty;
        }
        catch (Exception exception)
        {
            return $"<error: {exception.Message}>";
        }
    }

    private bool TryEvaluateStoppedExpression(string commandText, int frameIndex, out object? value)
    {
        value = null;
        var expression = NormalizeDebuggerExpression(commandText);
        if (string.IsNullOrWhiteSpace(expression) || expression[0] != '$')
        {
            return false;
        }

        var firstDot = expression.IndexOf('.');
        var variableToken = firstDot >= 0 ? expression[..firstDot] : expression;
        var members = firstDot >= 0
            ? expression[(firstDot + 1)..].Split('.', StringSplitOptions.RemoveEmptyEntries)
            : Array.Empty<string>();

        Dictionary<string, object?> variables;
        lock (_debugSync)
        {
            variables = frameIndex <= 0
                ? new Dictionary<string, object?>(_debugVariableValues, StringComparer.OrdinalIgnoreCase)
                : GetDebugVariableValuesForFrame(frameIndex);
        }

        if (!variables.TryGetValue(variableToken.TrimStart('$'), out value) &&
            !variables.TryGetValue(variableToken, out value))
        {
            value = TryGetDebuggerVariableValue(variableToken);
            if (value is null)
            {
                return false;
            }
        }

        foreach (var member in members)
        {
            if (!TryReadMemberValue(value, member, out value))
            {
                return false;
            }
        }

        return true;
    }

    private ExecutionSummary? ExecuteDebuggerCommandWhileStopped(string commandText, int frameIndex,
        DebuggerConsoleRequest? request = null, NativePausedWatchEvaluation? evaluation = null)
    {
        using var output = new PSDataCollection<PSObject>();
        var trimmedCommand = commandText.Trim();
        var remote = _activeProcessAttachBridge?.Debugger;
        if (remote is not null && trimmedCommand.ToLowerInvariant() is "q" or "quit" or "exit")
            trimmedCommand = "detach";
        var isDetach = _attachedStopDebugger is not null &&
            (string.Equals(trimmedCommand, "detach", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(trimmedCommand, "d", StringComparison.OrdinalIgnoreCase));
        if (isDetach && !TryResumeDebugger(DebugResumeActionKind.Continue))
        {
            // Reserve release before asking the SDK to detach. Do not publish a command that lost this stop.
            return null;
        }

        if (request is not null)
        {
            WriteEvent(_activeEventWriter, new DebuggerCommandStartedEvent(request, DateTimeOffset.UtcNow)
            {
                CanInterrupt = evaluation is not null
            });
        }

        var isResume = isDetach || NativeDebuggerResumeCommands.Contains(trimmedCommand);
        var attachedCallerFrame = _attachedStopDebugger is not null && frameIndex != _currentDebugStopInfo?.ActiveFrameIndex;
        var outputObjects = new List<object?>();
        var errors = new List<string>();
        DebugStopInfo? updatedStopInfo = null;
        DebugResumeActionKind? resumeAction = null;
        BeginConsoleCapture();

        try
        {
            if (!isResume)
            {
                if (attachedCallerFrame)
                {
                    throw new InvalidOperationException("Select the stopped frame to evaluate a command in the attached runspace.");
                }
                if (_attachedStopDebugger is null && IsUnverifiedCallerScope(frameIndex))
                {
                    throw new InvalidOperationException(UnverifiedCallerScope);
                }
            }

            try
            {
                resumeAction = !isResume && _attachedStopDebugger is null && frameIndex > 0
                    ? InvokeCallerDebuggerCommand(frameIndex, commandText, ProcessCommand)
                    : ProcessCommand(isResume ? trimmedCommand : commandText);

                DebugResumeActionKind? ProcessCommand(string script)
                {
                    // The SDK keeps this string by reference when it clones a command.
                    if (evaluation is not null && TrackDebuggerConsoleCommand(evaluation, script = new string(script.AsSpan())))
                        return null;
                    var command = new PSCommand().AddScript(script, useLocalScope: true);
                    return (remote ?? _runspace.Debugger).ProcessCommand(command, output).ResumeAction switch
                    {
                        DebuggerResumeAction.Continue => DebugResumeActionKind.Continue,
                        DebuggerResumeAction.StepInto => DebugResumeActionKind.StepInto,
                        DebuggerResumeAction.StepOver => DebugResumeActionKind.StepOver,
                        DebuggerResumeAction.StepOut => DebugResumeActionKind.StepOut,
                        DebuggerResumeAction.Stop => DebugResumeActionKind.Stop,
                        _ => null
                    };
                }
            }
            catch (PipelineStoppedException) when (WasDebuggerConsoleInterrupted(evaluation))
            {
                // Keep any output produced before the nested pipeline stopped.
            }
            finally
            {
                if (evaluation is not null && TrackDebuggerConsoleCommand(evaluation, null))
                {
                    resumeAction = null;
                }
            }
            if (isDetach)
            {
                _debuggerLocalChanges.Reset();
            }
            if (resumeAction is null && remote is null)
            {
                FlushPendingConsoleBuffer();
                updatedStopInfo = BuildCurrentDebugStopInfo();
            }

            foreach (var item in output)
            {
                if (remote is not null && item.BaseObject is ErrorRecord error)
                {
                    errors.Add(error.ToString());
                    WriteEvent(_activeEventWriter, new ErrorReceivedEvent(errors[^1], DateTimeOffset.UtcNow));
                }
                else
                    PublishValue(item.BaseObject, item);
            }

            if (remote is null && resumeAction is null && !WasDebuggerConsoleInterrupted(evaluation) && outputObjects.Count == 0 &&
                TryEvaluateStoppedExpression(commandText, frameIndex, out var evaluatedValue))
            {
                PublishValue(evaluatedValue, evaluatedValue);
            }
        }
        catch (RuntimeException runtimeException)
        {
            errors.Add(runtimeException.Message);
            WriteEvent(_activeEventWriter, new ErrorReceivedEvent(runtimeException.Message, DateTimeOffset.UtcNow));
        }
        catch (Exception exception)
        {
            errors.Add(exception.Message);
            WriteEvent(_activeEventWriter, new ErrorReceivedEvent(exception.Message, DateTimeOffset.UtcNow));
        }
        finally
        {
            foreach (var consoleLine in EndConsoleCapture())
            {
                if (!string.IsNullOrWhiteSpace(consoleLine))
                {
                    outputObjects.Add(consoleLine);
                }
            }
        }

        var summary = new ExecutionSummary(commandText, WasDebuggerConsoleInterrupted(evaluation), outputObjects.AsReadOnly(), errors.AsReadOnly(), updatedStopInfo)
        {
            DebuggerResumeAction = resumeAction
        };
        if (evaluation is not null)
        {
            ReleaseDebuggerConsoleEvaluation(evaluation);
        }
        WriteEvent(_activeEventWriter, new DebuggerCommandCompletedEvent(DateTimeOffset.UtcNow)
        {
            SubmissionId = request?.SubmissionId,
            StopId = request?.StopId ?? 0,
            Summary = request is null ? null : summary
        });
        if (resumeAction is { } action && !isDetach)
        {
            TryResumeDebugger(action);
        }

        return summary;

        void PublishValue(object? value, object? displaySource)
        {
            string text;
            if (_attachedStopDebugger is not null)
            {
                // Attached objects may outlive this stop in another runspace. Keep scalar
                // values, not live object handles that history could reopen in the controller.
                var (typeName, capturedText) = DebuggerLocalPreview.Describe(value);
                text = capturedText ?? $"<{typeName}>";
                value = DebuggerLocalPreview.TryGetScalarSnapshot(value, out var scalar) ? scalar : text;
            }
            else
            {
                text = GetOutputDisplayText(displaySource);
            }
            outputObjects.Add(value);
            WriteEvent(_activeEventWriter, new OutputReceivedEvent(text, value, DateTimeOffset.UtcNow)
            {
                WriteToTranscript = request is not null
            });
        }
    }

    private DebuggerWatchResult EvaluatePausedWatchWhileStopped(string expression, int frameIndex,
        Func<string?, bool>? trackOwnedCommand = null)
    {
        using var output = new PSDataCollection<PSObject>();
        var values = new List<object?>();
        var errors = new List<string>();
        var displayValue = string.Empty;

        lock (_consoleSync)
        {
            // Leave the suspended pipeline's pending host text untouched, including on Clear-Host.
            _suppressWatchHostOutput = true;
        }

        try
        {
            var discardOutput = false;
            try
            {
                var script = $"({expression}\n)";
                _ = frameIndex > 0 ? InvokeCallerDebuggerCommand(frameIndex, script, ProcessWatch) : ProcessWatch(script);
            }
            finally
            {
                discardOutput = trackOwnedCommand?.Invoke(null) == true;
            }
            if (discardOutput)
            {
                return new DebuggerWatchResult([], []);
            }

            // ProcessCommand merges streams into its private output collection.
            foreach (var item in output)
            {
                switch (item.BaseObject)
                {
                    case ErrorRecord error:
                        errors.Add(error.ToString());
                        break;
                    case InformationalRecord or InformationRecord or ProgressRecord:
                        break;
                    default:
                        values.Add(UnwrapPsObject(item));
                        break;
                }
            }

            if (errors.Count == 0)
            {
                // Formatting can also invoke getters. Keep it on the stopped thread under the same isolation.
                displayValue = string.Join(", ", values.Select(static value => value is null ? "<null>" : GetOutputDisplayText(value)));
            }
        }
        catch (Exception exception)
        {
            errors.Add(exception.Message);
        }
        finally
        {
            lock (_consoleSync)
            {
                _suppressWatchHostOutput = false;
            }
        }

        return new DebuggerWatchResult(values.AsReadOnly(), errors.AsReadOnly(), displayValue);

        DebuggerCommandResults ProcessWatch(string script)
        {
            trackOwnedCommand?.Invoke(script);
            return _runspace.Debugger.ProcessCommand(new PSCommand().AddScript(script, useLocalScope: true), output);
        }
    }

    private bool TryReadStoredWatchVariable(VariablePath path, int frameIndex, out object? value)
    {
        value = null;
        if (_activeProcessAttachBridge is not null)
        {
            if (!(path.IsUnqualified || path.IsLocal) || _currentDebugStopInfo is not { } stop || frameIndex != stop.ActiveFrameIndex)
                return false;

            var name = path.IsLocal ? path.UserPath[(path.UserPath.IndexOf(':') + 1)..] : path.UserPath;
            var local = stop.Locals.FirstOrDefault(local => !local.IsTypeOnly && string.Equals(local.Name, name, StringComparison.OrdinalIgnoreCase));
            if (local is null) return false;
            value = local.RawValue;
            return true;
        }
        var attachedDebugger = _attachedStopDebugger;
        if (!(path.IsUnqualified || path.IsLocal || path.IsGlobal) ||
            (path.IsGlobal && attachedDebugger is not null) ||
            (attachedDebugger ?? _runspace.Debugger).GetCallStack().ElementAtOrDefault(frameIndex) is not { } frame)
        {
            return false;
        }

        PSVariable? variable;
        if (path.IsGlobal)
        {
            variable = _watchSessionState.PSVariable.Get(path.UserPath);
        }
        else
        {
            var name = path.IsLocal ? path.UserPath[(path.UserPath.IndexOf(':') + 1)..] : path.UserPath;
            frame.GetFrameVariables().TryGetValue(name, out variable);
            // The active non-module frame can also see variables stored outside its compiled local tuple.
            if (variable is null && attachedDebugger is null && frameIndex == 0 && frame.InvocationInfo.MyCommand?.Module is null)
            {
                variable = _watchSessionState.PSVariable.Get(path.UserPath);
            }
        }

        if (variable is null || !IsStoredDebuggerVariable(variable))
        {
            return false;
        }
        value = variable.Value;
        return true;
    }

    private DebugStopInfo? BuildCurrentDebugStopInfo()
    {
        var stopArgs = (_attachedStopDebugger ?? _runspace.Debugger).GetDebuggerStopArgs();
        if (stopArgs is null)
        {
            return null;
        }

        lock (_debugSync)
        {
            if (ReferenceEquals(_activeOwnedDebugInvocation?.ParameterDefaultStop, stopArgs.InvocationInfo))
            {
                return _completionDebugStop; // There is no verified scope to refresh at this sequence point.
            }
        }

        var stopInfo = BuildDebugStopInfo(stopArgs, _attachedStopDebugger, newStop: false);
        lock (_debugSync)
        {
            if (_completionDebugStop is not { } originalStop)
            {
                return null;
            }

            stopInfo = stopInfo with
            {
                StopId = originalStop.StopId,
                WasPauseRequested = originalStop.WasPauseRequested,
                WasRunToCursor = originalStop.WasRunToCursor,
                Breakpoints = originalStop.Breakpoints
            };
            _currentDebugStopInfo = stopInfo;
        }

        return stopInfo;
    }

    private Dictionary<string, object?> GetDebugVariableValuesForFrame(int frameIndex)
    {
        if (_currentDebugStopInfo is null || frameIndex < 0 || frameIndex >= _currentDebugStopInfo.CallStack.Count)
        {
            return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        }

        return _currentDebugStopInfo.CallStack[frameIndex].Locals
            .GroupBy(static local => local.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(static group => group.Key, static group => group.Last().RawValue, StringComparer.OrdinalIgnoreCase);
    }

    // The stopped frame uses native evaluation directly. A caller requires a verified
    // invocation before using either its native scope or the stored-variable fallback.
    private bool IsUnverifiedCallerScope(int frameIndex) => frameIndex > 0 &&
        _currentDebugStopInfo?.CallStack.Any(frame => frame.Index == frameIndex && frame.HasVerifiedLocalScope) != true;

    private static string BuildFrameScopedDebuggerScript(string commandText, int scopeIndex) =>
        $$"""
        $__psaFrameVariables = Microsoft.PowerShell.Utility\Get-Variable -Scope {{scopeIndex}}
        & {
            foreach ($__psaVar in $__psaFrameVariables) {
                # Some engine variables already exist in the child scope and cannot be replaced.
                Microsoft.PowerShell.Utility\Set-Variable -Name $__psaVar.Name -Value $__psaVar.Value -Scope Local -ErrorAction Ignore
            }

        {{commandText}}
        }
        """;

    private static readonly HashSet<string> HiddenDebuggerLocals = new(StringComparer.OrdinalIgnoreCase)
    {
        "?", "^", "$", "true", "false", "null", "args", "ConfirmPreference", "DebugPreference",
        "EnabledExperimentalFeatures", "Error", "ErrorActionPreference", "ErrorView", "ExecutionContext",
        "FormatEnumerationLimit", "HOME", "Host", "InformationPreference", "IsCoreCLR", "IsLinux",
        "IsMacOS", "IsWindows", "input", "MaximumHistoryCount", "NestedPromptLevel", "OutputEncoding", "PID",
        "ProgressPreference", "PSCulture", "PSBoundParameters", "PSDebugContext", "PSDefaultParameterValues",
        "PSEdition", "PSEmailServer", "PSHOME", "PSNativeCommandArgumentPassing", "PSNativeCommandUseErrorActionPreference",
        "PSSessionApplicationName", "PSSessionConfigurationName", "PSSessionOption", "PSStyle", "PSUICulture",
        "PSVersionTable", "PWD", "ShellId", "StackTrace", "VerbosePreference", "WarningPreference",
        "WhatIfPreference", "MyInvocation", "PSScriptRoot", "PSCommandPath"
    };

    private object? TryGetDebuggerVariableValue(string variableToken)
    {
        var normalizedName = variableToken.TrimStart('$');
        var candidates = new[]
        {
            normalizedName,
            variableToken,
            $"local:{normalizedName}",
            $"script:{normalizedName}",
            $"global:{normalizedName}"
        };

        foreach (var candidate in candidates)
        {
            try
            {
                var result = _runspace.SessionStateProxy.GetVariable(candidate);
                if (result is not null)
                {
                    return result;
                }
            }
            catch (Exception)
            {
            }
        }

        return null;
    }

    private static string NormalizeDebuggerExpression(string commandText)
    {
        var trimmed = commandText.Trim();
        const string prefix = "Write-Output (";
        if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && trimmed.EndsWith(')'))
        {
            return trimmed.Substring(prefix.Length, trimmed.Length - prefix.Length - 1).Trim();
        }

        return trimmed;
    }

    private static bool TryReadMemberValue(object? source, string memberName, out object? value)
    {
        value = null;
        if (source is null)
        {
            return false;
        }

        var psProperty = PSObject.AsPSObject(source).Properties[memberName];
        if (psProperty is not null)
        {
            value = psProperty.Value;
            return true;
        }

        var property = source.GetType().GetProperty(memberName);
        if (property is not null && property.GetIndexParameters().Length == 0)
        {
            value = property.GetValue(source);
            return true;
        }

        var field = source.GetType().GetField(memberName);
        if (field is not null)
        {
            value = field.GetValue(source);
            return true;
        }

        return false;
    }

    private static void WriteEvent(ExecutionEventStream? writer, SessionEvent sessionEvent)
    {
        writer?.PublishControl(sessionEvent);
    }

    private static HelpContent NormalizeHelpContent(HelpContent help, string query)
    {
        var normalizedDescription = help.DescriptionParagraphs?.Where(static item => !string.IsNullOrWhiteSpace(item)).ToArray() ?? [];
        var normalizedExamples = help.Examples?
            .Select(static example => new HelpExample(
                example.Title ?? string.Empty,
                example.Introduction?.Where(static item => !string.IsNullOrWhiteSpace(item)).ToArray() ?? [],
                example.Code ?? string.Empty,
                example.Remarks?.Where(static item => !string.IsNullOrWhiteSpace(item)).ToArray() ?? []))
            .Where(static example => example.HasRenderableContent)
            .ToArray() ?? [];
        var normalizedOnlineHelpUri = string.IsNullOrWhiteSpace(help.OnlineHelpUri) ? null : help.OnlineHelpUri;
        var normalizedRawText = help.RawText ?? string.Empty;
        var isPartialLocalHelp = help.IsPartialLocalHelp
            || DetectPartialLocalHelp(normalizedRawText, normalizedDescription, normalizedExamples, normalizedOnlineHelpUri);

        return new HelpContent(
            string.IsNullOrWhiteSpace(help.Query) ? query : help.Query,
            help.CommandName ?? query,
            string.IsNullOrWhiteSpace(help.ResolvedCommandName) ? help.CommandName ?? query : help.ResolvedCommandName,
            string.IsNullOrWhiteSpace(help.ModuleName) ? null : help.ModuleName,
            string.IsNullOrWhiteSpace(help.CommandType) ? null : help.CommandType,
            string.IsNullOrWhiteSpace(help.AliasTarget) ? null : help.AliasTarget,
            help.Synopsis ?? string.Empty,
            help.SyntaxItems?.Where(static item => !string.IsNullOrWhiteSpace(item)).ToArray() ?? [],
            normalizedDescription,
            help.Parameters?.Select(static parameter => new HelpParameter(
                parameter.Name ?? string.Empty,
                parameter.TypeName ?? string.Empty,
                parameter.Required ?? string.Empty,
                parameter.Position ?? string.Empty,
                parameter.PipelineInput ?? string.Empty,
                parameter.DefaultValue ?? string.Empty,
                parameter.AcceptsWildcards ?? string.Empty,
                parameter.Aliases?.Where(static item => !string.IsNullOrWhiteSpace(item)).ToArray() ?? [],
                parameter.DescriptionParagraphs?.Where(static item => !string.IsNullOrWhiteSpace(item)).ToArray() ?? []))
                .ToArray() ?? [],
            normalizedExamples,
            help.InputTypes?.Where(static item => !string.IsNullOrWhiteSpace(item)).ToArray() ?? [],
            help.OutputTypes?.Where(static item => !string.IsNullOrWhiteSpace(item)).ToArray() ?? [],
            help.Notes?.Where(static item => !string.IsNullOrWhiteSpace(item)).ToArray() ?? [],
            help.RelatedLinks?.Select(static link => new HelpLink(
                link.Text ?? string.Empty,
                string.IsNullOrWhiteSpace(link.Uri) ? null : link.Uri))
                .Where(static link => !string.IsNullOrWhiteSpace(link.Text) || !string.IsNullOrWhiteSpace(link.Uri))
                .ToArray() ?? [],
            normalizedOnlineHelpUri,
            normalizedRawText,
            isPartialLocalHelp,
            help.HasOnlineEnrichment);
    }

    private static bool DetectPartialLocalHelp(
        string rawText,
        IReadOnlyList<string> descriptionParagraphs,
        IReadOnlyList<HelpExample> examples,
        string? onlineHelpUri)
    {
        if (string.IsNullOrWhiteSpace(onlineHelpUri))
        {
            return false;
        }

        if (rawText.Contains("only partial help", StringComparison.OrdinalIgnoreCase)
            || rawText.Contains("Update-Help", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return descriptionParagraphs.Count == 0 || examples.Count == 0;
    }

    private static string BuildStructuredHelpScript(string commandName, bool concept)
    {
        return $$"""
        $topicName = {{EscapeSingleQuoted(commandName)}}

        function ConvertTo-PSAStringArray {
            param([object]$Value)

            $items = [System.Collections.Generic.List[string]]::new()
            foreach ($entry in @($Value)) {
                if ($null -eq $entry) {
                    continue
                }

                $textMembers = [System.Collections.Generic.List[object]]::new()
                if ($entry -is [string]) {
                    [void]$textMembers.Add($entry)
                }
                elseif ($entry.PSObject.Properties.Match('Text').Count -gt 0) {
                    foreach ($textValue in @($entry.Text)) {
                        [void]$textMembers.Add($textValue)
                    }
                }
                elseif ($entry.PSObject.Properties.Match('text').Count -gt 0) {
                    foreach ($textValue in @($entry.text)) {
                        [void]$textMembers.Add($textValue)
                    }
                }
                else {
                    [void]$textMembers.Add([string]$entry)
                }

                foreach ($textValue in $textMembers) {
                    $text = [string]$textValue
                    if (-not [string]::IsNullOrWhiteSpace($text)) {
                        [void]$items.Add($text.Trim())
                    }
                }
            }

            return @($items)
        }

        function Join-PSALines {
            param([object]$Value)

            $lines = ConvertTo-PSAStringArray $Value
            return ($lines -join [Environment]::NewLine).Trim()
        }

        function ConvertTo-PSATypeNameArray {
            param([object]$Value)

            $items = [System.Collections.Generic.List[string]]::new()
            foreach ($entry in @($Value)) {
                if ($null -eq $entry) {
                    continue
                }

                $names = @()
                if ($entry.PSObject.Properties.Match('type').Count -gt 0 -and $entry.type) {
                    $names = ConvertTo-PSAStringArray $entry.type.name
                }
                elseif ($entry.PSObject.Properties.Match('Type').Count -gt 0 -and $entry.Type) {
                    $names = ConvertTo-PSAStringArray $entry.Type.name
                }
                else {
                    $names = ConvertTo-PSAStringArray $entry
                }

                foreach ($name in $names) {
                    if (-not [string]::IsNullOrWhiteSpace($name)) {
                        [void]$items.Add($name.Trim())
                    }
                }
            }

            return @($items)
        }

        function ConvertTo-PSASyntaxItem {
            param($SyntaxItem)

            $parts = [System.Collections.Generic.List[string]]::new()
            foreach ($parameter in @($SyntaxItem.parameter)) {
                $parameterName = [string]$parameter.name
                if ([string]::IsNullOrWhiteSpace($parameterName)) {
                    continue
                }

                $parameterValue = [string]$parameter.parameterValue
                $typeSuffix = if ([string]::IsNullOrWhiteSpace($parameterValue)) { '' } else { " <$parameterValue>" }
                $required = [string]$parameter.required

                if ($required -eq 'true') {
                    [void]$parts.Add("-$parameterName$typeSuffix")
                }
                else {
                    [void]$parts.Add("[-$parameterName$typeSuffix]")
                }
            }

            if ([bool]$SyntaxItem.CommonParameters) {
                [void]$parts.Add("[<CommonParameters>]")
            }

            $name = [string]$SyntaxItem.name
            if ($parts.Count -eq 0) {
                return $name
            }

            return ($name + ' ' + ($parts -join ' ')).Trim()
        }

        function ConvertTo-PSAParameter {
            param($Parameter, $StaticParameters)

            $name = [string]$Parameter.name

            [pscustomobject]@{
                Name = $name
                TypeName = if ($Parameter.PSObject.Properties.Match('parameterValue').Count -gt 0) { [string]$Parameter.parameterValue } else { '' }
                Required = [string]$Parameter.required
                Position = [string]$Parameter.position
                PipelineInput = [string]$Parameter.pipelineInput
                DefaultValue = [string]$Parameter.defaultValue
                AcceptsWildcards = [string]$Parameter.globbing
                Aliases = @(if ($null -ne $StaticParameters -and $StaticParameters.ContainsKey($name)) {
                    $StaticParameters[$name].Aliases
                } else {
                    ConvertTo-PSAStringArray $Parameter.aliases
                })
                DescriptionParagraphs = @(ConvertTo-PSAStringArray $Parameter.description)
            }
        }

        function ConvertTo-PSAExample {
            param($Example)

            [pscustomobject]@{
                Title = [string]$Example.title
                Introduction = @(ConvertTo-PSAStringArray $Example.introduction)
                Code = Join-PSALines $Example.code
                Remarks = @(ConvertTo-PSAStringArray $Example.remarks)
            }
        }

        function ConvertTo-PSARelatedLink {
            param($Link)

            $text = [string]$Link.linkText
            $uri = $null
            if ($Link.PSObject.Properties.Match('uri').Count -gt 0 -and $Link.uri) {
                $uri = [string]$Link.uri
            }

            [pscustomobject]@{
                Text = $text
                Uri = $uri
            }
        }

        $matches = @(Microsoft.PowerShell.Core\Get-Help -Name $topicName -Full {{(concept ? "-Category HelpFile -ErrorAction SilentlyContinue" : "-ErrorAction Stop")}})
        {{(concept ? "$matches = @($matches.Where({ $_.Name -ieq $topicName }))" : "")}}
        if ($matches.Count -eq 0) { return }
        if ($matches.Count -ne 1) { throw 'More than one help topic matched. Choose an exact topic from Topics.' }
        $help = $matches[0]
        $command = {{(concept ? "$null" : "Microsoft.PowerShell.Core\\Get-Command -Name $topicName -ErrorAction SilentlyContinue | Select-Object -First 1")}}
        $commandType = if ($command) { [string]$command.CommandType } elseif ($help.PSObject.Properties.Match('Category').Count -gt 0) { [string]$help.Category } else { '' }
        $moduleName = if ($command -and $command.ModuleName) { [string]$command.ModuleName } elseif ($help.PSObject.Properties.Match('ModuleName').Count -gt 0) { [string]$help.ModuleName } else { '' }
        $aliasTarget = if ($command -is [System.Management.Automation.AliasInfo]) { [string]$command.Definition } else { $null }
        $resolvedCommandName = if ($command -and $command -is [System.Management.Automation.AliasInfo]) { $aliasTarget } elseif ($command) { [string]$command.Name } else { [string]$help.Name }
        # CommandInfo.Parameters can invoke dynamic parameter discovery. Use declared metadata instead.
        $metadata = $null
        if ($command) {
            try { $metadata = [System.Management.Automation.CommandMetadata]::new($command) }
            catch { }
        }
        $staticParameters = if ($metadata) { $metadata.Parameters }
        $relatedLinks = @($help.RelatedLinks.NavigationLink | ForEach-Object { ConvertTo-PSARelatedLink $_ })
        $candidates = @($relatedLinks | ForEach-Object { $_.Uri })
        if ($metadata -and $metadata.HelpUri) { $candidates += $metadata.HelpUri }
        $onlineHelpUri = $null
        foreach ($candidate in $candidates) {
            $parsedUri = $null
            if ([uri]::TryCreate($candidate, [UriKind]::Absolute, [ref]$parsedUri) -and $parsedUri.Scheme -in 'http', 'https') {
                $onlineHelpUri = $candidate
                break
            }
        }
        $rawText = $help | Out-String -Width 220

        [pscustomobject]@{
            Query = $topicName
            CommandName = [string]$help.Name
            ResolvedCommandName = $resolvedCommandName
            ModuleName = $moduleName
            CommandType = $commandType
            AliasTarget = $aliasTarget
            Synopsis = Join-PSALines $help.Synopsis
            SyntaxItems = @($help.Syntax.SyntaxItem | ForEach-Object { ConvertTo-PSASyntaxItem $_ })
            DescriptionParagraphs = @(ConvertTo-PSAStringArray $help.Description)
            Parameters = @($help.Parameters.Parameter | ForEach-Object { ConvertTo-PSAParameter $_ $staticParameters })
            Examples = @($help.Examples.Example | ForEach-Object { ConvertTo-PSAExample $_ })
            InputTypes = @(ConvertTo-PSATypeNameArray $help.inputTypes.inputType)
            OutputTypes = @(ConvertTo-PSATypeNameArray $help.returnValues.returnValue)
            Notes = @(ConvertTo-PSAStringArray $help.alertSet.alert)
            RelatedLinks = $relatedLinks
            OnlineHelpUri = $onlineHelpUri
            RawText = $rawText
        } | ConvertTo-Json -Depth 8 -Compress
        """;
    }

    private static string EscapeSingleQuoted(string text) => $"'{text.Replace("'", "''", StringComparison.Ordinal)}'";

    private static string GetStringProperty(PSObject record, string propertyName, string? fallback = null)
    {
        var property = record.Properties[propertyName];
        return property?.Value?.ToString() ?? fallback ?? string.Empty;
    }

    private static bool GetBoolProperty(PSObject record, string propertyName)
    {
        var property = record.Properties[propertyName];
        return property?.Value is bool value && value;
    }

    private interface IDebuggerRequest
    {
        void Execute();

        void Retire();
    }

    private sealed class DebuggerRequest<T>(Func<T> operation, CancellationToken cancellationToken, Func<T>? onRetired = null) : IDebuggerRequest
    {
        public TaskCompletionSource<T> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Execute()
        {
            if (cancellationToken.IsCancellationRequested)
            {
                Completion.TrySetCanceled(cancellationToken);
                return;
            }

            try
            {
                Completion.TrySetResult(operation());
            }
            catch (Exception exception)
            {
                Completion.TrySetException(exception);
            }
        }

        public void Retire()
        {
            if (onRetired is not null)
            {
                Completion.TrySetResult(onRetired());
            }
            else
            {
                Completion.TrySetException(new InvalidOperationException("The debugger resumed before the command could be executed."));
            }
        }
    }

    private sealed class SessionPsHost(PowerShellSession session) : PSHost, IHostSupportsInteractiveSession
    {
        private readonly Guid _instanceId = Guid.NewGuid();
        private readonly SessionPsHostUserInterface _ui = new(session);

        public void SetOutputColumns(int? columns) => _ui.SetOutputColumns(columns);

        public override CultureInfo CurrentCulture => CultureInfo.CurrentCulture;

        public override CultureInfo CurrentUICulture => CultureInfo.CurrentUICulture;

        public override Guid InstanceId => _instanceId;

        public override string Name => "PowerShell Analyzer Session Host";

        public override PSHostUserInterface UI => _ui;

        public override Version Version => new(1, 0);

        // The engine uses the host's current runspace for cmdlet error-action stops.
        public Runspace Runspace => session._runspace;
        public bool IsRunspacePushed => false;
        public void PushRunspace(Runspace runspace) => throw new PSNotSupportedException("Use a separate runspace tab.");
        public void PopRunspace() => throw new PSNotSupportedException("The host does not switch its runspace.");

        public override void EnterNestedPrompt()
        {
        }

        public override void ExitNestedPrompt()
        {
        }

        public override void NotifyBeginApplication()
        {
        }

        public override void NotifyEndApplication()
        {
        }

        public override void SetShouldExit(int exitCode)
        {
        }
    }

    private sealed class SessionPsHostUserInterface(PowerShellSession session) : PSHostUserInterface, IHostUISupportsMultipleChoiceSelection
    {
        private readonly SessionRawUserInterface _rawUi = new(session);

        public void SetOutputColumns(int? columns) => _rawUi.SetOutputColumns(columns);

        public override PSHostRawUserInterface RawUI => _rawUi;

        public override Dictionary<string, PSObject> Prompt(string caption, string message, Collection<FieldDescription> descriptions) =>
            session.ReadHostField(caption, message, descriptions);

        public override int PromptForChoice(string caption, string message, Collection<ChoiceDescription> choices, int defaultChoice) =>
            session.ReadHostChoice(caption, message, choices, defaultChoice);

        Collection<int> IHostUISupportsMultipleChoiceSelection.PromptForChoice(string? caption, string? message,
            Collection<ChoiceDescription> choices, IEnumerable<int>? defaultChoices) =>
            session.ReadHostMultipleChoice(caption, message, choices, defaultChoices);

        public override PSCredential PromptForCredential(string caption, string message, string userName, string targetName) =>
            PromptForCredential(caption, message, userName, targetName, PSCredentialTypes.Default, PSCredentialUIOptions.Default);

        public override PSCredential PromptForCredential(
            string caption,
            string message,
            string userName,
            string targetName,
            PSCredentialTypes allowedCredentialTypes,
            PSCredentialUIOptions options) =>
            session.ReadHostCredential(caption, message, userName, targetName, allowedCredentialTypes, options);

        public override string ReadLine() => session.ReadHostLine("PowerShell input", string.Empty);

        public override SecureString ReadLineAsSecureString() => session.ReadHostSecret("Secure PowerShell input", string.Empty);

        public override void Write(string value) => session.WriteHostText(value, appendNewLine: false);

        public override void Write(ConsoleColor foregroundColor, ConsoleColor backgroundColor, string value) =>
            session.WriteHostText(value, appendNewLine: false);

        public override void WriteLine(string value) => session.WriteHostText(value, appendNewLine: true);

        public override void WriteLine() => session.WriteHostText(string.Empty, appendNewLine: true);

        public override void WriteDebugLine(string message)
        {
        }

        public override void WriteErrorLine(string value)
        {
        }

        public override void WriteProgress(long sourceId, ProgressRecord record)
        {
        }

        public override void WriteVerboseLine(string message)
        {
        }

        public override void WriteWarningLine(string message)
        {
        }
    }

    private sealed class SessionRawUserInterface(PowerShellSession session) : PSHostRawUserInterface
    {
        private ConsoleColor _backgroundColor = ConsoleColor.Black;
        private Size _bufferSize = new(ConsoleOutputWidth.Default, 9000);
        private int? _bufferColumns;
        private Coordinates _cursorPosition = new(0, 0);
        private int _cursorSize = 1;
        private ConsoleColor _foregroundColor = ConsoleColor.Gray;
        private Size _windowSize = new(ConsoleOutputWidth.Default, 60);
        private int? _windowColumns;
        private Coordinates _windowPosition = new(0, 0);
        private string _windowTitle = "PowerShell Analyzer";

        public override ConsoleColor BackgroundColor
        {
            get => _backgroundColor;
            set => _backgroundColor = value;
        }

        public override Size BufferSize
        {
            get => _bufferColumns is { } columns ? new(columns, _bufferSize.Height) : _bufferSize;
            set
            {
                _bufferColumns = null;
                _bufferSize = value;
            }
        }

        public override Coordinates CursorPosition
        {
            get => _cursorPosition;
            set => _cursorPosition = value;
        }

        public override int CursorSize
        {
            get => _cursorSize;
            set => _cursorSize = value;
        }

        public override ConsoleColor ForegroundColor
        {
            get => _foregroundColor;
            set => _foregroundColor = value;
        }

        public override bool KeyAvailable => false;

        public override Size MaxPhysicalWindowSize => WindowSize;

        public override Size MaxWindowSize => WindowSize;

        public override Coordinates WindowPosition
        {
            get => _windowPosition;
            set => _windowPosition = value;
        }

        public override Size WindowSize
        {
            get => _windowColumns is { } columns ? new(columns, _windowSize.Height) : _windowSize;
            set
            {
                _windowColumns = null;
                _windowSize = value;
            }
        }

        // A display override lasts one invocation. Explicit writes by a script still update its native host geometry.
        internal void SetOutputColumns(int? columns) => _bufferColumns = _windowColumns =
            columns is { } width ? ConsoleOutputWidth.Clamp(width) : null;

        public override string WindowTitle
        {
            get => _windowTitle;
            set => _windowTitle = value;
        }

        public override void FlushInputBuffer()
        {
        }

        public override BufferCell[,] GetBufferContents(Rectangle rectangle) =>
            throw new NotSupportedException();

        public override KeyInfo ReadKey(ReadKeyOptions options) => session.ReadHostKey(options);

        public override void ScrollBufferContents(Rectangle source, Coordinates destination, Rectangle clip, BufferCell fill)
        {
            session.ClearHostText();
        }

        public override void SetBufferContents(Coordinates origin, BufferCell[,] contents)
        {
            session.ClearHostText();
        }

        public override void SetBufferContents(Rectangle rectangle, BufferCell fill)
        {
            session.ClearHostText();
        }
    }
}
