using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class DebuggerWatchEntryViewModel : ViewModelBase
{
    public DebuggerWatchEntryViewModel(string expression)
    {
        _expression = expression;
    }

    private string _expression;

    public string Expression
    {
        get => _expression;
        set
        {
            if (string.Equals(_expression, value, StringComparison.Ordinal))
            {
                return;
            }

            WatchRequestVersion++;
            _lastCapture = null;
            History.Clear();
            _retainedDisplayState = null;
            SetProperty(ref _expression, value);
            OnPropertyChanged(nameof(ExpressionPreview));
            OnPropertyChanged(nameof(Summary));
        }
    }

    internal long WatchRequestVersion { get; set; }
    internal DebugStopInfo? ValueDebuggerStop { get; set; }
    internal HashSet<CancellationTokenSource> ActiveWatchEvaluations { get; } = [];
    internal DebuggerWatchHistory History { get; } = new();

    private WatchCapture? _lastCapture;
    private DebuggerWatchEvaluationState? _retainedDisplayState;

    internal void RememberCapture() =>
        _lastCapture = new(DisplayValue, TypeName, EvaluationSource, FrameDisplay, LastUpdatedFrameIndex, EvaluationState);

    internal (string? Value, string? Error) GetCapturedCopyText() => (_retainedDisplayState ?? EvaluationState) switch
    {
        DebuggerWatchEvaluationState.Ready when EvaluationSource != DebuggerWatchEvaluationSource.None => (DisplayValue, null),
        DebuggerWatchEvaluationState.Error => (null, DisplayValue),
        _ => (null, null)
    };

    internal bool RestorePinnedCapture() => IsPinned && RestoreLastCapture();

    internal bool RestoreLastCapture()
    {
        if (_lastCapture is not { } capture)
        {
            return false;
        }

        DisplayValue = capture.Value;
        TypeName = capture.TypeName;
        EvaluationSource = capture.Source;
        FrameDisplay = capture.Frame;
        LastUpdatedFrame = capture.Frame;
        LastUpdatedFrameIndex = capture.FrameIndex;
        // A captured description is stable; an earlier live object can change after a step.
        RawValue = null;
        ValueDebuggerStop = null;
        IsStale = true;
        _retainedDisplayState = capture.State;
        return true;
    }

    private sealed record WatchCapture(string Value, string TypeName, DebuggerWatchEvaluationSource Source, string Frame, int FrameIndex,
        DebuggerWatchEvaluationState State);

    private string _status = "Pending";

    public string Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(IsError));
                OnPropertyChanged(nameof(StateText));
                OnPropertyChanged(nameof(StatusBrush));
                OnPropertyChanged(nameof(StatusGlyph));
                OnPropertyChanged(nameof(Summary));
            }
        }
    }

    private string _typeName = string.Empty;

    public string TypeName
    {
        get => _typeName;
        set => SetProperty(ref _typeName, value);
    }

    private string _displayValue = "<pending>";

    public string DisplayValue
    {
        get => _displayValue;
        set
        {
            if (SetProperty(ref _displayValue, value))
            {
                _retainedDisplayState = null;
                OnPropertyChanged(nameof(ValuePreview));
                OnPropertyChanged(nameof(Summary));
            }
        }
    }

    public string ExpressionPreview => FirstLine(Expression);
    public string ValuePreview => FirstLine(DisplayValue);

    private static string FirstLine(string text)
    {
        var end = text.AsSpan().IndexOfAny('\r', '\n');
        return end < 0 ? text : text[..end].TrimEnd() + "\u2026";
    }

    private object? _rawValue;

    public object? RawValue
    {
        get => _rawValue;
        set => SetProperty(ref _rawValue, value, ReferenceEqualityComparer.Instance);
    }

    private bool _isEnabled = true;

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled == value)
            {
                return;
            }
            WatchRequestVersion++;
            SetProperty(ref _isEnabled, value);
            OnPropertyChanged(nameof(StateText));
            OnPropertyChanged(nameof(SourceText));
            OnPropertyChanged(nameof(StatusGlyph));
            OnPropertyChanged(nameof(Summary));
        }
    }

    private string _frameDisplay = "Frame 0";

    public string FrameDisplay
    {
        get => _frameDisplay;
        set
        {
            if (SetProperty(ref _frameDisplay, value))
            {
                OnPropertyChanged(nameof(SourceText));
                OnPropertyChanged(nameof(Summary));
            }
        }
    }

    private DebuggerWatchEvaluationState _evaluationState = DebuggerWatchEvaluationState.Deferred;

    public DebuggerWatchEvaluationState EvaluationState
    {
        get => _evaluationState;
        set
        {
            if (SetProperty(ref _evaluationState, value))
            {
                OnPropertyChanged(nameof(StateText));
                OnPropertyChanged(nameof(StatusGlyph));
                OnPropertyChanged(nameof(Summary));
            }
        }
    }

    private DebuggerWatchEvaluationSource _evaluationSource;

    public DebuggerWatchEvaluationSource EvaluationSource
    {
        get => _evaluationSource;
        set
        {
            if (SetProperty(ref _evaluationSource, value))
            {
                OnPropertyChanged(nameof(SourceText));
                OnPropertyChanged(nameof(Summary));
            }
        }
    }

    private bool _isStale;

    public bool IsStale
    {
        get => _isStale;
        set
        {
            if (!value)
            {
                _retainedDisplayState = null;
            }
            if (SetProperty(ref _isStale, value))
            {
                OnPropertyChanged(nameof(SourceText));
                OnPropertyChanged(nameof(Summary));
            }
        }
    }

    public bool IsError => string.Equals(Status, "Error", StringComparison.OrdinalIgnoreCase);

    public string StatusBrush => IsError ? "#FCA5A5" : "#94A3B8";

    public string StatusGlyph => !IsEnabled ? "-" :
        EvaluationState switch
        {
            DebuggerWatchEvaluationState.Ready => "●",
            DebuggerWatchEvaluationState.Empty => "○",
            DebuggerWatchEvaluationState.Error => "!",
            DebuggerWatchEvaluationState.Deferred => "…",
            DebuggerWatchEvaluationState.Evaluating => "…",
            _ => "…"
        };

    public string StateText => !IsEnabled ? "Disabled" :
        EvaluationState switch
        {
            DebuggerWatchEvaluationState.Deferred => "Deferred",
            DebuggerWatchEvaluationState.Evaluating => "Evaluating",
            DebuggerWatchEvaluationState.Ready => "Ready",
            DebuggerWatchEvaluationState.Empty => "Empty",
            DebuggerWatchEvaluationState.Error => "Error",
            _ => Status
        };

    public string SourceText =>
        EvaluationSource switch
        {
            DebuggerWatchEvaluationSource.DebuggerFrame when IsStale => $"Last frame value • {FrameDisplay}",
            DebuggerWatchEvaluationSource.DebuggerFrame => $"Debugger frame • {FrameDisplay}",
            DebuggerWatchEvaluationSource.LiveRunspace when IsStale => "Last live value",
            DebuggerWatchEvaluationSource.LiveRunspace => "Live runspace",
            _ => IsEnabled ? "Awaiting evaluation" : "Not evaluated"
        };

    private bool _isPinned;

    public bool IsPinned
    {
        get => _isPinned;
        set
        {
            if (SetProperty(ref _isPinned, value))
            {
                OnPropertyChanged(nameof(PinButtonText));
                OnPropertyChanged(nameof(PinGlyph));
            }
        }
    }

    public string PinButtonText => IsPinned ? "Unpin" : "Pin";

    public string PinGlyph => IsPinned ? "PIN" : string.Empty;

    private int _pinnedOrder = -1;

    public int PinnedOrder
    {
        get => _pinnedOrder;
        set => SetProperty(ref _pinnedOrder, value);
    }

    private bool _canEvaluateInDebugger = true;

    public bool CanEvaluateInDebugger
    {
        get => _canEvaluateInDebugger;
        set => SetProperty(ref _canEvaluateInDebugger, value);
    }

    private bool _canEvaluateInRunspace = true;

    public bool CanEvaluateInRunspace
    {
        get => _canEvaluateInRunspace;
        set => SetProperty(ref _canEvaluateInRunspace, value);
    }

    private int _lastUpdatedFrameIndex;

    public int LastUpdatedFrameIndex
    {
        get => _lastUpdatedFrameIndex;
        set => SetProperty(ref _lastUpdatedFrameIndex, value);
    }

    private string _lastUpdatedFrame = "Frame 0";

    public string LastUpdatedFrame
    {
        get => _lastUpdatedFrame;
        set => SetProperty(ref _lastUpdatedFrame, value);
    }

    public string Summary => $"{Expression} = {DisplayValue} ({StateText}; {SourceText})";
}
