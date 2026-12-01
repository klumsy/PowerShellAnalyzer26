using System.Collections.ObjectModel;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class OwnedScriptDebuggerViewModel
{
    private const int TraceCaptureLimit = 1000;
    private readonly TraceCaptureList _traceCaptures = new();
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
    public ReadOnlyObservableCollection<TracepointHitViewModel> TraceCaptures => _traceCaptures.All;
    public ReadOnlyObservableCollection<TracepointHitViewModel> VisibleTraceCaptures => _traceCaptures.Visible;
    public string TraceToggleLabel => $"Trace ({TraceCaptures.Count})";
    public string TraceLimitNotice { get; private set; } = string.Empty;
    public bool HasTraceCaptures => TraceCaptures.Count > 0;
    public bool HasVisibleTraceCaptures => VisibleTraceCaptures.Count > 0;
    public bool HasTraceLimitNotice => TraceLimitNotice.Length != 0;
    public string EmptyTraceMessage => HasTraceCaptures ? "No trace captures match the filter."
        : HasTracePlan ? "No captured hits yet." : "No verified tracepoints copied.";
    public bool HasTraceFilterText => TraceFilter.Length != 0;
    public bool IsTraceFiltered => _traceCaptures.IsFiltered;
    public string TraceFilterCount => $"{VisibleTraceCaptures.Count} of {TraceCaptures.Count}";
    public string TraceFilter
    {
        get => _traceCaptures.Filter;
        set
        {
            if (!_traceCaptures.SetFilter(value))
            {
                return;
            }

            if (SelectedTraceCapture is { } selected && !VisibleTraceCaptures.Contains(selected))
            {
                SelectedTraceCapture = null;
            }
            OnPropertyChanged(nameof(VisibleTraceCaptures));
            OnPropertyChanged(nameof(HasVisibleTraceCaptures));
            OnPropertyChanged(nameof(EmptyTraceMessage));
            OnPropertyChanged(nameof(TraceFilter));
            OnPropertyChanged(nameof(HasTraceFilterText));
            OnPropertyChanged(nameof(IsTraceFiltered));
            OnPropertyChanged(nameof(TraceFilterCount));
        }
    }

    public bool IsTracePaneOpen
    {
        get => _isTracePaneOpen;
        set
        {
            if (SetProperty(ref _isTracePaneOpen, CanShowTracePane && value))
            {
                if (_isTracePaneOpen)
                {
                    IsImmediatePaneOpen = false;
                }
                OnPropertyChanged(nameof(IsOutputPaneOpen));
            }
        }
    }

    public TracepointHitViewModel? SelectedTraceCapture
    {
        get => _selectedTraceCapture;
        set
        {
            if ((value is null || VisibleTraceCaptures.Contains(value)) && SetProperty(ref _selectedTraceCapture, value))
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
        if (TraceCaptures.Count < TraceCaptureLimit)
        {
            var row = _traceCaptures.Append(trace);
            if (!_traceCaptures.IsFiltered && TraceCaptures.Count == 1)
            {
                SelectedTraceCapture = row;
            }
        }
    }
}
