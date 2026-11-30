namespace PowerShellAnalyzer.Application.Models;

public sealed record TracepointValue(string Name, string TypeName, string DisplayValue, bool IsAvailable);
