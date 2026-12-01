namespace PowerShellAnalyzer.Application.Models;

public enum OwnedDebuggerWatchValueKind
{
    Value,
    ManualOnly,
    Error,
    Canceled
}

public sealed record OwnedDebuggerWatchValue(string Text, OwnedDebuggerWatchValueKind Kind)
{
    public const int ExpressionLimit = 2048;
    public const int TextLimit = 4096;
}
