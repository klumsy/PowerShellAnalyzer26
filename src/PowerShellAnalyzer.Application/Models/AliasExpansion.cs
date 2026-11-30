namespace PowerShellAnalyzer.Application.Models;

public sealed record AliasExpansion(int Offset, int Length, string CommandName);
