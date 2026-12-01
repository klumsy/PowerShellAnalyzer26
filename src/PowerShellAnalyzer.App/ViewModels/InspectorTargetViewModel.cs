using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class InspectorTargetViewModel : ViewModelBase
{
    private string _displayName;
    private string _detailText;
    private string _pickerIdentity;

    public InspectorTargetViewModel(string displayName, object rawValue, string sourceKind, string typeName, string detailText,
        string? pickerIdentity = null, int? pickerOrdinal = null)
    {
        _displayName = displayName;
        _pickerIdentity = pickerIdentity ?? displayName;
        RawValue = rawValue;
        SourceKind = sourceKind;
        TypeName = typeName;
        _detailText = detailText;
        PickerOrdinal = pickerOrdinal;
    }

    public string DisplayName => _displayName;
    public string PickerIdentity => _pickerIdentity;
    public int? PickerOrdinal { get; }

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
            SetProperty(ref _pickerIdentity, identity, nameof(PickerIdentity));
            if (DetailFollowsIdentity)
            {
                SetProperty(ref _detailText, identity, nameof(DetailText));
            }
        }
    }
}

internal sealed record DebuggerInspectorScope(DebugStopInfo Stop, int? FrameIndex, bool IsLocal = false);
