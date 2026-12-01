namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    private bool _isDebuggerCallStackExpanded = true;
    private bool _isDebuggerLocalsExpanded = true;
    private bool _isDebuggerWatchExpanded = true;
    private bool _isDebuggerPinnedWatchesExpanded = true;

    public bool IsDebuggerCallStackExpanded
    {
        get => _isDebuggerCallStackExpanded;
        set => SetProperty(ref _isDebuggerCallStackExpanded, value);
    }

    public bool IsDebuggerLocalsExpanded
    {
        get => _isDebuggerLocalsExpanded;
        set => SetProperty(ref _isDebuggerLocalsExpanded, value);
    }

    public bool IsDebuggerWatchExpanded
    {
        get => _isDebuggerWatchExpanded;
        set => SetProperty(ref _isDebuggerWatchExpanded, value);
    }

    public bool IsDebuggerPinnedWatchesExpanded
    {
        get => _isDebuggerPinnedWatchesExpanded;
        set => SetProperty(ref _isDebuggerPinnedWatchesExpanded, value);
    }

    internal void ResetDebuggerSections()
    {
        IsDebuggerCallStackExpanded = true;
        IsDebuggerLocalsExpanded = true;
        IsDebuggerWatchExpanded = true;
        IsDebuggerPinnedWatchesExpanded = true;
    }
}
