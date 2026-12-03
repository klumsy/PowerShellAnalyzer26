using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.ViewModels;

public abstract class DocumentComparisonViewModel : ViewModelBase, IDisposable
{
    private readonly CancellationTokenSource _cancellation = new();
    private bool _canMerge;
    private bool _isEncodingOnlyChange;
    private string _summary = "Reading comparison snapshots...";
    private IReadOnlyList<DocumentTextComparison.Line> _rows = [];

    public virtual string WindowTitle => "Compare with Disk";
    public virtual string LeftColumn => "Disk";
    public virtual string RightColumn => "Editor";
    public virtual string RowsLabel => "Disk to editor text changes";
    public virtual bool IsExplorerComparison => false;
    public string FilePath { get; protected init; } = "";
    public string FileName { get; protected init; } = "";
    public string BaselinePath { get; protected init; } = "";
    public string BaselineLabel { get; protected init; } = "";
    public string CurrentLabel { get; protected init; } = "";
    public bool CanMerge { get => _canMerge; protected set => SetProperty(ref _canMerge, value); }
    public bool IsEncodingOnlyChange { get => _isEncodingOnlyChange; protected set => SetProperty(ref _isEncodingOnlyChange, value); }
    public string Summary { get => _summary; protected set => SetProperty(ref _summary, value); }
    public IReadOnlyList<DocumentTextComparison.Line> Rows { get => _rows; protected set => SetProperty(ref _rows, value); }
    protected CancellationToken Token => _cancellation.Token;

    internal abstract Task LoadAsync();

    public void Dispose()
    {
        _cancellation.Cancel();
        _cancellation.Dispose();
    }
}
