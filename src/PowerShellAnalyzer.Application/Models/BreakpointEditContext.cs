namespace PowerShellAnalyzer.Application.Models;

/// <summary>Session-issued admission context for an editor that may outlive idle or a debugger stop.</summary>
public abstract record BreakpointEditContext;
