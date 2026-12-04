using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class InspectorTargetViewModel : ViewModelBase
{
    private string _displayName;
    private string _detailText;
    private string _pickerIdentity;
    private InspectorResultSource? _uniqueEmission;
    private bool _hasRepeatedEmission;
    private InspectorResultSource? _explicitResultSource;
    private bool _hasExplicitSelection;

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

    internal InspectorResultSource? ResultSource => _hasExplicitSelection ? _explicitResultSource : _uniqueEmission;

    internal void RecordEmission(InspectorResultSource source)
    {
        if (_hasRepeatedEmission) return;
        if (_uniqueEmission is null) _uniqueEmission = source;
        else if (_uniqueEmission.OutputIndex != source.OutputIndex)
        {
            _hasRepeatedEmission = true;
            _uniqueEmission = null;
        }
    }

    internal void RecordExplicitSelection(InspectorResultSource? source)
    {
        _hasExplicitSelection = true;
        _explicitResultSource = source;
    }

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
