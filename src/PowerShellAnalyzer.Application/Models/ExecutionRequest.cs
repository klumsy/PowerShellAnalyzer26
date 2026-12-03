namespace PowerShellAnalyzer.Application.Models;

public sealed record ExecutionRequest(
    string ScriptText,
    ExecutionKind Kind = ExecutionKind.Script,
    string? DisplayName = null,
    string? SourcePath = null,
    bool AddToHistory = true,
    bool StartInDebugger = false,
    string? FileTextOverride = null,
    bool StepAtEntry = false,
    IReadOnlyList<LineBreakpointTarget>? LineBreakpointTargets = null,
    string? ExpectedSavedFileText = null,
    RunToCursorPosition? CursorTarget = null,
    IParagraphInvocationPlan? ParagraphInvocationPlan = null)
{
    public bool AllowHostInteraction { get; init; }
    public bool CaptureOutputHistory { get; init; }
    public int? ConsoleOutputColumns { get; init; }
    public Guid? ForegroundExecutionId { get; init; }
    public Guid? DebugLaunchId { get; init; }
    public LocalRunspaceAttachTarget? LocalRunspaceAttach { get; init; }
    public ScriptLaunchOptions? ScriptLaunch { get; init; }
    public bool BreakOnErrors { get; init; }
    public IDebugSelectionPlan? DebugSelection { get; init; }
}
