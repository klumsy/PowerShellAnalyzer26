using Avalonia.Collections;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    private bool _showHostFrames;
    private IReadOnlyList<DebuggerCallStackFrameViewModel> _callStackFrames = [];

    public IReadOnlyList<DebuggerCallStackFrameViewModel> CallStackFrames => _callStackFrames;
    public AvaloniaList<DebuggerCallStackFrameViewModel> VisibleCallStackFrames { get; } = [];

    internal void SetCallStackFrames(IReadOnlyList<DebuggerCallStackFrameViewModel> frames)
    {
        _callStackFrames = frames;
        VisibleCallStackFrames.Clear();
        VisibleCallStackFrames.AddRange(frames.Where(frame => _showHostFrames || !CanHideFrame(frame)));
        OnPropertyChanged(nameof(CallStackFrames));
        NotifyHostFramePresentation();
    }

    private bool CanHideFrame(DebuggerCallStackFrameViewModel frame) =>
        frame.IsHostInfrastructure && frame.Index != CurrentDebuggerStop?.ActiveFrameIndex;

    private int SecondaryHostFrameCount => CallStackFrames.Count(CanHideFrame);

    public bool CanToggleHostFrames => SecondaryHostFrameCount > 0;

    public string HostFramesToggleLabel
    {
        get
        {
            var count = SecondaryHostFrameCount;
            var verb = _showHostFrames ? "Hide" : "Show";
            return $"{verb} {count} host frame{(count == 1 ? "" : "s")}";
        }
    }

    internal void ToggleHostFrames()
    {
        if (!IsDebuggerStopped || IsWatchResumePending || !CanToggleHostFrames)
        {
            return;
        }

        _showHostFrames = !_showHostFrames;
        if (!_showHostFrames && SelectedCallStackFrame is { } selected && CanHideFrame(selected))
        {
            SelectedCallStackFrame = CallStackFrames.FirstOrDefault(frame => frame.Index == CurrentDebuggerStop?.ActiveFrameIndex)
                ?? CallStackFrames.FirstOrDefault(frame => !CanHideFrame(frame));
        }

        UpdateVisibleCallStack();
    }

    private void UpdateVisibleCallStack()
    {
        // Change only the affected rows so a selected user frame does not lose selection,
        // reload its document, or trigger a watch refresh when host visibility changes.
        if (!_showHostFrames)
        {
            for (var index = VisibleCallStackFrames.Count - 1; index >= 0; index--)
            {
                if (CanHideFrame(VisibleCallStackFrames[index]))
                {
                    VisibleCallStackFrames.RemoveAt(index);
                }
            }
        }
        else
        {
            for (var index = 0; index < CallStackFrames.Count; index++)
            {
                if (CanHideFrame(CallStackFrames[index]))
                {
                    VisibleCallStackFrames.Insert(index, CallStackFrames[index]);
                }
            }
        }

        NotifyHostFramePresentation();
    }

    private void NotifyHostFramePresentation()
    {
        OnPropertyChanged(nameof(CanToggleHostFrames));
        OnPropertyChanged(nameof(HostFramesToggleLabel));
        OnPropertyChanged(nameof(DebuggerStateSummary));
    }
}
