using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class DebuggerCallStackFrameViewModel : ViewModelBase
{
    public DebuggerCallStackFrameViewModel(DebugCallStackFrameInfo frameInfo)
    {
        FrameInfo = frameInfo;
    }

    public DebugCallStackFrameInfo FrameInfo { get; }

    public int Index => FrameInfo.Index;

    public string FunctionName => string.IsNullOrWhiteSpace(FrameInfo.FunctionName) ? "<script>" : FrameInfo.FunctionName;

    public string Location => $"{Path.GetFileName(FrameInfo.ScriptPath)}:{FrameInfo.Line}:{FrameInfo.Column}";

    public string DisplayText => FrameInfo.DisplayText;

    public string Summary => $"{FunctionName}  {Location}";

    private bool _isSelected;

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}
