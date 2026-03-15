using System.Collections.ObjectModel;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class DocumentTabViewModel : ViewModelBase
{
    private string _text;
    private string _title;

    public DocumentTabViewModel(string title, string text, string? sourcePath = null)
    {
        _title = title;
        _text = text;
        _sourcePath = sourcePath;
        ParseIssues.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasParseIssues));
        BreakpointLines.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasBreakpoints));
        BookmarkLines.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasBookmarks));
    }

    public string Title
    {
        get => _title;
        set
        {
            if (SetProperty(ref _title, value))
            {
                OnPropertyChanged(nameof(DisplayTitle));
            }
        }
    }

    private string? _sourcePath;

    public string? SourcePath
    {
        get => _sourcePath;
        set => SetProperty(ref _sourcePath, value);
    }

    private string? _workingCopyPath;

    public string? WorkingCopyPath
    {
        get => _workingCopyPath;
        set => SetProperty(ref _workingCopyPath, value);
    }

    public string DisplayTitle => IsDirty ? $"{Title}*" : Title;

    public string Text
    {
        get => _text;
        set
        {
            if (SetProperty(ref _text, value))
            {
                if (!IsDirty)
                {
                    IsDirty = true;
                }

                OnPropertyChanged(nameof(DisplayTitle));
            }
        }
    }

    private bool _isDirty;

    public bool IsDirty
    {
        get => _isDirty;
        set
        {
            if (SetProperty(ref _isDirty, value))
            {
                OnPropertyChanged(nameof(DisplayTitle));
            }
        }
    }

    private string _parseSummary = "Parse ready.";

    public string ParseSummary
    {
        get => _parseSummary;
        set => SetProperty(ref _parseSummary, value);
    }

    public ObservableCollection<ParseIssueViewModel> ParseIssues { get; } = [];

    public bool HasParseIssues => ParseIssues.Count > 0;

    public ObservableCollection<int> BreakpointLines { get; } = [];

    public bool HasBreakpoints => BreakpointLines.Count > 0;

    public ObservableCollection<int> BookmarkLines { get; } = [];

    public bool HasBookmarks => BookmarkLines.Count > 0;

    private int? _currentExecutionLine;

    public int? CurrentExecutionLine
    {
        get => _currentExecutionLine;
        set => SetProperty(ref _currentExecutionLine, value);
    }

    private int _caretLine = 1;

    public int CaretLine
    {
        get => _caretLine;
        set => SetProperty(ref _caretLine, value);
    }

    private int _caretColumn = 1;

    public int CaretColumn
    {
        get => _caretColumn;
        set => SetProperty(ref _caretColumn, value);
    }

    private int _caretOffset;

    public int CaretOffset
    {
        get => _caretOffset;
        set => SetProperty(ref _caretOffset, value);
    }
}
