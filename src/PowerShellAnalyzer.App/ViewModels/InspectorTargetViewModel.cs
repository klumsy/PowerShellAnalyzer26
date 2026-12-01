using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class InspectorTargetViewModel : ViewModelBase
{
    private string _displayName;
    private string _detailText;

    public InspectorTargetViewModel(string displayName, object rawValue, string sourceKind, string typeName, string detailText)
    {
        _displayName = displayName;
        RawValue = rawValue;
        SourceKind = sourceKind;
        TypeName = typeName;
        _detailText = detailText;
    }

    public string DisplayName => _displayName;

    public object RawValue { get; }

    public string SourceKind { get; }

    public string TypeName { get; }

    public string DetailText => _detailText;

    internal DebuggerInspectorScope? DebuggerScope { get; init; }
    internal string? PassiveIdentityPrefix { get; init; }
    internal bool DetailFollowsIdentity { get; init; }

    internal void RefreshPassiveIdentity(string identity)
    {
        if (PassiveIdentityPrefix is { } prefix)
        {
            SetProperty(ref _displayName, prefix + identity, nameof(DisplayName));
            if (DetailFollowsIdentity)
            {
                SetProperty(ref _detailText, identity, nameof(DetailText));
            }
        }
    }
}

internal sealed record DebuggerInspectorScope(DebugStopInfo Stop, int? FrameIndex, bool IsLocal = false);
