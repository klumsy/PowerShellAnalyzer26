using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class DebuggerCallStackFrameViewModel : ViewModelBase
{
    internal DebuggerCallStackFrameViewModel(DebugCallStackFrameInfo frameInfo, DebuggerSourceLocation? source)
    {
        FrameInfo = frameInfo;
        Source = source;
        _sourceDetail = DescribeSource(source is not null);
    }

    public DebugCallStackFrameInfo FrameInfo { get; private set; }

    internal DebuggerSourceLocation? Source { get; }

    public int Index => FrameInfo.Index;

    public string FunctionName => string.IsNullOrWhiteSpace(FrameInfo.FunctionName) ? "<script>" : FrameInfo.FunctionName;

    public bool IsHostInfrastructure => FrameInfo.IsHostInfrastructure;

    public string Location => Source?.DisplayText ?? "No source location";

    public string SourceToolTip => IsHostInfrastructure ? "Generated PowerShell Analyzer invocation wrapper" : Source is { } source
        ? $"{source.FilePath}:{source.Line}:{source.Column}"
        : FrameInfo.DisplayText;

    public string Summary => $"{FunctionName}  {Location}";

    private string _sourceDetail;

    public string SourceDetail
    {
        get => _sourceDetail;
        private set => SetProperty(ref _sourceDetail, value);
    }

    internal void SetSourceAvailable(bool available) =>
        SourceDetail = DescribeSource(available);

    private string DescribeSource(bool available) => IsHostInfrastructure ? "PowerShell Analyzer host" :
        available && Source is { } source ? FormatSourceDetail(source) : "Source unavailable";

    private static string FormatSourceDetail(DebuggerSourceLocation source) => $"Line {source.Line}: {Path.GetFileName(source.FilePath)}";

    internal void UpdateScope(DebugCallStackFrameInfo refreshed) =>
        FrameInfo = FrameInfo with
        {
            Locals = refreshed.Locals, DataTips = refreshed.DataTips, HasVerifiedLocalScope = refreshed.HasVerifiedLocalScope
        };

    private bool _isSelected;

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}
