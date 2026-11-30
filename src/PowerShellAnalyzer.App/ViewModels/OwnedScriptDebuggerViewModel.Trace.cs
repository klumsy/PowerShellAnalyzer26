using System.Collections.ObjectModel;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class OwnedScriptDebuggerViewModel
{
    private const int TraceCaptureLimit = 1000;
    private readonly ObservableCollection<TracepointHitViewModel> _traceCaptures = [];
    private ReadOnlyObservableCollection<TracepointHitViewModel>? _visibleTraceCaptures;
    private TracepointHitViewModel? _selectedTraceCapture;
    private bool _copyWorkspaceTracepoints;
    private bool _isTracePaneOpen;

    public bool CopyWorkspaceTracepoints
    {
        get => _copyWorkspaceTracepoints;
        set => SetProperty(ref _copyWorkspaceTracepoints, value && CopyWorkspaceBreakpoints);
    }

    private bool HasTracePlan { get; set; }
    public bool CanShowTracePane { get; private set; }
    public ReadOnlyObservableCollection<TracepointHitViewModel> TraceCaptures =>
        _visibleTraceCaptures ??= new(_traceCaptures);
    public string TraceToggleLabel => $"Trace ({_traceCaptures.Count})";
    public string TraceLimitNotice { get; private set; } = string.Empty;
    public bool HasTraceCaptures => _traceCaptures.Count > 0;
    public bool HasTraceLimitNotice => TraceLimitNotice.Length != 0;
    public string EmptyTraceMessage => HasTracePlan ? "No captured hits yet." : "No verified tracepoints copied.";

    public bool IsTracePaneOpen
    {
        get => _isTracePaneOpen;
        set
        {
            if (SetProperty(ref _isTracePaneOpen, CanShowTracePane && value))
            {
                OnPropertyChanged(nameof(SecondaryPaneHeading));
            }
        }
    }

    public string SecondaryPaneHeading => IsTracePaneOpen ? "Trace captures" : "Output";

    public TracepointHitViewModel? SelectedTraceCapture
    {
        get => _selectedTraceCapture;
        set
        {
            if ((value is null || _traceCaptures.Contains(value)) && SetProperty(ref _selectedTraceCapture, value))
            {
                OnPropertyChanged(nameof(SelectedTraceValues));
                OnPropertyChanged(nameof(TraceValuesHeading));
            }
        }
    }

    public IReadOnlyList<TracepointValue> SelectedTraceValues => SelectedTraceCapture?.Values ?? [];
    public string TraceValuesHeading => SelectedTraceCapture is { } hit
        ? hit.HasValues ? $"Capture {hit.Number} values" : $"Capture {hit.Number}: no variables configured"
        : "Select a capture";

    private void RecordTraceCapture(TracepointHitEvent trace)
    {
        if (_traceCaptures.Count < TraceCaptureLimit)
        {
            var row = new TracepointHitViewModel(_traceCaptures.Count + 1, trace.Hit, trace.Timestamp);
            _traceCaptures.Add(row);
            SelectedTraceCapture ??= row;
        }
    }
}
