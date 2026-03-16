namespace PowerShellAnalyzer.App.ViewModels;

public sealed class DebuggerWatchEntryViewModel : ViewModelBase
{
    public DebuggerWatchEntryViewModel(string expression)
    {
        Expression = expression;
    }

    public string Expression { get; }

    private string _status = "Pending";

    public string Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(IsError));
                OnPropertyChanged(nameof(StatusBrush));
                OnPropertyChanged(nameof(StatusGlyph));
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
        set => SetProperty(ref _displayValue, value);
    }

    private object? _rawValue;

    public object? RawValue
    {
        get => _rawValue;
        set => SetProperty(ref _rawValue, value);
    }

    private bool _isEnabled = true;

    public bool IsEnabled
    {
        get => _isEnabled;
        set => SetProperty(ref _isEnabled, value);
    }

    private string _frameDisplay = "Frame 0";

    public string FrameDisplay
    {
        get => _frameDisplay;
        set => SetProperty(ref _frameDisplay, value);
    }

    public bool IsError => string.Equals(Status, "Error", StringComparison.OrdinalIgnoreCase);

    public string StatusBrush => IsError ? "#FCA5A5" : "#94A3B8";

    public string StatusGlyph =>
        Status switch
        {
            "Ready" => "●",
            "Empty" => "○",
            "Error" => "!",
            _ => "…"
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

    private bool _canEvaluate = true;

    public bool CanEvaluate
    {
        get => _canEvaluate;
        set => SetProperty(ref _canEvaluate, value);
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

    public string Summary => $"{Expression} = {DisplayValue}";
}
