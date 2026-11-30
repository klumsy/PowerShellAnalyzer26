namespace PowerShellAnalyzer.Application.Models;

public sealed record TracepointInfo(string Message, IReadOnlyList<string> Variables);
