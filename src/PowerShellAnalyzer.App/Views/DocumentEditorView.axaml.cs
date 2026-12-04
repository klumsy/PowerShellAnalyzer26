using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Document;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Rendering;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView : UserControl
{
    private const string IndentText = "    ";
    private static readonly IBrush EditorBackgroundBrush = new SolidColorBrush(Color.Parse("#0B1020"));
    private static readonly IBrush EditorForegroundBrush = new SolidColorBrush(Color.Parse("#E2E8F0"));
    private static readonly IBrush EditorLineNumberBrush = new SolidColorBrush(Color.Parse("#94A3B8"));
    private static readonly IBrush EditorSelectionBrush = new SolidColorBrush(Color.Parse("#264F78"));
    private static readonly IBrush EditorSelectionForegroundBrush = new SolidColorBrush(Color.Parse("#F8FAFC"));
    private static readonly IBrush EditorCurrentLineBrush = new SolidColorBrush(Color.Parse("#141B2D"));
    private static readonly IPen EditorCurrentLineBorder = new Pen(new SolidColorBrush(Color.Parse("#2A3446")), 1);
    private static readonly TextDecorationCollection ParseIssueTextDecorations = TextDecorations.Underline;
    private CompletionWindow? _completionWindow;
    private CompletionCandidateDetails? _completionDetails;
    private CancellationTokenSource? _completionRefresh;
    private MainWindowViewModel? _completionOwner;
    private RunspaceTabViewModel? _completionRunspace;
    private Window? _pausedCompletionWindowOwner;
    private Action? _retireCompletionInsertion;
    private bool _completionIsExplicit;
    private readonly DocumentMarkerColorizer _markerColorizer = new();
    private readonly DocumentMarkerMargin _markerMargin = new() { Name = "EditorMarkerGutter" };
    private bool _syncingFromEditor;
    private bool _syncingFromViewModel;
    private DocumentTabViewModel? _attachedDocument;

    public DocumentEditorView()
    {
        InitializeComponent();
        WireEditor();
        WireStructuralSelection();
        WireEditorMenu();
        WireDataTips();
        WireEditorWatchPins();
        WireSignatureHelp();
        WireSnippetChoices();
        WireEditorViewState();
        WireStickyScopes();
        ParseIssueList.DoubleTapped += OnParseIssueDoubleTapped;
        ParseIssueList.SelectionChanged += OnParseIssueSelectionChanged;
        FindReplacePanel.AddHandler(KeyDownEvent, OnFindPanelKeyDown, RoutingStrategies.Tunnel);
        DataContextChanged += OnDataContextChanged;
        AddHandler(KeyDownEvent, OnEditorPreviewKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        ClearStickyScopes();
        CancelViewportRestore();
        CancelFormatting();
        RetireBackspaceCompletion();
        EndEditorSnippet();
        CancelCommentHelpScaffold();
        CancelAliasExpansion();
        DismissCompletion(deferHide: true);
        DismissSignatureHelp();
        DismissDataTip();
        FindReplacePanel.IsVisible = false;
        GotoLinePanel.IsVisible = false;
        AttachToDocument(DataContext as DocumentTabViewModel);
        var viewState = ReadEditorViewState();
        SyncFromViewModel(resetSelection: true, viewState: viewState);
        InvalidateEditorWatchPins();
        ApplyOutline();
        QueueStickyScopes();
        QueueViewportRestore(viewState);
        UpdateActiveParseIssueFromCaret();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ClearStickyScopes();
        StashEditorViewState();
        CancelViewportRestore();
        CancelFormatting();
        RetireBackspaceCompletion();
        StashOutlineViewState();
        EndEditorSnippet();
        CancelCommentHelpScaffold();
        CancelAliasExpansion();
        DismissCompletion(deferHide: true);
        DismissSignatureHelp();
        DetachDataTips();
        base.OnDetachedFromVisualTree(e);
    }

    private void WireEditor()
    {
        Editor.TextChanged -= OnEditorTextChanged;
        Editor.Document.Changing -= OnEditorDocumentChanging;
        Editor.TextArea.Caret.PositionChanged -= OnCaretPositionChanged;
        Editor.TextArea.SelectionChanged -= OnEditorSelectionChanged;
        Editor.TextArea.TextEntering -= OnAliasTextEntering;
        Editor.TextArea.TextEntered -= OnTextEntered;
        Editor.TextArea.LostFocus -= OnEditorLostFocus;
        Editor.TextArea.KeyDown -= OnEditorKeyDown;

        Editor.SyntaxHighlighting = PowerShellSyntaxHighlighting.GetDefinition();
        Editor.Background = EditorBackgroundBrush;
        Editor.Foreground = EditorForegroundBrush;
        Editor.LineNumbersForeground = EditorLineNumberBrush;
        Editor.TextArea.Background = EditorBackgroundBrush;
        Editor.TextArea.Foreground = EditorForegroundBrush;
        Editor.TextArea.SelectionBrush = EditorSelectionBrush;
        Editor.TextArea.SelectionForeground = EditorSelectionForegroundBrush;
        Editor.TextArea.Caret.CaretBrush = EditorForegroundBrush;
        Editor.Options.HighlightCurrentLine = true;
        Editor.TextArea.TextView.CurrentLineBackground = EditorCurrentLineBrush;
        Editor.TextArea.TextView.CurrentLineBorder = EditorCurrentLineBorder;
        Editor.TextArea.TextView.LineTransformers.Add(_markerColorizer);
        if (!Editor.TextArea.LeftMargins.Contains(_markerMargin))
        {
            Editor.TextArea.LeftMargins.Insert(0, _markerMargin);
        }

        _markerMargin.ToggleBreakpointRequested = ToggleBreakpointAtLineAsync;
        _markerMargin.BreakpointActionsRequested = ShowLineBreakpointActions;
        Editor.TextArea.TextView.ScrollOffsetChanged += (_, _) =>
        {
            _markerMargin.ClearHover();
            _markerMargin.InvalidateVisual();
        };
        Editor.TextArea.TextView.VisualLinesChanged += (_, _) =>
        {
            _markerMargin.ClearRetiredHover();
            _markerMargin.InvalidateVisual();
            UpdateCaretMarkerDescription();
            StashOutlineViewState();
        };

        InstallOutlining();
        Editor.TextChanged += OnEditorTextChanged;
        Editor.Document.Changing += OnEditorDocumentChanging;
        Editor.TextArea.Caret.PositionChanged += OnCaretPositionChanged;
        Editor.TextArea.SelectionChanged += OnEditorSelectionChanged;
        Editor.TextArea.TextEntering += OnAliasTextEntering;
        Editor.TextArea.TextEntered += OnTextEntered;
        Editor.TextArea.LostFocus += OnEditorLostFocus;
        Editor.TextArea.KeyDown += OnEditorKeyDown;
    }

    internal void ApplyAppearance(EditorAppearance appearance)
    {
        ConfigureAppearance(Editor, appearance);
        _showStickyScopes = appearance.ShowStickyScopes;
        if (_showStickyScopes) QueueStickyScopes();
        else ClearStickyScopes();
    }

    internal static void ConfigureAppearance(TextEditor editor, EditorAppearance appearance)
    {
        editor.FontSize = appearance.FontSize;
        editor.WordWrap = appearance.WordWrap;
        editor.ShowLineNumbers = appearance.ShowLineNumbers;
        editor.SyntaxHighlighting = PowerShellSyntaxHighlighting.GetDefinition(appearance);
    }

    private void SyncFromViewModel(bool restoreCaret = true, bool resetSelection = false, EditorPaneViewState? viewState = null)
    {
        if (DataContext is not DocumentTabViewModel document)
        {
            return;
        }

        _syncingFromViewModel = true;

        try
        {
            if (!IsSecondaryPane && !string.Equals(Editor.Text, document.Text, StringComparison.Ordinal))
            {
                ResetOutline();
                SplitHost?.ResetSecondaryOutline();
                Editor.Text = document.Text;
            }

            if (restoreCaret)
            {
                Editor.CaretOffset = Math.Clamp(viewState?.Caret ?? document.CaretOffset, 0, Editor.Document.TextLength);
                if (viewState is not null)
                    Editor.TextArea.Selection = Selection.Create(Editor.TextArea, viewState.Anchor, viewState.Active);
                else if (resetSelection)
                    Editor.Select(Editor.CaretOffset, 0);
            }
            if (IsActivePane) UpdateDocumentCaretFromEditor(document);
        }
        finally
        {
            _syncingFromViewModel = false;
        }
    }

    private void AttachToDocument(DocumentTabViewModel? document)
    {
        if (ReferenceEquals(_attachedDocument, document))
        {
            return;
        }

        if (_attachedDocument is not null)
        {
            StashOutlineViewState();
            _attachedDocument.PropertyChanged -= OnAttachedDocumentPropertyChanged;
            _attachedDocument.DebuggerCaretRevealRequested -= RevealDebuggerCaret;
            _attachedDocument.BreakpointLines.CollectionChanged -= OnMarkerCollectionChanged;
            _attachedDocument.BookmarkLines.CollectionChanged -= OnMarkerCollectionChanged;
        }

        ResetOutline();
        _attachedDocument = document;
        _markerColorizer.Document = document;
        _markerMargin.MarkerDocument = document;

        if (_attachedDocument is not null)
        {
            _attachedDocument.PropertyChanged += OnAttachedDocumentPropertyChanged;
            _attachedDocument.DebuggerCaretRevealRequested += RevealDebuggerCaret;
            _attachedDocument.BreakpointLines.CollectionChanged += OnMarkerCollectionChanged;
            _attachedDocument.BookmarkLines.CollectionChanged += OnMarkerCollectionChanged;
        }

        InvalidateEditorMarkers();
    }

    private void OnAttachedDocumentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DocumentTabViewModel.Outline))
        {
            ApplyOutline();
            QueueStickyScopes();
            return;
        }

        if (e.PropertyName is nameof(DocumentTabViewModel.SourcePath) or nameof(DocumentTabViewModel.WorkingCopyPath))
        {
            DismissDataTip();
            InvalidateEditorWatchPins();
            if (_pausedCompletionWindowOwner is not null)
            {
                DismissCompletion();
            }
        }

        if (e.PropertyName == nameof(DocumentTabViewModel.ParseIssues))
        {
            DismissDataTip();
            InvalidateEditorMarkers();
            UpdateActiveParseIssueFromCaret();
            return;
        }

        if (e.PropertyName == nameof(DocumentTabViewModel.CaretSummary) && IsActivePane && sender is DocumentTabViewModel activeDocument)
        {
            EditorCaretStatus.Text = activeDocument.CaretSummary;
            return;
        }

        if (_syncingFromViewModel || _syncingFromEditor || sender is not DocumentTabViewModel document)
        {
            return;
        }

        if (e.PropertyName == nameof(DocumentTabViewModel.CurrentExecutionLine))
        {
            InvalidateEditorMarkers();
            return;
        }

        if (e.PropertyName is nameof(DocumentTabViewModel.DisabledBreakpointLines) or nameof(DocumentTabViewModel.PendingBreakpointLines)
            or nameof(DocumentTabViewModel.TracepointLines) or nameof(DocumentTabViewModel.MixedBreakpointLines)
            or nameof(DocumentTabViewModel.StatementBreakpointMarks) or nameof(DocumentTabViewModel.LineWideBreakpointTints))
        {
            InvalidateEditorMarkers();
            return;
        }

        if (e.PropertyName == nameof(DocumentTabViewModel.Text))
        {
            // An edit to the shared buffer has already reached both views.
            if (!IsSecondaryPane && Editor.Text != document.Text)
                SyncFromViewModel(restoreCaret: IsActivePane);
            UpdateActiveParseIssueFromCaret();
        }

        if (e.PropertyName == nameof(DocumentTabViewModel.CaretOffset) && IsActivePane)
        {
            CancelViewportRestore();
            SyncFromViewModel();
            if (document.CaretLine > 0 && document.CaretColumn > 0)
            {
                Editor.ScrollTo(document.CaretLine, document.CaretColumn);
            }

            UpdateActiveParseIssueFromCaret();
        }
    }

    private void OnMarkerCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        InvalidateEditorMarkers();
    }

    private void InvalidateEditorMarkers()
    {
        Editor.TextArea.TextView.Redraw();
        _markerMargin.Refresh();
        UpdateCaretMarkerDescription();
    }

    private void OnEditorStatusSizeChanged(object? sender, SizeChangedEventArgs e) =>
        EditorFileEncoding.IsVisible = e.NewSize.Width >= 206;

    private void UpdateCaretMarkerDescription()
    {
        var caret = Editor.TextArea.Caret;
        var number = caret.Line;
        EditorCaretStatus.Text = IsActivePane && DataContext is DocumentTabViewModel document
            ? document.CaretSummary : $"Ln {number}, Col {caret.Column}";
        var view = Editor.TextArea.TextView;
        var description = view.VisualLinesValid && view.GetVisualLine(number) is { } visualLine
            ? _markerMargin.DescribeLines(visualLine.FirstDocumentLine.LineNumber, visualLine.LastDocumentLine.LineNumber)
            : _markerMargin.DescribeLines(number, GetFoldedHeaderEndLine(number));
        AutomationProperties.SetHelpText(EditorCaretStatus, description);
    }

    private void OnParseIssueDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ParseIssueList.SelectedItem is not ParseIssueViewModel issue)
        {
            return;
        }

        NavigateToParseIssue(issue, focusEditor: true);
    }

    private void OnParseIssueSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ParseIssueList.SelectedItem is ParseIssueViewModel issue)
        {
            NavigateToParseIssue(issue, focusEditor: false);
        }
    }

    public bool FocusEditor()
    {
        Editor.Focus();
        Editor.TextArea.Focus();
        return Editor.TextArea.IsFocused || Editor.IsFocused;
    }

    public bool IsEditorFocused => Editor.IsKeyboardFocusWithin || Editor.TextArea.IsFocused || Editor.IsFocused;

    public bool IsCompletionWindowOpen => _completionWindow is not null;

    public IReadOnlyList<string> VisibleCompletionItems =>
        _completionWindow?.CompletionList.CompletionData
            .Select(static item => item.Text)
            .Where(static item => !string.IsNullOrWhiteSpace(item))
            .ToArray()
        ?? [];

    public Task ShowCompletionForTestingAsync()
    {
        return ShowCompletionAsync(CompletionTrigger.Explicit);
    }

    public void Undo()
    {
        Editor.Undo();
        FocusEditor();
    }

    public void Redo()
    {
        Editor.Redo();
        FocusEditor();
    }

    public void Cut()
    {
        Editor.Cut();
        FocusEditor();
    }

    public void Copy()
    {
        Editor.Copy();
        FocusEditor();
    }

    public async Task PasteAsync()
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            return;
        }

        var text = await clipboard.TryGetTextAsync().ConfigureAwait(true);
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        ReplaceSelection(text);
        FocusEditor();
    }

    public void SelectAll()
    {
        Editor.SelectAll();
        FocusEditor();
    }

    public void IndentSelection()
    {
        ApplyLineTransform(
            static lines => lines.Select(static line => IndentText + line).ToArray(),
            preserveSelection: true);
    }

    public void OutdentSelection()
    {
        ApplyLineTransform(
            static lines => lines.Select(static line =>
            {
                if (line.StartsWith('\t'))
                {
                    return line[1..];
                }

                if (line.StartsWith(IndentText, StringComparison.Ordinal))
                {
                    return line[IndentText.Length..];
                }

                var trimmed = line.TrimStart(' ');
                var removed = Math.Min(4, line.Length - trimmed.Length);
                return removed > 0 ? line[removed..] : line;
            }).ToArray(),
            preserveSelection: true);
    }

    public void CommentSelection()
    {
        ApplyLineTransform(
            static lines => lines.Select(static line =>
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    return line;
                }

                var indentLength = line.Length - line.TrimStart().Length;
                return line[..indentLength] + "#" + line[indentLength..];
            }).ToArray(),
            preserveSelection: true);
    }

    public void UncommentSelection()
    {
        ApplyLineTransform(
            static lines => lines.Select(static line =>
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    return line;
                }

                var indentLength = line.Length - line.TrimStart().Length;
                return indentLength < line.Length && line[indentLength] == '#'
                    ? line.Remove(indentLength, 1)
                    : line;
            }).ToArray(),
            preserveSelection: true);
    }

    public void ShowFindBar(bool withReplace)
    {
        var document = DataContext as DocumentTabViewModel;
        if ((!FindReplacePanel.IsVisible || Editor.TextArea.IsFocused) && document is not null &&
            Editor.SelectedText is { Length: > 0 } selected && selected.AsSpan().IndexOfAny('\r', '\n') < 0)
        {
            document.FindQuery = selected;
        }
        GotoLinePanel.IsVisible = false;
        FindReplacePanel.IsVisible = true;
        ReplaceRow.IsVisible = withReplace;
        FindStatusText.Text = string.Empty;
        ReplaceStatusText.Text = string.Empty;
        Dispatcher.UIThread.Post(() =>
        {
            if (document is not null && ReferenceEquals(DataContext, document) && FindReplacePanel.IsEffectivelyVisible)
            {
                FindTextBox.Focus();
                FindTextBox.SelectAll();
            }
        }, DispatcherPriority.Input);
    }

    internal void NavigateFindMatch(bool forward)
    {
        if (string.IsNullOrEmpty(FindTextBox.Text))
        {
            ShowFindBar(withReplace: false);
            return;
        }

        FindMatch(forward, focusEditor: !FindTextBox.IsKeyboardFocusWithin);
    }

    public void ShowGotoLineBar()
    {
        FindReplacePanel.IsVisible = false;
        GotoLinePanel.IsVisible = true;
        GotoLineStatusText.Text = string.Empty;
        GotoLineTextBox.Text = Editor.TextArea.Caret.Line.ToString();
        Dispatcher.UIThread.Post(() =>
        {
            GotoLineTextBox.Focus();
            GotoLineTextBox.SelectAll();
        }, DispatcherPriority.Input);
    }

    internal ContextHelpSource GetHelpSource() => new(Editor.Text, Editor.CaretOffset, Editor.SelectedText);

    internal void FocusSearchMatch(int offset, int length)
    {
        if (offset < 0 || length <= 0 || offset > Editor.Document.TextLength - length)
        {
            return;
        }

        RevealOffset(offset);
        Editor.Select(offset, length);
        FocusEditor();
    }

    private readonly List<SourceTextEdit> _sourceEdits = [];

    private void OnEditorDocumentChanging(object? sender, DocumentChangeEventArgs edit)
    {
        if (!_syncingFromViewModel && !IsSecondaryPane)
        {
            _sourceEdits.Add(new SourceTextEdit(edit.Offset, edit.RemovedText.Text, edit.InsertedText.Text));
        }
    }

    private void OnEditorTextChanged(object? sender, EventArgs e)
    {
        RetireStickyScopesForEdit();
        CloseSnippetChoices();
        CancelFormatting();
        CancelCommentHelpScaffold();
        CancelAliasExpansion();
        DismissCompletion();
        OnSignatureInputChanged();
        DismissDataTip();
        if (_syncingFromViewModel || IsSecondaryPane || DataContext is not DocumentTabViewModel document)
        {
            _sourceEdits.Clear();
            return;
        }

        var edits = _sourceEdits.ToArray();
        _sourceEdits.Clear();
        _syncingFromEditor = true;
        try
        {
            if (IsActivePane) UpdateDocumentCaretFromEditor(document);
            var pane = SplitHost?.ActiveEditor ?? this;
            document.SetEditorText(Editor.Text, edits, new(pane.Editor.CaretOffset, pane.IsSecondaryPane));
        }
        finally
        {
            _syncingFromEditor = false;
        }

        UpdateActiveParseIssueFromCaret();
    }

    private void OnCaretPositionChanged(object? sender, EventArgs e)
    {
        if (!_syncingFromViewModel && SplitHost?.IsSyncingBuffer != true) CancelViewportRestore();
        UpdateSnippetChoicePlacement();
        CancelFormattingIfPositionChanged();
        UpdateCaretMarkerDescription();
        CancelCommentHelpScaffold();
        CancelAliasExpansion();
        DismissCompletion();
        OnSignatureInputChanged();
        if (_syncingFromViewModel || SplitHost?.IsSyncingBuffer == true || !IsActivePane || DataContext is not DocumentTabViewModel document)
        {
            return;
        }

        _syncingFromEditor = true;
        try
        {
            UpdateDocumentCaretFromEditor(document);
        }
        finally
        {
            _syncingFromEditor = false;
        }

        UpdateActiveParseIssueFromCaret();
    }

    private async void OnTextEntered(object? sender, TextInputEventArgs e)
    {
        var aliasInput = _aliasSpaceInput;
        _aliasSpaceInput = null;
        if (!HasEditorSnippet && e.Text == "(")
        {
            await TryOpenMethodSignatureAsync();
            return;
        }
        if (HasEditorSnippet || e.Text is not { Length: 1 } || !EditorCompletionTrigger.IsCandidate(e.Text[0]))
        {
            return;
        }

        if (aliasInput is not null && ReferenceEquals(aliasInput.Event, e) && MatchesTypedSpace(aliasInput))
        {
            await ExpandAliasAsync(aliasInput);
        }
        else
        {
            await ShowCompletionAsync(CompletionTrigger.Typing);
        }
    }

    private void OnEditorLostFocus(object? sender, RoutedEventArgs e)
    {
        RetireBackspaceCompletion();
        EndEditorSnippet();
        CancelCommentHelpScaffold();
        CancelAliasExpansion();
        DismissSignatureHelp();
        // AvaloniaEdit owns focus transitions into a displayed popup.
        if (_completionWindow is null)
        {
            DismissCompletion();
        }
    }

    private void OnCompletionOwnerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.SelectedRunspace) or nameof(MainWindowViewModel.SelectedDocument))
        {
            DismissCompletion();
        }
    }

    private void OnCompletionRunspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RunspaceTabViewModel.IsBusy) or nameof(RunspaceTabViewModel.IsDebuggerStopped) ||
            _pausedCompletionWindowOwner is not null && e.PropertyName is
                (nameof(RunspaceTabViewModel.DebuggerCommandContextVersion) or nameof(RunspaceTabViewModel.SelectedCallStackFrame)
                or nameof(RunspaceTabViewModel.IsWatchResumePending) or nameof(RunspaceTabViewModel.PendingDebuggerCommand)))
        {
            DismissCompletion();
        }
    }

    private void OnPausedCompletionOwnerDeactivated(object? sender, EventArgs e) => DismissCompletion();

    private void OnEditorPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (!Editor.TextArea.IsFocused)
        {
            return;
        }
        if (_completionDetails?.TryPageDetails(e) == true)
        {
            return;
        }
        TrackCompletionBackspace(e);
        if (TryHandleStructuralSelectionKey(e) || TryHandleDelimiterKey(e) || TryHandleOutlineKey(e) || TryHandleSnippetKey(e) || TryHandleDefinitionKey(e) ||
            TryHandleCommentHelpKey(e) || TryHandleSignatureHelpKey(e) || TryHandleLineEditingKey(e))
        {
            return;
        }

        if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None } && FindReplacePanel.IsVisible &&
            _completionWindow is null && _completionRefresh is null && _aliasExpansion is null)
        {
            e.Handled = true;
            CloseFindBar();
            return;
        }

        if (_completionWindow is not null && e.KeyModifiers != KeyModifiers.None &&
            (e.Key is Key.Home or Key.End or Key.Up or Key.Down or Key.PageUp or Key.PageDown ||
                e.Key == Key.Tab && e.KeyModifiers == KeyModifiers.Shift))
        {
            // AvaloniaEdit forwards these keys to its list without modifiers. Keep text movement,
            // selection and Shift+Tab outdent on the text surface instead.
            DismissCompletion();
        }
    }

    private async void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta &&
            this.FindAncestorOfType<MainWindow>()?.DataContext is MainWindowViewModel owner)
        {
            e.Handled = true;
            await RunSelectionAsync(owner);
            return;
        }

        if ((e.Key == Key.F || e.PhysicalKey == PhysicalKey.F) && e.KeyModifiers == (KeyModifiers.Alt | KeyModifiers.Shift))
        {
            e.Handled = true;
            await FormatEditorAsync(selectionOnly: false);
            return;
        }

        if (e.Key == Key.L && e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Shift)
                                               or (KeyModifiers.Meta | KeyModifiers.Shift))
        {
            e.Handled = true;
            await ExpandAliasAtCaretAsync();
            return;
        }

        if (e.KeyModifiers == KeyModifiers.Control && TryGetRegionHotkeyNumber(e.Key, out var hotkeyNumber))
        {
            e.Handled = true;
            await ExecuteRegionHotkeyAsync(hotkeyNumber).ConfigureAwait(false);
            return;
        }

        if (e.Key == Key.Tab)
        {
            e.Handled = true;
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                OutdentSelection();
            }
            else
            {
                IndentSelection();
            }

            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key is Key.Oem2 or Key.Divide)
        {
            e.Handled = true;
            ToggleCommentSelection();
            return;
        }

        if (e.Key == Key.Escape && (_completionRefresh is not null || _aliasExpansion is not null))
        {
            e.Handled = true;
            CancelAliasExpansion();
            DismissCompletion();
        }
        else if (e.Key == Key.Space && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            await ShowCompletionAsync(CompletionTrigger.Explicit);
        }
    }

    private void OnEditorSelectionChanged(object? sender, EventArgs e)
    {
        if (!_syncingFromViewModel && SplitHost?.IsSyncingBuffer != true) CancelViewportRestore();
        CancelFormattingIfPositionChanged();
        CancelCommentHelpScaffold();
        CancelAliasExpansion();
        if (_pausedCompletionWindowOwner is not null && !Editor.TextArea.Selection.IsEmpty)
        {
            DismissCompletion();
        }
        if (_trackedSignature is null || !Editor.TextArea.Selection.IsEmpty)
        {
            DismissSignatureHelp();
        }
    }

    private enum CompletionTrigger { Explicit, Typing, Backspace }

    private async Task ShowCompletionAsync(CompletionTrigger trigger)
    {
        var automatic = trigger == CompletionTrigger.Typing;
        if (automatic && _trackedSignature is not null)
        {
            return;
        }
        if (!automatic)
        {
            CancelAliasExpansion();
        }

        DismissCompletion();
        DismissSignatureHelp();
        DismissDataTip();
        if (!Editor.TextArea.IsFocused || DataContext is not DocumentTabViewModel document)
        {
            return;
        }

        if (this.FindAncestorOfType<MainWindow>() is not
            { DataContext: MainWindowViewModel { SelectedRunspace: { } runspace } owner } mainWindow ||
            !ReferenceEquals(owner.SelectedDocument, document))
        {
            return;
        }

        var text = Editor.Text;
        var caret = Editor.CaretOffset;
        MainWindowViewModel.PausedEditorCompletionContext? paused = null;
        if (runspace.IsDebuggerStopped || runspace.CurrentDebuggerStop is not null)
        {
            if (trigger != CompletionTrigger.Explicit || !Editor.TextArea.Selection.IsEmpty ||
                (paused = owner.CapturePausedEditorCompletion(document, text)) is null)
            {
                return;
            }
            _pausedCompletionWindowOwner = mainWindow;
            mainWindow.Deactivated += OnPausedCompletionOwnerDeactivated;
        }

        using var refresh = new CancellationTokenSource();
        _completionRefresh = refresh;
        _completionOwner = owner;
        _completionRunspace = runspace;
        _completionIsExplicit = !automatic;
        owner.PropertyChanged += OnCompletionOwnerPropertyChanged;
        runspace.PropertyChanged += OnCompletionRunspacePropertyChanged;
        var workspace = paused is null ? CaptureWorkspaceIntelliSense(owner, runspace, document, text, caret, DismissCompletion) : null;
        _workspaceCompletion = workspace;
        try
        {
            var sourceIndexOnly = false;
            if (automatic)
            {
                await Task.Delay(100, refresh.Token);
                if (!await Task.Run(() => EditorCompletionTrigger.IsEligible(text, caret), refresh.Token))
                {
                    // Do not promote a nested index receiver to native automatic completion.
                    // The draft-only route cannot run a live getter or custom indexer.
                    sourceIndexOnly = caret > 0 && text[caret - 1] == '[' &&
                        text.AsSpan(0, caret).Contains("@{", StringComparison.Ordinal);
                    if (!sourceIndexOnly) return;
                }
            }

            refresh.Token.ThrowIfCancellationRequested();
            var completions = paused is not null
                ? await owner.GetPausedEditorCompletionsAsync(paused, caret, refresh.Token)
                : sourceIndexOnly
                    ? await runspace.Session.CompleteDraftIndexAsync(text, caret, refresh.Token)
                    : workspace is null
                        ? await owner.GetEditorCompletionsAsync(text, caret, refresh.Token)
                        : await runspace.Session.CompleteEditorAsync(workspace.CompletionRequest, refresh.Token);
            if (!ReferenceEquals(_completionRefresh, refresh) || refresh.IsCancellationRequested ||
                !Editor.TextArea.IsFocused || !CanInsert())
            {
                return;
            }

            var typed = automatic && caret > 0 ? text[caret - 1] : '\0';
            var openingQuote = typed is '\'' or '"';
            if (typed == ']')
            {
                completions = completions.Where(item => item.Kind is CompletionKind.Method or CompletionKind.Property &&
                    item.ReplacementIndex == caret && item.ReplacementLength == 0 &&
                    item.CompletionText.StartsWith("::", StringComparison.Ordinal)).ToArray();
            }
            else if (typed == '[')
            {
                completions = completions.Where(item => item.Kind == CompletionKind.Property &&
                    item.ReplacementIndex == caret && item.ReplacementLength == 0 &&
                    item.CompletionText is { Length: >= 2 } key && key[0] == '\'' && key[^1] == '\'').ToArray();
            }
            else if (openingQuote)
            {
                var length = caret == text.Length ? 1 : 2;
                completions = completions.Where(item => item.ReplacementIndex == caret - 1 && item.ReplacementLength == length &&
                    item.CompletionText is { Length: >= 2 } value && value[0] == typed && value[^1] == typed).ToArray();
            }
            if (completions.Any(item => item.IsBlockedAtCaret(caret)))
            {
                completions = completions.Where(item => !item.IsBlockedAtCaret(caret)).ToArray();
            }
            if (completions.Count == 0)
            {
                return;
            }

            var span = completions[0];
            if (span.ReplacementIndex < 0 ||
                span.ReplacementLength < 0 || span.ReplacementLength > text.Length - span.ReplacementIndex)
            {
                return;
            }

            ShowCompletionWindow(completions, span.ReplacementIndex, span.ReplacementLength, CanInsert,
                exactCandidateRange: paused is not null || openingQuote);

            bool CanInsert() =>
                ReferenceEquals(DataContext, document) && ReferenceEquals(owner.SelectedDocument, document) &&
                ReferenceEquals(owner.SelectedRunspace, runspace) &&
                ReferenceEquals(this.FindAncestorOfType<MainWindow>(), mainWindow) && ReferenceEquals(mainWindow.DataContext, owner) &&
                Editor.CaretOffset == caret && string.Equals(Editor.Text, text, StringComparison.Ordinal) &&
                workspace?.IsCurrent() != false &&
                (paused is null || Editor.TextArea.Selection.IsEmpty && owner.IsPausedEditorCompletionCurrent(paused));
        }
        catch (OperationCanceledException) when (refresh.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_completionRefresh, refresh))
            {
                _completionRefresh = null;
                if (_completionWindow is null)
                {
                    DismissCompletion();
                }
            }
        }
    }

    private long _completionValidationRevision;

    private void ShowCompletionWindow(IReadOnlyList<CompletionItem> completions, int start, int length, Func<bool> canInsert,
        bool exactCandidateRange)
    {
        DismissDataTip();
        var textView = Editor.TextArea.TextView;
        var caret = Editor.TextArea.Caret.Position;
        var lineHeight = Math.Max(1, textView.GetVisualPosition(caret, VisualYPosition.LineBottom).Y -
            textView.GetVisualPosition(caret, VisualYPosition.LineTop).Y);
        var window = new CompletionWindow(Editor.TextArea)
        {
            StartOffset = start,
            EndOffset = start + length,
            Width = CompletionPopupPlacement.EditorWidth(textView.Bounds.Width),
            MaxHeight = 168,
            ShouldUseOverlayLayer = true,
            TakesFocusFromNativeControl = false,
            Placement = PlacementMode.Custom,
            CustomPopupPlacementCallback = placement =>
            {
                // AvaloniaEdit offsets the text-view rectangle to the caret's line bottom.
                // Flip around the line itself, not around the far edge of the text view.
                var bottom = placement.AnchorRectangle.TopLeft + (Vector)placement.Offset;
                var x = bottom.X;
                // Custom placement for an overlay is in top-level coordinates, not text-view coordinates.
                if (TopLevel.GetTopLevel(textView) is { } topLevel &&
                    textView.TranslatePoint(default, topLevel) is { } left &&
                    textView.TranslatePoint(new Point(textView.Bounds.Width, 0), topLevel) is { } right)
                {
                    x = left.X + CompletionPopupPlacement.ConstrainAnchorX(x - left.X, right.X - left.X, placement.PopupSize.Width);
                }
                placement.AnchorRectangle = new Rect(x, bottom.Y - lineHeight, 1, lineHeight);
                placement.Offset = default;
                placement.Anchor = PopupAnchor.BottomLeft;
                placement.Gravity = PopupGravity.BottomRight;
                placement.ConstraintAdjustment = PopupPositionerConstraintAdjustment.SlideX |
                    PopupPositionerConstraintAdjustment.FlipY;
            }
        };
        // The toolkit parents completion to the top-level by default. A tab being unbound
        // can synchronously close it while that same top-level walks its inherited children.
        var popupParent = (ISetLogicalParent)window;
        popupParent.SetParent(null);
        popupParent.SetParent(this);
        // PowerShell has already filtered and ranked these matches for the current snapshot.
        var list = window.CompletionList;
        list.IsFiltering = false;
        var retired = false;
        void RetireInsertion() => retired = true;
        Func<bool> canAccept = () => !retired && canInsert();
        Func<bool> CaptureVerifiedInsertionContext()
        {
            // The toolkit closes the popup before accepting a row. Later dismissals or a new request retire the disk check.
            var revision = _completionValidationRevision;
            return () => _completionValidationRevision == revision && _completionWindow is null && _completionRefresh is null &&
                Editor.TextArea.IsFocused && Editor.TextArea.Selection.IsEmpty && canInsert();
        }
        foreach (var completion in completions)
        {
            list.CompletionData.Add(new EditorCompletionData(completion, canAccept, exactCandidateRange, OnMethodCompletionInserted,
                CaptureVerifiedInsertionContext));
        }

        var details = new CompletionCandidateDetails();
        var content = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        var border = new Border { Child = content, BorderThickness = new Thickness(1) };
        border.Bind(Border.BackgroundProperty, new DynamicResourceExtension("ToolTipBackground"));
        border.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("ToolTipBorderBrush"));
        window.Child = border;
        content.Children.Add(list);
        content.Children.Add(details);
        Grid.SetRow(details, 1);
        list.SelectionChanged += OnSelectionChanged;
        textView.SizeChanged += OnViewportSizeChanged;

        void OnViewportSizeChanged(object? sender, SizeChangedEventArgs args)
        {
            window.Width = CompletionPopupPlacement.EditorWidth(args.NewSize.Width);
        }

        void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            details.DataContext = (list.SelectedItem as EditorCompletionData)?.Candidate;
            details.IsVisible = details.DataContext is not null;
        }

        _completionWindow = window;
        _completionDetails = details;
        _retireCompletionInsertion = RetireInsertion;
        window.Closed += (_, _) =>
        {
            list.SelectionChanged -= OnSelectionChanged;
            textView.SizeChanged -= OnViewportSizeChanged;
            if (ReferenceEquals(_completionWindow, window))
            {
                _completionWindow = null;
                _retireCompletionInsertion = null;
                DismissCompletion();
                // The toolkit closes before invoking its chosen candidate, in the same input callback.
                Dispatcher.UIThread.Post(RetireInsertion, DispatcherPriority.Input);
            }
        };
        window.Show();
        var listBox = list.ListBox;
        listBox.ItemTemplate = new FuncDataTemplate<EditorCompletionData>(
            (item, _) => item is null ? null : new CompletionCandidateRow { DataContext = item.Candidate });
        ScrollViewer.SetHorizontalScrollBarVisibility(listBox, ScrollBarVisibility.Disabled);
        list.SelectedItem = list.CompletionData[0];
    }

    private void OnMethodCompletionInserted() => _ = TryOpenMethodSignatureAsync();

    private void DismissCompletion() => DismissCompletion(deferHide: false);

    private void DismissCompletion(bool deferHide)
    {
        _completionValidationRevision++;
        _retireCompletionInsertion?.Invoke();
        _retireCompletionInsertion = null;
        _completionIsExplicit = false;
        if (_pausedCompletionWindowOwner is { } pausedOwner)
        {
            pausedOwner.Deactivated -= OnPausedCompletionOwnerDeactivated;
            _pausedCompletionWindowOwner = null;
        }
        _workspaceCompletion?.Dispose();
        _workspaceCompletion = null;
        if (_completionOwner is not null)
        {
            _completionOwner.PropertyChanged -= OnCompletionOwnerPropertyChanged;
            _completionOwner = null;
        }
        if (_completionRunspace is not null)
        {
            _completionRunspace.PropertyChanged -= OnCompletionRunspacePropertyChanged;
            _completionRunspace = null;
        }

        var refresh = _completionRefresh;
        _completionRefresh = null;
        refresh?.Cancel();
        var window = _completionWindow;
        _completionWindow = null;
        _completionDetails = null;
        if (window is not null)
        {
            if (deferHide)
            {
                // Removing an overlay during inherited-property propagation can invalidate Avalonia's child iteration.
                Dispatcher.UIThread.Post(window.Hide, DispatcherPriority.Input);
            }
            else
            {
                window.Hide();
            }
        }
    }

    private async Task ToggleBreakpointAtLineAsync(int lineNumber)
    {
        if (DataContext is not DocumentTabViewModel document)
        {
            return;
        }

        if (this.FindAncestorOfType<MainWindow>()?.DataContext is not MainWindowViewModel mainWindowViewModel ||
            !ReferenceEquals(mainWindowViewModel.SelectedDocument, document))
        {
            return;
        }

        if (mainWindowViewModel.ToggleBreakpointCommand.CanExecute(lineNumber))
        {
            await mainWindowViewModel.ToggleBreakpointCommand.ExecuteAsync(lineNumber).ConfigureAwait(true);
        }
    }

    private static void UpdateDocumentCaretFromEditor(DocumentTabViewModel document, TextEditor? editor = null)
    {
        ArgumentNullException.ThrowIfNull(editor);
        document.CaretOffset = editor.CaretOffset;
        document.CaretLine = editor.TextArea.Caret.Line;
        document.CaretColumn = editor.TextArea.Caret.Column;
    }

    private void UpdateDocumentCaretFromEditor(DocumentTabViewModel document)
    {
        UpdateDocumentCaretFromEditor(document, Editor);
    }

    private static bool TryGetRegionHotkeyNumber(Key key, out int hotkeyNumber)
    {
        hotkeyNumber = key switch
        {
            Key.D1 or Key.NumPad1 => 1,
            Key.D2 or Key.NumPad2 => 2,
            Key.D3 or Key.NumPad3 => 3,
            Key.D4 or Key.NumPad4 => 4,
            Key.D5 or Key.NumPad5 => 5,
            Key.D6 or Key.NumPad6 => 6,
            Key.D7 or Key.NumPad7 => 7,
            Key.D8 or Key.NumPad8 => 8,
            Key.D9 or Key.NumPad9 => 9,
            _ => 0
        };

        return hotkeyNumber > 0;
    }

    private async Task ExecuteRegionHotkeyAsync(int hotkeyNumber)
    {
        if (this.FindAncestorOfType<MainWindow>()?.DataContext is not MainWindowViewModel mainWindowViewModel)
        {
            return;
        }

        var command = hotkeyNumber switch
        {
            1 => mainWindowViewModel.RunRegion1Command,
            2 => mainWindowViewModel.RunRegion2Command,
            3 => mainWindowViewModel.RunRegion3Command,
            4 => mainWindowViewModel.RunRegion4Command,
            5 => mainWindowViewModel.RunRegion5Command,
            6 => mainWindowViewModel.RunRegion6Command,
            7 => mainWindowViewModel.RunRegion7Command,
            8 => mainWindowViewModel.RunRegion8Command,
            9 => mainWindowViewModel.RunRegion9Command,
            _ => null
        };

        if (command is not null && command.CanExecute(null))
        {
            await command.ExecuteAsync(null).ConfigureAwait(true);
        }
    }

    private void OnPreviousParseIssueClicked(object? sender, RoutedEventArgs e)
    {
        NavigateParseIssue(-1);
    }

    private void OnNextParseIssueClicked(object? sender, RoutedEventArgs e)
    {
        NavigateParseIssue(1);
    }

    private void NavigateParseIssue(int direction)
    {
        if (DataContext is not DocumentTabViewModel document || document.ParseIssues.Count == 0)
        {
            return;
        }

        var issues = document.ParseIssues;
        var caret = Editor.CaretOffset;
        var selectedIndex = ParseIssueList.SelectedIndex;
        int targetIndex;
        if (selectedIndex >= 0 && selectedIndex < issues.Count &&
            ReferenceEquals(ParseIssueList.SelectedItem, issues[selectedIndex]) && issues[selectedIndex].StartOffset == caret)
        {
            targetIndex = (selectedIndex + direction + issues.Count) % issues.Count;
        }
        else if (direction > 0)
        {
            targetIndex = 0;
            while (targetIndex < issues.Count && issues[targetIndex].StartOffset <= caret)
            {
                targetIndex++;
            }
            targetIndex %= issues.Count;
        }
        else
        {
            targetIndex = issues.Count - 1;
            while (targetIndex >= 0 && issues[targetIndex].StartOffset >= caret)
            {
                targetIndex--;
            }
            if (targetIndex < 0)
            {
                targetIndex = issues.Count - 1;
            }
        }

        if (ParseIssueList.SelectedIndex != targetIndex)
        {
            ParseIssueList.SelectedItem = issues[targetIndex];
        }
        else
        {
            NavigateToParseIssue(issues[targetIndex], focusEditor: false);
        }
        FocusEditor();
    }

    internal bool NavigateToParseIssue(ParseIssueViewModel issue, bool focusEditor)
    {
        if (DataContext is not DocumentTabViewModel document || !document.ParseIssues.Contains(issue) ||
            Editor.Document is not { } source || Editor.Text != document.Text)
        {
            return false;
        }

        var offset = Math.Clamp(issue.StartOffset, 0, source.TextLength);
        RevealOffset(offset);
        RevealDiagnosticSpan(source, offset, issue);
        document.ActiveParseIssue = issue;

        if (focusEditor)
        {
            FocusEditor();
        }
        return true;
    }

    private void UpdateActiveParseIssueFromCaret()
    {
        if (!IsActivePane || DataContext is not DocumentTabViewModel document || Editor.Document is null)
        {
            return;
        }

        document.ActiveParseIssue = Editor.Text == document.Text ? FindIssueAtCaret(document) : null;
    }

    private void ToggleCommentSelection()
    {
        var lines = GetSelectedLines();
        var shouldUncomment = lines
            .Where(static line => !string.IsNullOrWhiteSpace(line))
            .All(static line =>
            {
                var indentLength = line.Length - line.TrimStart().Length;
                return indentLength < line.Length && line[indentLength] == '#';
            });

        if (shouldUncomment)
        {
            UncommentSelection();
            return;
        }

        CommentSelection();
    }

    private void ApplyLineTransform(Func<IReadOnlyList<string>, IReadOnlyList<string>> transform, bool preserveSelection)
    {
        if (Editor.Document is null)
        {
            return;
        }

        var selection = GetSelectedLineRange();
        var lines = new List<string>(selection.EndLine - selection.StartLine + 1);
        for (var lineNumber = selection.StartLine; lineNumber <= selection.EndLine; lineNumber++)
        {
            lines.Add(Editor.Document.GetText(Editor.Document.GetLineByNumber(lineNumber)));
        }

        var updatedLines = transform(lines);
        var replacement = string.Join(Environment.NewLine, updatedLines);
        var startLine = Editor.Document.GetLineByNumber(selection.StartLine);
        var endLine = Editor.Document.GetLineByNumber(selection.EndLine);
        var offset = startLine.Offset;
        var length = endLine.EndOffset - startLine.Offset;

        Editor.Document.Replace(offset, length, replacement);

        if (preserveSelection)
        {
            Editor.Select(offset, replacement.Length);
        }
        else
        {
            Editor.CaretOffset = offset + replacement.Length;
        }

        FocusEditor();
    }

    private (int StartLine, int EndLine) GetSelectedLineRange()
    {
        var document = Editor.Document!;
        if (Editor.SelectionLength <= 0)
        {
            var currentLine = Math.Max(Editor.TextArea.Caret.Line, 1);
            return (currentLine, currentLine);
        }

        var startOffset = Math.Min(Editor.SelectionStart, Editor.SelectionStart + Editor.SelectionLength);
        var endOffset = Math.Max(Editor.SelectionStart, Editor.SelectionStart + Editor.SelectionLength);
        var startLine = document.GetLineByOffset(startOffset).LineNumber;
        var endLine = document.GetLineByOffset(Math.Max(startOffset, endOffset - 1)).LineNumber;
        return (startLine, endLine);
    }

    private IReadOnlyList<string> GetSelectedLines()
    {
        if (Editor.Document is null)
        {
            return [];
        }

        var range = GetSelectedLineRange();
        var lines = new List<string>(range.EndLine - range.StartLine + 1);
        for (var lineNumber = range.StartLine; lineNumber <= range.EndLine; lineNumber++)
        {
            lines.Add(Editor.Document.GetText(Editor.Document.GetLineByNumber(lineNumber)));
        }

        return lines;
    }

    private void ReplaceSelection(string text)
    {
        if (Editor.Document is null)
        {
            return;
        }

        var start = Editor.SelectionStart;
        var length = Editor.SelectionLength;
        var replacementOffset = length > 0 ? start : Editor.CaretOffset;
        Editor.Document.Replace(replacementOffset, Math.Max(length, 0), text);
        Editor.CaretOffset = replacementOffset + text.Length;
    }

    private void OnFindPreviousClicked(object? sender, RoutedEventArgs e)
    {
        FindMatch(forward: false);
    }

    private void OnFindNextClicked(object? sender, RoutedEventArgs e)
    {
        FindMatch(forward: true);
    }

    private void OnFindPanelKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None })
        {
            e.Handled = true;
            CloseFindBar();
        }
        else if (e.Key == Key.Enter && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift &&
            FindTextBox.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            FindMatch(forward: e.KeyModifiers == KeyModifiers.None, focusEditor: false);
        }
    }

    private void OnCloseFindReplaceClicked(object? sender, RoutedEventArgs e) => CloseFindBar();

    private void CloseFindBar()
    {
        FindReplacePanel.IsVisible = false;
        FocusEditor();
    }

    private void OnReplaceClicked(object? sender, RoutedEventArgs e)
    {
        var findText = FindTextBox.Text ?? string.Empty;
        if (string.IsNullOrEmpty(findText))
        {
            ReplaceStatusText.Text = "Enter text to replace.";
            return;
        }

        if (string.Equals(Editor.SelectedText, findText, StringComparison.OrdinalIgnoreCase))
        {
            ReplaceSelection(ReplaceTextBox.Text ?? string.Empty);
            ReplaceStatusText.Text = "Replaced current match.";
            FindMatch(forward: true);
            return;
        }

        if (!FindMatch(forward: true))
        {
            ReplaceStatusText.Text = "No match found.";
            return;
        }

        if (string.Equals(Editor.SelectedText, findText, StringComparison.OrdinalIgnoreCase))
        {
            ReplaceSelection(ReplaceTextBox.Text ?? string.Empty);
            ReplaceStatusText.Text = "Replaced current match.";
        }
    }

    private void OnReplaceAllClicked(object? sender, RoutedEventArgs e)
    {
        var findText = FindTextBox.Text ?? string.Empty;
        if (string.IsNullOrEmpty(findText))
        {
            ReplaceStatusText.Text = "Enter text to replace.";
            return;
        }

        var replaceText = ReplaceTextBox.Text ?? string.Empty;
        var comparison = StringComparison.OrdinalIgnoreCase;
        var text = Editor.Text;
        var count = 0;
        var index = 0;
        var builder = new System.Text.StringBuilder(text.Length);

        while (index < text.Length)
        {
            var matchIndex = text.IndexOf(findText, index, comparison);
            if (matchIndex < 0)
            {
                builder.Append(text, index, text.Length - index);
                break;
            }

            builder.Append(text, index, matchIndex - index);
            builder.Append(replaceText);
            count++;
            index = matchIndex + findText.Length;
        }

        if (count == 0)
        {
            ReplaceStatusText.Text = "No matches found.";
            return;
        }

        Editor.Text = builder.ToString();
        Editor.CaretOffset = 0;
        ReplaceStatusText.Text = $"Replaced {count} match{(count == 1 ? string.Empty : "es")}.";
        FocusEditor();
    }

    private void OnGotoLineClicked(object? sender, RoutedEventArgs e)
    {
        if (!int.TryParse(GotoLineTextBox.Text, out var lineNumber) || Editor.Document is null)
        {
            GotoLineStatusText.Text = "Enter a valid line number.";
            return;
        }

        lineNumber = Math.Clamp(lineNumber, 1, Editor.Document.LineCount);
        var line = Editor.Document.GetLineByNumber(lineNumber);
        if (_attachedDocument is { } document &&
            this.FindAncestorOfType<MainWindow>()?.DataContext is MainWindowViewModel owner && ReferenceEquals(owner.SelectedDocument, document))
        {
            owner.RecordSourceJump(new(document, Editor.CaretOffset), document, line.Offset);
        }
        RevealOffset(line.Offset);
        GotoLineStatusText.Text = $"Moved to line {lineNumber}.";
        FocusEditor();
    }

    private void OnCloseGotoLineClicked(object? sender, RoutedEventArgs e)
    {
        GotoLinePanel.IsVisible = false;
        FocusEditor();
    }

    private bool FindMatch(bool forward, bool focusEditor = true)
    {
        var query = FindTextBox.Text ?? string.Empty;
        if (string.IsNullOrEmpty(query))
        {
            FindStatusText.Text = "Enter text to find.";
            return false;
        }

        var text = Editor.Text;
        if (string.IsNullOrEmpty(text))
        {
            FindStatusText.Text = "Document is empty.";
            return false;
        }

        var comparison = StringComparison.OrdinalIgnoreCase;
        var selectionLength = Editor.SelectionLength;
        var selectionStart = selectionLength > 0 ? Editor.SelectionStart : Editor.CaretOffset;
        var matchIndex = forward
            ? text.IndexOf(query, selectionStart + selectionLength, comparison)
            : text.AsSpan(0, selectionStart).LastIndexOf(query.AsSpan(), comparison);

        if (matchIndex < 0)
        {
            matchIndex = forward
                ? text.IndexOf(query, 0, comparison)
                : text.LastIndexOf(query, text.Length - 1, comparison);
        }

        if (matchIndex < 0)
        {
            FindStatusText.Text = "No matches found.";
            return false;
        }

        RevealOffset(matchIndex);
        Editor.Select(matchIndex, query.Length);
        Editor.CaretOffset = matchIndex + query.Length;
        var line = Editor.Document?.GetLineByOffset(matchIndex);
        if (line is not null)
        {
            var column = matchIndex - line.Offset + 1;
            FindStatusText.Text = $"Ln {line.LineNumber}, Col {column}";
        }

        if (focusEditor)
        {
            FocusEditor();
        }
        return true;
    }

    private ParseIssueViewModel? FindIssueAtCaret(DocumentTabViewModel document)
    {
        var offset = Editor.CaretOffset;
        return document.ParseIssues.FirstOrDefault(issue => issue.StartOffset == offset)
            ?? document.ParseIssues.FirstOrDefault(issue => issue.StartOffset < offset && offset < issue.EndOffset)
            ?? document.ParseIssues.Where(issue => issue.Line == Editor.TextArea.Caret.Line)
                .MinBy(issue => Math.Abs(issue.StartOffset - offset));
    }

    private sealed class DocumentMarkerColorizer : DocumentColorizingTransformer
    {
        private static readonly IBrush BreakpointBrush = new SolidColorBrush(Color.Parse("#33C94F4F"));
        private static readonly IBrush TracepointBrush = new SolidColorBrush(Color.Parse("#2058BEB9"));
        private static readonly IBrush ParseIssueBrush = new SolidColorBrush(Color.Parse("#332B1B05"));
        private static readonly IBrush CurrentExecutionBrush = new SolidColorBrush(Color.Parse("#2247B36B"));
        private static readonly IBrush StatementStopBrush = new SolidColorBrush(Color.Parse("#804B52"));
        private static readonly IBrush StatementTraceBrush = new SolidColorBrush(Color.Parse("#3C7773"));
        private static readonly IBrush DisabledStatementBrush = new SolidColorBrush(Color.Parse("#384150"));
        private static readonly IBrush ParseIssueForeground = new SolidColorBrush(Color.Parse("#FDE68A"));

        public DocumentTabViewModel? Document { get; set; }

        protected override void ColorizeLine(DocumentLine line)
        {
            var document = Document;
            if (document is null)
            {
                return;
            }

            if (document.LineWideBreakpointTints.Contains(line.LineNumber))
            {
                var brush = document.TracepointLines.Contains(line.LineNumber) ? TracepointBrush : BreakpointBrush;
                ColorizeRange(line.Offset, line.EndOffset, properties => properties.SetBackgroundBrush(brush));
            }

            if (document.CurrentExecutionLine == line.LineNumber)
            {
                ColorizeRange(line.Offset, line.EndOffset, static properties => properties.SetBackgroundBrush(CurrentExecutionBrush));
            }

            foreach (var point in document.StatementBreakpointMarks.Where(point => point.Line == line.LineNumber))
            {
                var start = line.Offset + point.Column - 1;
                var brush = point.Enabled ? point.IsTracepoint ? StatementTraceBrush : StatementStopBrush : DisabledStatementBrush;
                ColorizeRange(start, Math.Min(start + point.Length, line.EndOffset), properties => properties.SetBackgroundBrush(brush));
            }

            foreach (var issue in document.ParseIssues)
            {
                if (GetDiagnosticSpan(line, issue) is not { } span)
                {
                    continue;
                }

                ColorizeRange(span.Offset, span.EndOffset, static properties =>
                {
                    properties.SetBackgroundBrush(ParseIssueBrush);
                    properties.SetForegroundBrush(ParseIssueForeground);
                    properties.SetTextDecorations(ParseIssueTextDecorations);
                });
            }
        }

        private void ColorizeRange(int startOffset, int endOffset, Action<VisualLineElementTextRunProperties> apply)
        {
            if (endOffset <= startOffset)
            {
                return;
            }

            ChangeLinePart(startOffset, endOffset, visualLineElement => apply(visualLineElement.TextRunProperties));
        }
    }

    private sealed class DocumentMarkerMargin : AbstractMargin
    {
        private const string GutterHelp = "Editor markers. Click to toggle a stop. Right-click or use Alt+F9 for breakpoint actions.";
        private static readonly IBrush BreakpointBrush = new SolidColorBrush(Color.Parse("#E06767"));
        private static readonly IBrush ParseIssueBrush = new SolidColorBrush(Color.Parse("#F2BF51"));
        private static readonly IBrush BookmarkBrush = new SolidColorBrush(Color.Parse("#659AF9"));
        private static readonly IBrush CurrentExecutionBrush = new SolidColorBrush(Color.Parse("#66D398"));
        private static readonly IBrush CurrentExecutionFillBrush = new SolidColorBrush(Color.Parse("#1B3B2A"));
        private static readonly IBrush FoldedMarkerBrush = new SolidColorBrush(Color.Parse("#8293AA"));
        private static readonly IPen BreakpointPen = new Pen(BreakpointBrush, 1.5);
        private static readonly IPen PendingBreakpointPen = new Pen(new SolidColorBrush(Color.Parse("#E9BD82")), 1.5);
        private static readonly IBrush TracepointBrush = new SolidColorBrush(Color.Parse("#65C9C5"));
        private static readonly IPen TracepointPen = new Pen(TracepointBrush, 1.5);
        private static readonly IPen ParseIssuePen = new Pen(ParseIssueBrush, 1.5);
        private static readonly IPen BookmarkPen = new Pen(BookmarkBrush, 1.5);
        private static readonly IPen CurrentExecutionPen = new Pen(CurrentExecutionBrush, 1.5);
        private static readonly Geometry TracepointDiamond = Geometry.Parse("M0,-4.5 L4.5,0 0,4.5 -4.5,0 Z");
        private static readonly Geometry BookmarkFlag = Geometry.Parse("M-3.5,-4.5 L3.5,-4.5 3.5,4.5 0,2 -3.5,4.5 Z");
        private static readonly Geometry ExecutionArrow = Geometry.Parse("M-4.5,-4.5 L4.5,0 -4.5,4.5 Z");
        private static readonly Geometry DiagnosticTriangle = Geometry.Parse("M0,-4.5 L4.5,4 -4.5,4 Z");
        private EditorGutterMarkers _markers = EditorGutterMarkers.Capture(null);
        private VisualLine? _hoveredLine;

        public DocumentTabViewModel? MarkerDocument { get; set; }

        public Func<int, Task>? ToggleBreakpointRequested { get; set; }

        public Func<int, double, bool>? BreakpointActionsRequested { get; set; }

        public DocumentMarkerMargin()
        {
            AutomationProperties.SetName(this, "Editor marker gutter");
            AutomationProperties.SetHelpText(this, GutterHelp);
            ToolTip.SetShouldUseOverlayLayer(this, true);
            ContextRequested += (_, e) =>
            {
                if (e.TryGetPosition(this, out var point) && FindLine(point.Y) is { } line)
                    e.Handled = BreakpointActionsRequested?.Invoke(line.FirstDocumentLine.LineNumber,
                        line.VisualTop + line.TextLines[0].Height - TextView!.VerticalOffset) == true;
            };
        }

        protected override Size MeasureOverride(Size availableSize) => new(EditorGutterMarkers.Width, 0);

        public void Refresh()
        {
            _markers = EditorGutterMarkers.Capture(MarkerDocument);
            ClearHover();
            InvalidateVisual();
        }

        public override void Render(DrawingContext drawingContext)
        {
            base.Render(drawingContext);
            // Keep the empty gutter hit-testable before its first marker is drawn.
            drawingContext.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));

            if (TextView is not { VisualLinesValid: true } view)
            {
                return;
            }

            using var clip = drawingContext.PushClip(new Rect(Bounds.Size));
            Span<EditorGutterGlyph> glyphs = stackalloc EditorGutterGlyph[4];
            foreach (var visualLine in view.VisualLines)
            {
                var row = DescribeLine(visualLine);
                var height = visualLine.TextLines[0].Height;
                var top = visualLine.VisualTop - view.VerticalOffset;
                if (row.HasExecution)
                {
                    drawingContext.DrawRectangle(CurrentExecutionFillBrush, null, new Rect(0, top, Bounds.Width, height));
                }
                var count = row.CopyGlyphs(height, glyphs);
                foreach (var glyph in glyphs[..count])
                {
                    DrawGlyph(drawingContext, glyph, top);
                }
                if (row.HasFoldedMarkers)
                {
                    drawingContext.DrawRectangle(FoldedMarkerBrush, null, new Rect(3, top + height - 2, 3, 1));
                    drawingContext.DrawRectangle(FoldedMarkerBrush, null, new Rect(8, top + height - 2, 3, 1));
                }
            }
        }

        private static void DrawGlyph(DrawingContext context, EditorGutterGlyph glyph, double top)
        {
            if (glyph.Bounds.Width <= 0)
            {
                return;
            }

            var (brush, pen, shape) = glyph.Marker switch
            {
                EditorGutterMarker.Execution => (CurrentExecutionBrush, CurrentExecutionPen, ExecutionArrow),
                EditorGutterMarker.Bookmark => (BookmarkBrush, BookmarkPen, BookmarkFlag),
                EditorGutterMarker.Diagnostic => (ParseIssueBrush, ParseIssuePen, DiagnosticTriangle),
                _ when glyph.IsTracepoint => (TracepointBrush, TracepointPen, TracepointDiamond),
                _ => (BreakpointBrush, BreakpointPen, (Geometry?)null)
            };
            var outline = glyph.IsFolded || glyph.Marker == EditorGutterMarker.Breakpoint &&
                glyph.BreakpointState != EditorGutterBreakpointState.Enabled;
            var fill = outline ? null : brush;
            var stroke = glyph.Marker == EditorGutterMarker.Breakpoint && glyph.BreakpointState == EditorGutterBreakpointState.Pending
                ? PendingBreakpointPen : outline ? pen : null;
            var scale = glyph.Bounds.Width / 11;
            var center = glyph.Bounds.Center;
            using var transform = context.PushTransform(new Matrix(scale, 0, 0, scale, center.X, top + center.Y));
            if (glyph.Marker == EditorGutterMarker.Breakpoint && glyph.HasMixedBreakpoints)
            {
                context.DrawEllipse(fill, stroke, new Point(-1.6, 0.7), 3.3, 3.3);
                using var accent = context.PushTransform(new Matrix(.62, 0, 0, .62, 2.2, -1.4));
                context.DrawGeometry(outline ? null : TracepointBrush, outline ? TracepointPen : null, TracepointDiamond);
                return;
            }
            if (shape is null)
            {
                context.DrawEllipse(fill, stroke, default, 4.5, 4.5);
            }
            else
            {
                context.DrawGeometry(fill, stroke, shape);
            }
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            var line = FindLine(e.GetPosition(this).Y);
            if (ReferenceEquals(line, _hoveredLine))
            {
                return;
            }
            if (line is null || DescribeLine(line).Describe() is not { } description)
            {
                ClearHover();
                _hoveredLine = line;
                return;
            }

            _hoveredLine = line;
            AutomationProperties.SetHelpText(this, description);
            // Adjacent rows share this control, so preserve an already open tooltip.
            if (ToolTip.GetTip(this) is TextBlock tip)
            {
                tip.Text = description;
            }
            else
            {
                ToolTip.SetTip(this, new TextBlock { Text = description, MaxWidth = 340, TextWrapping = TextWrapping.Wrap });
            }
        }

        protected override void OnPointerExited(PointerEventArgs e)
        {
            base.OnPointerExited(e);
            ClearHover();
        }

        public void ClearRetiredHover()
        {
            if (_hoveredLine?.IsDisposed == true)
            {
                ClearHover();
            }
        }

        public void ClearHover()
        {
            _hoveredLine = null;
            if (ToolTip.GetTip(this) is null)
            {
                return;
            }
            ToolTip.SetIsOpen(this, false);
            ToolTip.SetTip(this, null);
            AutomationProperties.SetHelpText(this, GutterHelp);
        }

        protected override async void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);

            var pointer = e.GetCurrentPoint(this);
            if (pointer.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed)
            {
                return;
            }

            e.Handled = true;
            if (FindLine(pointer.Position.Y) is { } visualLine && ToggleBreakpointRequested is not null)
            {
                await ToggleBreakpointRequested(visualLine.FirstDocumentLine.LineNumber).ConfigureAwait(true);
            }
        }

        private VisualLine? FindLine(double relativeY) => TextView is { VisualLinesValid: true } view
            ? view.VisualLines.FirstOrDefault(line => relativeY + view.VerticalOffset >= line.VisualTop &&
                relativeY + view.VerticalOffset < line.VisualTop + line.Height) : null;

        private EditorGutterMarkers.Row DescribeLine(VisualLine line) =>
            _markers.ForVisualLine(line.FirstDocumentLine.LineNumber, line.LastDocumentLine.LineNumber);

        public string? DescribeLines(int first, int last) => _markers.ForVisualLine(first, last).Describe();
    }
}
