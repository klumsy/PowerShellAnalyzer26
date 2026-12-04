using System.Collections.ObjectModel;
using System.Collections.Specialized;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class DocumentTabViewModel : ViewModelBase
{
    internal ScriptLaunchOptions? LastScriptLaunch { get; set; }
    private string _text;
    private string _title;
    private string? _findQuery;
    private string? _replacementDraft;

    public DocumentTabViewModel(string title, string text, string? sourcePath = null, WorkspaceTextEncoding? encoding = null)
    {
        _title = title;
        _text = text;
        DiskBaseline = new(text, encoding);
        _sourcePath = sourcePath;
        BreakpointLines.CollectionChanged += (_, _) =>
        {
            if (HasBreakpoints)
            {
                KeepOpen();
            }
            OnPropertyChanged(nameof(HasBreakpoints));
            OnPropertyChanged(nameof(HasStoppingBreakpoints));
            OnPropertyChanged(nameof(StateSummary));
        };
        BookmarkLines.CollectionChanged += (_, _) =>
        {
            if (HasBookmarks)
            {
                KeepOpen();
            }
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
                OnPropertyChanged(nameof(TabTitleLabel));
                OnPropertyChanged(nameof(IsPowerShellScript));
            }
        }
    }

    private string? _sourcePath;

    public string? SourcePath
    {
        get => _sourcePath;
        internal set
        {
            if (_sourcePath == value)
            {
                return;
            }
            KeepOpen();
            SourcePathRevision++;
            DiskState = OpenDocumentDiskState.Unchecked;
            SetProperty(ref _sourcePath, value);
            OnPropertyChanged(nameof(IsPowerShellScript));
        }
    }

    public bool IsPowerShellScript => string.Equals(Path.GetExtension(SourcePath ?? Title), ".ps1", StringComparison.OrdinalIgnoreCase);

    internal long SourcePathRevision { get; private set; }
    internal bool AwaitingFirstRestoredParse { get; set; }
    internal string? RecoveredFromPath { get; set; }

    private string? _workingCopyPath;

    public string? WorkingCopyPath
    {
        get => _workingCopyPath;
        set
        {
            if (_workingCopyPath == value)
            {
                return;
            }
            SourcePathRevision++;
            SetProperty(ref _workingCopyPath, value);
        }
    }

    public string DisplayTitle => IsDirty ? $"{Title}*" : Title;
    public string TabTitleLabel => IsPinned ? $"{Title} (pinned)" : IsPreview ? $"{Title} (preview)" : Title;

    private bool _isPinned;

    public bool IsPinned
    {
        get => _isPinned;
        internal set
        {
            if (value) KeepOpen();
            if (SetProperty(ref _isPinned, value))
            {
                OnPropertyChanged(nameof(TabTitleLabel));
                OnPropertyChanged(nameof(StateSummary));
            }
        }
    }

    private bool _isPreview;

    public bool IsPreview
    {
        get => _isPreview;
        internal set
        {
            if (SetProperty(ref _isPreview, value))
            {
                OnPropertyChanged(nameof(TabTitleLabel));
                OnPropertyChanged(nameof(StateSummary));
            }
        }
    }

    internal void KeepOpen() => IsPreview = false;

    public string? FindQuery
    {
        get => _findQuery;
        set => SetProperty(ref _findQuery, value);
    }

    public string? ReplacementDraft
    {
        get => _replacementDraft;
        set => SetProperty(ref _replacementDraft, value);
    }

    internal event Action<string, string, IReadOnlyList<SourceTextEdit>?, EditorEditContext?>? SourceTextEdited;
    internal readonly record struct EditorEditContext(int CaretOffset, bool SecondaryPane);
    internal (LineBookmarkEdit Edit, bool Undo)? PendingLineBookmarkEdit { get; set; }
    internal long TextRevision { get; private set; }
    // Disk baseline, not the current buffer: an asynchronous save may commit an older revision.
    internal DocumentDiskBaseline DiskBaseline { get; private set; }
    public string FileEncodingLabel => WorkspaceDocumentText.EncodingLabel(DiskBaseline.Encoding ??
        (SourcePath is null ? WorkspaceTextEncoding.Utf8 : null));
    internal string LastSavedText => DiskBaseline.Text;

    public string Text
    {
        get => _text;
        set => SetEditorText(value, null);
    }

    internal void SetEditorText(string value, IReadOnlyList<SourceTextEdit>? edits, EditorEditContext? editor = null)
    {
        if (!string.Equals(_text, value, StringComparison.Ordinal))
        {
            var previous = _text;
            _text = value;
            TextRevision++;
            if (!string.Equals(value, LastSavedText, StringComparison.Ordinal)) IsDirty = true;

            SourceTextEdited?.Invoke(previous, value, edits, editor);
            if (string.Equals(_text, LastSavedText, StringComparison.Ordinal)) IsDirty = false;
            OnPropertyChanged(nameof(Text));
            OnPropertyChanged(nameof(DisplayTitle));
        }
    }

    private bool _isDirty;

    public bool IsDirty
    {
        get => _isDirty;
        set
        {
            if (value)
            {
                KeepOpen();
            }
            if (SetProperty(ref _isDirty, value))
            {
                OnPropertyChanged(nameof(DisplayTitle));
                OnPropertyChanged(nameof(StateSummary));
            }
        }
    }

    private string _parseSummary = "Parse ready.";
    private IReadOnlyList<ParseIssueViewModel> _parseIssues = [];

    public string ParseSummary => _parseSummary;

    public IReadOnlyList<ParseIssueViewModel> ParseIssues => _parseIssues;
    internal long ParseFeedbackRevision { get; private set; }

    public bool HasParseIssues => ParseIssues.Count > 0;

    private bool _isParseIssueListOpen;

    public bool IsParseIssueListOpen
    {
        get => _isParseIssueListOpen;
        set
        {
            if (SetProperty(ref _isParseIssueListOpen, value))
            {
                OnPropertyChanged(nameof(ShowParseIssueList));
            }
        }
    }

    public bool ShowParseIssueList => HasParseIssues && IsParseIssueListOpen;

    private DocumentOutline? _outline;

    internal DocumentOutline? Outline => _outline;

    internal EditorPaneViewState? PrimaryEditorViewState { get; set; }
    internal EditorPaneViewState? SecondaryEditorViewState { get; set; }

    private DocumentOutlineViewState? _primaryOutlineViewState;
    private DocumentOutlineViewState? _secondaryOutlineViewState;

    internal DocumentOutlineViewState? GetOutlineViewState(bool secondary) =>
        secondary ? _secondaryOutlineViewState : _primaryOutlineViewState;

    internal DocumentOutlineViewState? PrimaryOutlineViewState => _primaryOutlineViewState;
    internal DocumentOutlineViewState? SecondaryOutlineViewState => _secondaryOutlineViewState;

    internal void SetOutlineViewState(bool secondary, IReadOnlySet<(int Offset, ScriptFoldKind Kind)> collapsed)
    {
        ref var state = ref (secondary ? ref _secondaryOutlineViewState : ref _primaryOutlineViewState);
        if (collapsed.Count == 0 && state is null ||
            state is { } current && current.Revision == TextRevision && current.Collapsed.SetEquals(collapsed))
            return;
        state = collapsed.Count != 0 ? new(TextRevision, collapsed) : null;
        OnPropertyChanged(secondary ? nameof(SecondaryOutlineViewState) : nameof(PrimaryOutlineViewState));
    }

    internal void SetOutline(ScriptParseResult result) => SetProperty(ref _outline,
        new DocumentOutline(TextRevision, result.Folds, result.HasIncompleteInput, result.ParagraphLayout, result.DocumentSymbols), nameof(Outline));

    internal void SetParseFeedback(string summary, IReadOnlyList<ParseIssueViewModel> issues)
    {
        ParseFeedbackRevision = TextRevision;
        ActiveParseIssue = null;
        if (SetProperty(ref _parseIssues, issues, nameof(ParseIssues)))
        {
            OnPropertyChanged(nameof(HasParseIssues));
            OnPropertyChanged(nameof(ShowParseIssueList));
            OnPropertyChanged(nameof(StateSummary));
        }

        SetProperty(ref _parseSummary, summary, nameof(ParseSummary));
    }
    public ObservableCollection<int> BreakpointLines { get; } = [];

    internal sealed record StatementBreakpointMark(int Line, int Column, int Length, bool Enabled, bool IsTracepoint);
    private IReadOnlyList<StatementBreakpointMark> _statementBreakpointMarks = [];
    private IReadOnlyList<int> _lineWideBreakpointTints = [];

    internal IReadOnlyList<StatementBreakpointMark> StatementBreakpointMarks
    {
        get => _statementBreakpointMarks;
        set => SetProperty(ref _statementBreakpointMarks, value);
    }

    internal IReadOnlyList<int> LineWideBreakpointTints
    {
        get => _lineWideBreakpointTints;
        set => SetProperty(ref _lineWideBreakpointTints, value);
    }

    private IReadOnlyList<int> _disabledBreakpointLines = [];

    public IReadOnlyList<int> DisabledBreakpointLines
    {
        get => _disabledBreakpointLines;
        internal set => SetProperty(ref _disabledBreakpointLines, value);
    }

    private IReadOnlyList<int> _pendingBreakpointLines = [];

    public IReadOnlyList<int> PendingBreakpointLines
    {
        get => _pendingBreakpointLines;
        internal set => SetProperty(ref _pendingBreakpointLines, value);
    }

    private IReadOnlyList<int> _tracepointLines = [];

    public IReadOnlyList<int> TracepointLines
    {
        get => _tracepointLines;
        internal set
        {
            if (SetProperty(ref _tracepointLines, value))
            {
                OnPropertyChanged(nameof(HasTracepoints));
                OnPropertyChanged(nameof(HasStoppingBreakpoints));
                OnPropertyChanged(nameof(StateSummary));
            }
        }
    }

    private IReadOnlyList<int> _mixedBreakpointLines = [];

    public IReadOnlyList<int> MixedBreakpointLines
    {
        get => _mixedBreakpointLines;
        internal set
        {
            if (SetProperty(ref _mixedBreakpointLines, value))
            {
                OnPropertyChanged(nameof(HasTracepoints));
                OnPropertyChanged(nameof(StateSummary));
            }
        }
    }

    public bool HasBreakpoints => BreakpointLines.Count > 0;
    public bool HasTracepoints => TracepointLines.Count + MixedBreakpointLines.Count > 0;
    public bool HasStoppingBreakpoints => BreakpointLines.Any(line => !TracepointLines.Contains(line));

    private readonly BookmarkLineCollection _bookmarkLines = new();
    public ObservableCollection<int> BookmarkLines => _bookmarkLines;

    internal void ReplaceBookmarkLines(IReadOnlyCollection<int> lines) => _bookmarkLines.Replace(lines);

    private sealed class BookmarkLineCollection : ObservableCollection<int>
    {
        internal void Replace(IReadOnlyCollection<int> lines)
        {
            if (this.SequenceEqual(lines)) return;
            CheckReentrancy();
            Items.Clear();
            foreach (var line in lines) Items.Add(line);
            OnPropertyChanged(new(nameof(Count)));
            OnPropertyChanged(new("Item[]"));
            OnCollectionChanged(new(NotifyCollectionChangedAction.Reset));
        }
    }

    public bool HasBookmarks => BookmarkLines.Count > 0;

    private int? _currentExecutionLine;

    public int? CurrentExecutionLine
    {
        get => _currentExecutionLine;
        set
        {
            if (value.HasValue)
            {
                KeepOpen();
            }
            if (SetProperty(ref _currentExecutionLine, value))
            {
                OnPropertyChanged(nameof(HasCurrentExecutionLine));
                OnPropertyChanged(nameof(ShowDebuggerBanner));
                OnPropertyChanged(nameof(StateSummary));
                OnPropertyChanged(nameof(DebugLocationSummary));
            }
        }
    }

    public bool HasCurrentExecutionLine => CurrentExecutionLine.HasValue;

    private bool _executionSourceMismatch;
    public bool ExecutionSourceMismatch
    {
        get => _executionSourceMismatch;
        internal set
        {
            if (SetProperty(ref _executionSourceMismatch, value))
            {
                OnPropertyChanged(nameof(ShowDebuggerBanner));
                OnPropertyChanged(nameof(DebugLocationSummary));
            }
        }
    }

    public bool ShowDebuggerBanner => ExecutionSourceMismatch || HasCurrentExecutionLine;

    internal event Action? DebuggerCaretRevealRequested;

    internal void RevealDebuggerCaret() => DebuggerCaretRevealRequested?.Invoke();

    public string DebugLocationSummary =>
        ExecutionSourceMismatch
            ? "The editor has changed since this script started. The running source differs from this buffer."
            : CurrentExecutionLine is int line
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

    public string ActiveParseIssueSummary => ActiveParseIssue?.DisplayText ?? "No issue at caret.";

    public string StateSummary
    {
        get
        {
            var states = new List<string>();
            if (IsPreview)
            {
                states.Add("Preview. Double-click the tab or choose Keep Open to retain it.");
            }
            if (IsPinned)
            {
                states.Add("Pinned. Close explicitly from the tab menu or with Ctrl+W.");
            }
            if (IsDirty)
            {
                states.Add("Unsaved");
                if (RecoveredFromPath is { } original && SourcePath is null)
                    states.Add($"Recovered from {original}. Save as a new file.");
            }

            if (HasParseIssues)
            {
                states.Add($"{ParseIssues.Count} parse issue{(ParseIssues.Count == 1 ? string.Empty : "s")}");
            }

            var stoppingBreakpoints = BreakpointLines.Count(line => !TracepointLines.Contains(line));
            if (stoppingBreakpoints > 0)
            {
                states.Add($"{stoppingBreakpoints} breakpoint{(stoppingBreakpoints == 1 ? string.Empty : "s")}");
            }

            if (HasTracepoints)
            {
                var traces = TracepointLines.Count + MixedBreakpointLines.Count;
                states.Add($"{traces} tracepoint{(traces == 1 ? string.Empty : "s")}");
            }

            if (HasBookmarks)
            {
                states.Add($"{BookmarkLines.Count} bookmark{(BookmarkLines.Count == 1 ? string.Empty : "s")}");
            }

            if (HasCurrentExecutionLine)
            {
                states.Add($"Stopped on line {CurrentExecutionLine}");
            }

            if (HasExternalDiskState) states.Add(DiskStateMessage);
            return states.Count == 0 ? "No diagnostics or markers." : string.Join(" • ", states);
        }
    }

    public void LoadPersistedText(string text, string? sourcePath = null, WorkspaceTextEncoding? encoding = null)
    {
        var previous = _text;
        _text = text;
        DiskBaseline = new(text, encoding);
        if ((sourcePath is not null && sourcePath != _sourcePath) || _workingCopyPath is not null)
        {
            SourcePathRevision++;
        }
        _sourcePath = sourcePath ?? _sourcePath;
        _workingCopyPath = null;
        _isDirty = false;
        DiskState = OpenDocumentDiskState.Unchecked;
        if (!string.Equals(previous, text, StringComparison.Ordinal))
        {
            TextRevision++;
            SourceTextEdited?.Invoke(previous, text, null, null);
        }
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(SourcePath));
        OnPropertyChanged(nameof(IsPowerShellScript));
        OnPropertyChanged(nameof(WorkingCopyPath));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(DisplayTitle));
        OnPropertyChanged(nameof(StateSummary));
        OnPropertyChanged(nameof(DiskBaseline));
        OnPropertyChanged(nameof(FileEncodingLabel));
    }

    internal void MarkSaved(string text, string path, WorkspaceTextEncoding? encoding = null)
    {
        KeepOpen();
        DiskBaseline = new(text, encoding);
        SourcePath = path;
        Title = Path.GetFileName(path);
        IsDirty = !string.Equals(Text, text, StringComparison.Ordinal);
        DiskState = OpenDocumentDiskState.Unchecked;
        OnPropertyChanged(nameof(DiskBaseline));
        OnPropertyChanged(nameof(FileEncodingLabel));
    }

    internal bool TryReplaceDiskBaseline(DocumentDiskBaseline expected, DocumentDiskBaseline replacement)
    {
        if (!ReferenceEquals(DiskBaseline, expected)) return false;
        DiskBaseline = replacement;
        IsDirty = !string.Equals(Text, replacement.Text, StringComparison.Ordinal);
        DiskState = OpenDocumentDiskState.Unchecked;
        OnPropertyChanged(nameof(DiskBaseline));
        OnPropertyChanged(nameof(FileEncodingLabel));
        return true;
    }
}

internal sealed record DocumentDiskBaseline(string Text, WorkspaceTextEncoding? Encoding = null)
{
    public WorkspaceDocumentText Document => new(Text, Encoding);
}

internal sealed record DocumentOutline(long Revision, IReadOnlyList<ScriptFold> Folds, bool HasIncompleteInput,
    ScriptParagraphLayout? ParagraphLayout, IReadOnlyList<SourceSymbol> Symbols);

internal sealed record DocumentOutlineViewState(long Revision, IReadOnlySet<(int Offset, ScriptFoldKind Kind)> Collapsed);

internal sealed record EditorPaneViewState(long Revision, int DocumentCaret, int Caret, int Anchor, int Active,
    double HorizontalOffset, double VerticalOffset);
