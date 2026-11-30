using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class DebuggerCallStackFrameViewModel : ViewModelBase
{
    internal DebuggerCallStackFrameViewModel(DebugCallStackFrameInfo frameInfo, DebuggerSourceLocation? source)
    {
        FrameInfo = frameInfo;
        Source = source;
        _sourceDetail = source is null ? "Source unavailable" : frameInfo.DisplayText;
    }

    public DebugCallStackFrameInfo FrameInfo { get; private set; }

    internal DebuggerSourceLocation? Source { get; }

    public int Index => FrameInfo.Index;

    public string FunctionName => string.IsNullOrWhiteSpace(FrameInfo.FunctionName) ? "<script>" : FrameInfo.FunctionName;

    public string Location => Source?.DisplayText ?? "No source location";

    public string SourceToolTip => Source?.FilePath ?? FrameInfo.DisplayText;

    public string Summary => $"{FunctionName}  {Location}";

    private string _sourceDetail;

    public string SourceDetail
    {
        get => _sourceDetail;
        private set => SetProperty(ref _sourceDetail, value);
    }

    internal void SetSourceAvailable(bool available) =>
        SourceDetail = available ? FrameInfo.DisplayText : "Source unavailable";

    internal void UpdateScope(DebugCallStackFrameInfo refreshed) =>
        FrameInfo = FrameInfo with { Locals = refreshed.Locals, DataTips = refreshed.DataTips };

    private bool _isSelected;

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}
