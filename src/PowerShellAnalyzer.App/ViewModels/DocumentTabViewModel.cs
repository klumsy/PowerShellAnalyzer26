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
        ParseIssues.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasParseIssues));
            OnPropertyChanged(nameof(StateSummary));
        };
        BreakpointLines.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasBreakpoints));
            OnPropertyChanged(nameof(StateSummary));
        };
        BookmarkLines.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasBookmarks));
            OnPropertyChanged(nameof(StateSummary));
        };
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
                OnPropertyChanged(nameof(StateSummary));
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

    private IReadOnlyList<int> _disabledBreakpointLines = [];

    public IReadOnlyList<int> DisabledBreakpointLines
    {
        get => _disabledBreakpointLines;
        internal set => SetProperty(ref _disabledBreakpointLines, value);
    }

    public bool HasBreakpoints => BreakpointLines.Count > 0;

    public ObservableCollection<int> BookmarkLines { get; } = [];

    public bool HasBookmarks => BookmarkLines.Count > 0;

    private int? _currentExecutionLine;

    public int? CurrentExecutionLine
    {
        get => _currentExecutionLine;
        set
        {
            if (SetProperty(ref _currentExecutionLine, value))
            {
                OnPropertyChanged(nameof(HasCurrentExecutionLine));
                OnPropertyChanged(nameof(StateSummary));
                OnPropertyChanged(nameof(DebugLocationSummary));
            }
        }
    }

    public bool HasCurrentExecutionLine => CurrentExecutionLine.HasValue;

    internal void RevealDebuggerCaret() => OnPropertyChanged(nameof(CaretOffset));

    public string DebugLocationSummary =>
        CurrentExecutionLine is int line
            ? $"Debugger stopped at line {line}. Use F10/F11/Shift+F11 or the debugger pane controls to continue."
            : "Debugger is not currently stopped in this document.";

    private int _caretLine = 1;

    public int CaretLine
    {
        get => _caretLine;
        set
        {
            if (SetProperty(ref _caretLine, value))
            {
                OnPropertyChanged(nameof(CaretSummary));
            }
        }
    }

    private int _caretColumn = 1;

    public int CaretColumn
    {
        get => _caretColumn;
        set
        {
            if (SetProperty(ref _caretColumn, value))
            {
                OnPropertyChanged(nameof(CaretSummary));
            }
        }
    }

    private int _caretOffset;

    public int CaretOffset
    {
        get => _caretOffset;
        set => SetProperty(ref _caretOffset, value);
    }

    public string CaretSummary => $"Ln {CaretLine}, Col {CaretColumn}";

    private ParseIssueViewModel? _activeParseIssue;

    public ParseIssueViewModel? ActiveParseIssue
    {
        get => _activeParseIssue;
        set
        {
            if (SetProperty(ref _activeParseIssue, value))
            {
                OnPropertyChanged(nameof(HasActiveParseIssue));
                OnPropertyChanged(nameof(ActiveParseIssueSummary));
            }
        }
    }

    public bool HasActiveParseIssue => ActiveParseIssue is not null;

    public string ActiveParseIssueSummary => ActiveParseIssue?.InlineSummary ?? "No issue at caret.";

    public string StateSummary
    {
        get
        {
            var states = new List<string>();
            if (IsDirty)
            {
                states.Add("Unsaved");
            }

            if (HasParseIssues)
            {
                states.Add($"{ParseIssues.Count} parse issue{(ParseIssues.Count == 1 ? string.Empty : "s")}");
            }

            if (HasBreakpoints)
            {
                states.Add($"{BreakpointLines.Count} breakpoint{(BreakpointLines.Count == 1 ? string.Empty : "s")}");
            }

            if (HasBookmarks)
            {
                states.Add($"{BookmarkLines.Count} bookmark{(BookmarkLines.Count == 1 ? string.Empty : "s")}");
            }

            if (HasCurrentExecutionLine)
            {
                states.Add($"Stopped on line {CurrentExecutionLine}");
            }

            return states.Count == 0 ? "No diagnostics or markers." : string.Join(" • ", states);
        }
    }

    public void LoadPersistedText(string text, string? sourcePath = null)
    {
        _text = text;
        _sourcePath = sourcePath ?? _sourcePath;
        _workingCopyPath = null;
        _isDirty = false;
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(SourcePath));
        OnPropertyChanged(nameof(WorkingCopyPath));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(DisplayTitle));
        OnPropertyChanged(nameof(StateSummary));
    }
}
