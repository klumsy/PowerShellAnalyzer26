namespace PowerShellAnalyzer.Application.Models;

public sealed record LineBreakpointTarget(int Id, int? Line, bool ExactStatement = false);
