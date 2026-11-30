namespace PowerShellAnalyzer.Application.Models;

public sealed record ObjectInspectionEntry(
    string Name, string Value, object? RawValue = null, Type? ValueType = null, bool IsWritable = false, bool IsError = false);
