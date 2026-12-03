namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class OwnedScriptDebuggerViewModel
{
    private string _localsFilter = string.Empty;
    private Local? _selectedLocal;
    private bool _projectingLocals;

    public string LocalsFilter
    {
        get => _localsFilter;
        set
        {
            if (SetProperty(ref _localsFilter, value ?? string.Empty))
            {
                ProjectVisibleLocals(preserveSelection: true);
            }
        }
    }

    public IReadOnlyList<Local> VisibleLocals { get; private set; } = [];
    public Local? SelectedLocal => _selectedLocal;
    public bool CanViewLocalValue => GetLocalCapture() is not null;
    public bool HasCapturedStop => StopId is not null;
    public string LocalsCountLabel => VisibleLocals.Count == Locals.Count ? $"{Locals.Count}" : $"{VisibleLocals.Count} of {Locals.Count}";
    public string? LocalsAvailability => !HasCapturedStop ? null : Locals.Count == 0 ? "No captured locals for this frame." :
        VisibleLocals.Count == 0 ? "No captured locals match this filter." :
        (SelectedFrame ?? ActiveFrame) is { HasVerifiedLocalScope: false } ? "Stored values from this frame." : null;

    private void ProjectVisibleLocals(bool preserveSelection, Local? preferred = null)
    {
        var term = LocalsFilter.Trim().TrimStart('$');
        var rows = term.Length == 0 ? Locals : Locals.Where(local => local.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            local.Type.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
        var rowsChanged = term.Length == 0 ? !ReferenceEquals(VisibleLocals, rows) :
            !rows.SequenceEqual(VisibleLocals, ReferenceEqualityComparer.Instance);
        var previousSelection = _selectedLocal;
        var selection = preferred ?? (preserveSelection ? previousSelection : null);
        _selectedLocal = rows.Any(row => ReferenceEquals(row, selection)) ? selection : null;

        _projectingLocals = true;
        try
        {
            if (rowsChanged)
            {
                VisibleLocals = rows;
                OnPropertyChanged(nameof(VisibleLocals));
            }
            if (rowsChanged || !ReferenceEquals(previousSelection, _selectedLocal))
            {
                OnPropertyChanged(nameof(SelectedLocal));
                OnPropertyChanged(nameof(CanViewLocalValue));
                OnPropertyChanged(nameof(CanEditLocal));
                OnPropertyChanged(nameof(EditLocalLabel));
            }
            OnPropertyChanged(nameof(LocalsCountLabel));
            OnPropertyChanged(nameof(LocalsAvailability));
        }
        finally
        {
            _projectingLocals = false;
        }
    }

    internal void SelectVisibleLocal(Local? local)
    {
        // The capture for a newer stop can arrive before the old Step call returns.
        if (_projectingLocals || _closing || _phase != Phase.Paused || !HasCapturedStop || ReferenceEquals(local, _selectedLocal) ||
            local is not null && !VisibleLocals.Any(row => ReferenceEquals(row, local)))
        {
            return;
        }

        _selectedLocal = local;
        OnPropertyChanged(nameof(SelectedLocal));
        OnPropertyChanged(nameof(CanViewLocalValue));
        OnPropertyChanged(nameof(CanEditLocal));
        OnPropertyChanged(nameof(EditLocalLabel));
    }

    internal bool OwnsCapturedFrame(Frame frame) => CanResume && PendingHostPrompt is null &&
        frame.StopId == StopId && Frames.Any(row => ReferenceEquals(row, frame));

    internal string? CopyFrameDetails(Frame frame) => ReferenceEquals(SelectedFrame, frame) && OwnsCapturedFrame(frame)
        ? FormatFrameDetails(frame) : null;

    internal string? CopyPointedFrameDetails(Frame frame) => OwnsCapturedFrame(frame) ? FormatFrameDetails(frame) : null;

    internal string? CopyCapturedCallStack(IReadOnlyList<Frame> frames, long stopId)
    {
        if (!CanResume || PendingHostPrompt is not null || StopId != stopId || !ReferenceEquals(Frames, frames) || frames.Count == 0)
        {
            return null;
        }

        return string.Join(Environment.NewLine + Environment.NewLine,
            frames.Select(frame => (frame.IsActive ? "Execution" : "Caller") + Environment.NewLine + FormatFrameDetails(frame)));
    }

    internal string? CopyLocalDetails(Local local)
    {
        if (!CanResume || _projectingLocals || GetLocalCapture() is not { } capture || !ReferenceEquals(capture.Local, local))
        {
            return null;
        }

        var lines = new List<string> { $"Name: {local.Name}", $"Type: {local.Type}", $"Value: {local.Value}" };
        if (local.ChangeDescription is { } change)
        {
            lines.Add(change);
            if (local.PreviousValueLabel is { } label)
            {
                lines.Add($"{label}: {local.PreviousValue}");
            }
        }
        lines.Add(string.Empty);
        lines.Add(FormatFrameDetails(capture.Frame));
        return string.Join(Environment.NewLine, lines);
    }

    // Submitting a step does not retire a snapshot until its stop actually changes.
    internal LocalCapture? GetLocalCapture() => !_closing && _phase == Phase.Paused && PendingHostPrompt is null &&
        (SelectedFrame ?? ActiveFrame) is { } frame && frame.StopId == StopId &&
        SelectedLocal is { } local && VisibleLocals.Any(row => ReferenceEquals(row, local)) &&
        frame.Locals.Any(row => ReferenceEquals(row, local)) ? new(frame, local) : null;

    internal readonly record struct LocalCapture(Frame Frame, Local Local)
    {
        public bool IsSameCapture(LocalCapture? other) => other is { } capture &&
            ReferenceEquals(Frame, capture.Frame) && ReferenceEquals(Local, capture.Local);
    }

    private static string FormatFrameDetails(Frame frame)
    {
        return string.Join(Environment.NewLine, $"Frame: {frame.FrameLabel}",
            $"Source: {(string.IsNullOrEmpty(frame.SourcePath) ? "unavailable" : frame.SourcePath)}",
            frame.Line > 0 ? $"Line: {frame.Line}" : "Line: unavailable",
            frame.Column > 0 ? $"Column: {frame.Column}" : "Column: unavailable", $"Stop: {frame.StopId}");
    }
}
