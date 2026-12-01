namespace PowerShellAnalyzer.App.ViewModels;

public enum DebuggerWatchEvaluationState
{
    Deferred,
    ManualOnly,
    Evaluating,
    Ready,
    Empty,
    Error,
    Canceled
}
