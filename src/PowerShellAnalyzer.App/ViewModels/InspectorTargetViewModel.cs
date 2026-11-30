using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class InspectorTargetViewModel
{
    public InspectorTargetViewModel(string displayName, object rawValue, string sourceKind, string typeName, string detailText)
    {
        DisplayName = displayName;
        RawValue = rawValue;
        SourceKind = sourceKind;
        TypeName = typeName;
        DetailText = detailText;
    }

    public string DisplayName { get; }

    public object RawValue { get; }

    public string SourceKind { get; }

    public string TypeName { get; }

    public string DetailText { get; }

    internal DebuggerInspectorScope? DebuggerScope { get; init; }
}

internal sealed record DebuggerInspectorScope(DebugStopInfo Stop, int? FrameIndex, bool IsLocal = false);
