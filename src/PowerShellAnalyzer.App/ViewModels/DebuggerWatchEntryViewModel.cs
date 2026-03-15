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

    public string Summary => $"{Expression} = {DisplayValue}";
}
