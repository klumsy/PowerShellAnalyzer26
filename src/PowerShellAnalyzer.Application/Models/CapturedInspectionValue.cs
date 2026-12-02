namespace PowerShellAnalyzer.Application.Models;

// Presence means the value was read successfully, including an actual null.
public sealed class CapturedInspectionValue
{
    internal CapturedInspectionValue(object? value) => Value = value;

    public object? Value { get; }
}
