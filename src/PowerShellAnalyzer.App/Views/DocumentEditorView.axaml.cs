using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Document;
using AvaloniaEdit.Folding;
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
    private CancellationTokenSource? _completionRefresh;
    private MainWindowViewModel? _completionOwner;
    private bool _completionIsExplicit;
    private readonly DocumentMarkerColorizer _markerColorizer = new();
    private readonly DocumentMarkerMargin _markerMargin = new();
    private readonly PowerShellRegionFoldingStrategy _foldingStrategy = new();
    private FoldingManager? _foldingManager;
    private bool _syncingFromEditor;
    private bool _syncingFromViewModel;
    private DocumentTabViewModel? _attachedDocument;

    public DocumentEditorView()
    {
        InitializeComponent();
        WireEditor();
        WireBreakpointMenu();
        WireDataTips();
        WireSignatureHelp();
        ParseIssueList.DoubleTapped += OnParseIssueDoubleTapped;
        ParseIssueList.SelectionChanged += OnParseIssueSelectionChanged;
        DataContextChanged += OnDataContextChanged;
        AddHandler(KeyDownEvent, OnEditorPreviewKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        CancelAliasExpansion();
        DismissCompletion();
        DismissSignatureHelp();
        DismissDataTip();
        AttachToDocument(DataContext as DocumentTabViewModel);
        SyncFromViewModel();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        CancelAliasExpansion();
        DismissCompletion();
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

        _foldingManager ??= FoldingManager.Install(Editor.TextArea);
        Editor.TextChanged += OnEditorTextChanged;
        Editor.Document.Changing += OnEditorDocumentChanging;
        Editor.TextArea.Caret.PositionChanged += OnCaretPositionChanged;
        Editor.TextArea.SelectionChanged += OnEditorSelectionChanged;
        Editor.TextArea.TextEntering += OnAliasTextEntering;
        Editor.TextArea.TextEntered += OnTextEntered;
        Editor.TextArea.LostFocus += OnEditorLostFocus;
        Editor.TextArea.KeyDown += OnEditorKeyDown;
    }

    private void SyncFromViewModel()
    {
        if (DataContext is not DocumentTabViewModel document)
        {
            return;
        }

        _syncingFromViewModel = true;

        try
        {
            if (!string.Equals(Editor.Text, document.Text, StringComparison.Ordinal))
            {
                Editor.Text = document.Text;
            }

            if (document.CaretOffset >= 0 && document.CaretOffset <= Editor.Text.Length)
            {
                Editor.CaretOffset = document.CaretOffset;
            }
        }
        finally
        {
            _syncingFromViewModel = false;
        }

        RefreshFoldings();
    }

    private void AttachToDocument(DocumentTabViewModel? document)
    {
        if (ReferenceEquals(_attachedDocument, document))
        {
            return;
        }

        if (_attachedDocument is not null)
        {
            _attachedDocument.PropertyChanged -= OnAttachedDocumentPropertyChanged;
            _attachedDocument.ParseIssues.CollectionChanged -= OnMarkerCollectionChanged;
            _attachedDocument.BreakpointLines.CollectionChanged -= OnMarkerCollectionChanged;
            _attachedDocument.BookmarkLines.CollectionChanged -= OnMarkerCollectionChanged;
        }

        _attachedDocument = document;
        _markerColorizer.Document = document;
        _markerMargin.MarkerDocument = document;

        if (_attachedDocument is not null)
        {
            _attachedDocument.PropertyChanged += OnAttachedDocumentPropertyChanged;
            _attachedDocument.ParseIssues.CollectionChanged += OnMarkerCollectionChanged;
            _attachedDocument.BreakpointLines.CollectionChanged += OnMarkerCollectionChanged;
            _attachedDocument.BookmarkLines.CollectionChanged += OnMarkerCollectionChanged;
        }

        InvalidateEditorMarkers();
        UpdateActiveParseIssueFromCaret();
    }

    private void OnAttachedDocumentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DocumentTabViewModel.SourcePath) or nameof(DocumentTabViewModel.WorkingCopyPath))
        {
            DismissDataTip();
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
            or nameof(DocumentTabViewModel.TracepointLines))
        {
            InvalidateEditorMarkers();
            return;
        }

        if (e.PropertyName is nameof(DocumentTabViewModel.Text) or nameof(DocumentTabViewModel.CaretOffset))
        {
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
        UpdateActiveParseIssueFromCaret();
    }

    private void InvalidateEditorMarkers()
    {
        Editor.TextArea.TextView.Redraw();
        _markerMargin.InvalidateVisual();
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
        return ShowCompletionAsync();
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
        GotoLinePanel.IsVisible = false;
        FindReplacePanel.IsVisible = true;
        ReplaceLabel.IsVisible = withReplace;
        ReplaceTextBox.IsVisible = withReplace;
        ReplaceButton.IsVisible = withReplace;
        ReplaceAllButton.IsVisible = withReplace;
        ReplaceStatusText.IsVisible = withReplace;
        FindStatusText.Text = string.Empty;
        ReplaceStatusText.Text = string.Empty;
        FindTextBox.Text ??= Editor.SelectedText;
        Dispatcher.UIThread.Post(() =>
        {
            FindTextBox.Focus();
            FindTextBox.SelectAll();
        }, DispatcherPriority.Input);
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

    public void InsertSnippet(string snippetText)
    {
        if (string.IsNullOrEmpty(snippetText))
        {
            return;
        }

        ReplaceSelection(snippetText);
        FocusEditor();
    }

    internal ContextHelpSource GetHelpSource() => new(Editor.Text, Editor.CaretOffset, Editor.SelectedText);

    private void RefreshFoldings()
    {
        if (_foldingManager is null || Editor.Document is null)
        {
            return;
        }

        _foldingStrategy.UpdateFoldings(_foldingManager, Editor.Document);
    }

    private readonly List<SourceTextEdit> _sourceEdits = [];

    private void OnEditorDocumentChanging(object? sender, DocumentChangeEventArgs edit)
    {
        if (!_syncingFromViewModel)
        {
            _sourceEdits.Add(new SourceTextEdit(edit.Offset, edit.RemovedText.Text, edit.InsertedText.Text));
        }
    }

    private void OnEditorTextChanged(object? sender, EventArgs e)
    {
        CancelAliasExpansion();
        DismissCompletion();
        DismissSignatureHelp();
        DismissDataTip();
        if (_syncingFromViewModel || DataContext is not DocumentTabViewModel document)
        {
            _sourceEdits.Clear();
            return;
        }

        var edits = _sourceEdits.ToArray();
        _sourceEdits.Clear();
        _syncingFromEditor = true;
        try
        {
            UpdateDocumentCaretFromEditor(document);
            document.SetEditorText(Editor.Text, edits);
        }
        finally
        {
            _syncingFromEditor = false;
        }

        RefreshFoldings();
        UpdateActiveParseIssueFromCaret();
    }

    private void OnCaretPositionChanged(object? sender, EventArgs e)
    {
        CancelAliasExpansion();
        DismissCompletion();
        DismissSignatureHelp();
        if (DataContext is not DocumentTabViewModel document)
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
        if (e.Text is not { Length: 1 } || !EditorCompletionTrigger.IsCandidate(e.Text[0]))
        {
            return;
        }

        if (aliasInput is not null && ReferenceEquals(aliasInput.Event, e) && MatchesTypedSpace(aliasInput))
        {
            await ExpandAliasAsync(aliasInput);
        }
        else
        {
            await ShowCompletionAsync(automatic: true);
        }
    }

    private void OnEditorLostFocus(object? sender, RoutedEventArgs e)
    {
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

    private void OnEditorPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (!Editor.TextArea.IsFocused || TryHandleSignatureHelpKey(e))
        {
            return;
        }

        if (_completionWindow is not null && e.Key == Key.Tab && e.KeyModifiers == KeyModifiers.Shift)
        {
            // AvaloniaEdit accepts either Tab chord in the popup; keep Shift+Tab for outdent.
            DismissCompletion();
        }
    }

    private async void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.L && e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Shift)
                                               or (KeyModifiers.Meta | KeyModifiers.Shift))
        {
            e.Handled = true;
            await ExpandAliasAtCaretAsync();
            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && TryGetRegionHotkeyNumber(e.Key, out var hotkeyNumber))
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
            await ShowCompletionAsync();
        }
    }

    private void OnEditorSelectionChanged(object? sender, EventArgs e)
    {
        CancelAliasExpansion();
        DismissSignatureHelp();
    }

    private async Task ShowCompletionAsync(bool automatic = false)
    {
        if (!automatic)
        {
            CancelAliasExpansion();
        }

        DismissCompletion();
        DismissSignatureHelp();
        if (!Editor.TextArea.IsFocused || DataContext is not DocumentTabViewModel document)
        {
            return;
        }

        if (this.FindAncestorOfType<MainWindow>()?.DataContext is not MainWindowViewModel owner ||
            !ReferenceEquals(owner.SelectedDocument, document))
        {
            return;
        }

        using var refresh = new CancellationTokenSource();
        _completionRefresh = refresh;
        _completionOwner = owner;
        _completionIsExplicit = !automatic;
        owner.PropertyChanged += OnCompletionOwnerPropertyChanged;
        var text = Editor.Text;
        var caret = Editor.CaretOffset;
        try
        {
            if (automatic)
            {
                await Task.Delay(100, refresh.Token);
                if (!await Task.Run(() => EditorCompletionTrigger.IsEligible(text, caret), refresh.Token))
                {
                    return;
                }
            }

            refresh.Token.ThrowIfCancellationRequested();
            var completions = await owner.GetEditorCompletionsAsync(text, caret, refresh.Token);
            if (refresh.IsCancellationRequested || completions.Count == 0)
            {
                return;
            }

            var span = completions[0];
            if (span.ReplacementIndex < 0 || span.ReplacementIndex > text.Length ||
                span.ReplacementLength < 0 || span.ReplacementLength > text.Length - span.ReplacementIndex)
            {
                return;
            }

            ShowCompletionWindow(completions, span.ReplacementIndex, span.ReplacementLength);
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

    private void ShowCompletionWindow(IReadOnlyList<CompletionItem> completions, int start, int length)
    {
        DismissDataTip();
        var window = new CompletionWindow(Editor.TextArea)
        {
            StartOffset = start,
            EndOffset = start + length,
            Width = 320,
            MaxHeight = 168
        };
        // PowerShell has already filtered and ranked these matches for the current snapshot.
        var list = window.CompletionList;
        list.IsFiltering = false;
        foreach (var completion in completions)
        {
            list.CompletionData.Add(new EditorCompletionData(completion));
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

        void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            details.DataContext = (list.SelectedItem as EditorCompletionData)?.Candidate;
            details.IsVisible = details.DataContext is not null;
        }

        _completionWindow = window;
        window.Closed += (_, _) =>
        {
            list.SelectionChanged -= OnSelectionChanged;
            if (ReferenceEquals(_completionWindow, window))
            {
                DismissCompletion();
            }
        };
        window.Show();
        var listBox = list.ListBox;
        listBox.ItemTemplate = new FuncDataTemplate<EditorCompletionData>(
            (item, _) => item is null ? null : new CompletionCandidateRow { DataContext = item.Candidate });
        ScrollViewer.SetHorizontalScrollBarVisibility(listBox, ScrollBarVisibility.Disabled);
        list.SelectedItem = list.CompletionData[0];
    }

    private void DismissCompletion()
    {
        _completionIsExplicit = false;
        if (_completionOwner is not null)
        {
            _completionOwner.PropertyChanged -= OnCompletionOwnerPropertyChanged;
            _completionOwner = null;
        }

        var refresh = _completionRefresh;
        _completionRefresh = null;
        refresh?.Cancel();
        var window = _completionWindow;
        _completionWindow = null;
        window?.Hide();
    }

    private async Task ToggleBreakpointAtLineAsync(int lineNumber)
    {
        if (DataContext is not DocumentTabViewModel document)
        {
            return;
        }

        if (this.FindAncestorOfType<MainWindow>()?.DataContext is not MainWindowViewModel mainWindowViewModel)
        {
            return;
        }

        var line = Editor.Document?.GetLineByNumber(Math.Max(lineNumber, 1));
        if (line is null)
        {
            return;
        }

        Editor.Focus();
        Editor.CaretOffset = line.Offset;
        document.CaretOffset = line.Offset;
        document.CaretLine = lineNumber;
        document.CaretColumn = 1;

        if (mainWindowViewModel.ToggleBreakpointCommand.CanExecute(null))
        {
            await mainWindowViewModel.ToggleBreakpointCommand.ExecuteAsync(null).ConfigureAwait(true);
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

        var orderedIssues = document.ParseIssues
            .OrderBy(static issue => issue.Line)
            .ThenBy(static issue => issue.Column)
            .ToArray();

        var currentOffset = Math.Max(Editor.CaretOffset, 0);
        var currentIndex = Array.FindIndex(orderedIssues, issue => GetIssueStartOffset(issue) >= currentOffset);
        if (direction < 0)
        {
            currentIndex = Array.FindLastIndex(orderedIssues, issue => GetIssueStartOffset(issue) < currentOffset);
        }

        if (currentIndex < 0)
        {
            currentIndex = direction >= 0 ? 0 : orderedIssues.Length - 1;
        }

        var target = orderedIssues[currentIndex];
        ParseIssueList.SelectedItem = target;
        NavigateToParseIssue(target, focusEditor: true);
    }

    private void NavigateToParseIssue(ParseIssueViewModel issue, bool focusEditor)
    {
        var line = Editor.Document?.GetLineByNumber(Math.Max(issue.Line, 1));
        if (line is null)
        {
            return;
        }

        var offset = line.Offset + Math.Clamp(issue.Column - 1, 0, Math.Max(line.Length, 0));
        Editor.CaretOffset = offset;
        Editor.ScrollTo(Math.Max(issue.Line - 2, 1), issue.Column);
        Editor.ScrollTo(issue.Line, issue.Column);
        UpdateActiveParseIssueFromCaret();

        if (focusEditor)
        {
            Editor.Focus();
            Editor.TextArea.Focus();
        }
    }

    private void UpdateActiveParseIssueFromCaret()
    {
        if (DataContext is not DocumentTabViewModel document || Editor.Document is null)
        {
            return;
        }

        var issue = FindIssueAtOffset(document, Editor.CaretOffset);
        document.ActiveParseIssue = issue;
        ToolTip.SetTip(Editor, issue?.InlineSummary);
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

    private void OnCloseFindReplaceClicked(object? sender, RoutedEventArgs e)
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
        Editor.CaretOffset = line.Offset;
        Editor.ScrollTo(lineNumber, 1);
        GotoLineStatusText.Text = $"Moved to line {lineNumber}.";
        FocusEditor();
    }

    private void OnCloseGotoLineClicked(object? sender, RoutedEventArgs e)
    {
        GotoLinePanel.IsVisible = false;
        FocusEditor();
    }

    private bool FindMatch(bool forward)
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
        var selectionStart = Editor.SelectionStart;
        var selectionLength = Editor.SelectionLength;
        var searchStart = forward
            ? Math.Clamp(selectionStart + Math.Max(selectionLength, 0), 0, text.Length)
            : Math.Clamp(selectionStart - 1, 0, text.Length);

        var matchIndex = forward
            ? text.IndexOf(query, searchStart, comparison)
            : text.LastIndexOf(query, searchStart, comparison);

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

        Editor.Select(matchIndex, query.Length);
        Editor.CaretOffset = matchIndex + query.Length;
        var line = Editor.Document?.GetLineByOffset(matchIndex);
        if (line is not null)
        {
            var column = matchIndex - line.Offset + 1;
            Editor.ScrollTo(line.LineNumber, column);
            FindStatusText.Text = $"Line {line.LineNumber}, column {column}.";
        }

        FocusEditor();
        return true;
    }

    private ParseIssueViewModel? FindIssueAtOffset(DocumentTabViewModel document, int offset)
    {
        if (Editor.Document is null)
        {
            return null;
        }

        foreach (var issue in document.ParseIssues)
        {
            var startOffset = GetIssueStartOffset(issue);
            var endOffset = startOffset + Math.Max(issue.SpanLength, 1);
            if (offset >= startOffset && offset <= endOffset)
            {
                return issue;
            }
        }

        var currentLine = Math.Max(Editor.TextArea.Caret.Line, 1);
        return document.ParseIssues.FirstOrDefault(issue => issue.Line == currentLine);
    }

    private int GetIssueStartOffset(ParseIssueViewModel issue)
    {
        var line = Editor.Document?.GetLineByNumber(Math.Max(issue.Line, 1));
        if (line is null)
        {
            return 0;
        }

        return line.Offset + Math.Clamp(issue.Column - 1, 0, Math.Max(line.Length, 0));
    }

    private sealed class DocumentMarkerColorizer : DocumentColorizingTransformer
    {
        private static readonly IBrush BreakpointBrush = new SolidColorBrush(Color.Parse("#33C94F4F"));
        private static readonly IBrush TracepointBrush = new SolidColorBrush(Color.Parse("#2058BEB9"));
        private static readonly IBrush ParseIssueBrush = new SolidColorBrush(Color.Parse("#332B1B05"));
        private static readonly IBrush CurrentExecutionBrush = new SolidColorBrush(Color.Parse("#2247B36B"));
        private static readonly IBrush ParseIssueForeground = new SolidColorBrush(Color.Parse("#FDE68A"));

        public DocumentTabViewModel? Document { get; set; }

        protected override void ColorizeLine(DocumentLine line)
        {
            var document = Document;
            if (document is null)
            {
                return;
            }

            if (document.BreakpointLines.Contains(line.LineNumber) && !document.DisabledBreakpointLines.Contains(line.LineNumber) &&
                !document.PendingBreakpointLines.Contains(line.LineNumber))
            {
                var brush = document.TracepointLines.Contains(line.LineNumber) ? TracepointBrush : BreakpointBrush;
                ColorizeRange(line.Offset, line.EndOffset, properties => properties.SetBackgroundBrush(brush));
            }

            if (document.CurrentExecutionLine == line.LineNumber)
            {
                ColorizeRange(line.Offset, line.EndOffset, static properties => properties.SetBackgroundBrush(CurrentExecutionBrush));
            }

            foreach (var issue in document.ParseIssues.Where(issue => issue.Line == line.LineNumber))
            {
                var startOffset = line.Offset + Math.Clamp(issue.Column - 1, 0, Math.Max(line.Length, 0));
                var extentLength = string.IsNullOrWhiteSpace(issue.ExtentText)
                    ? Math.Max(1, line.Length - Math.Clamp(issue.Column - 1, 0, line.Length))
                    : Math.Max(1, issue.ExtentText.Length);
                var endOffset = Math.Min(line.EndOffset, startOffset + extentLength);

                if (line.Length == 0)
                {
                    continue;
                }

                if (endOffset <= startOffset)
                {
                    endOffset = Math.Min(line.EndOffset, startOffset + 1);
                }

                ColorizeRange(startOffset, endOffset, static properties =>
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
        private static readonly IBrush BreakpointBrush = new SolidColorBrush(Color.Parse("#C94F4F"));
        private static readonly IBrush ParseIssueBrush = new SolidColorBrush(Color.Parse("#D6A100"));
        private static readonly IBrush BookmarkBrush = new SolidColorBrush(Color.Parse("#2563EB"));
        private static readonly IBrush CurrentExecutionBrush = new SolidColorBrush(Color.Parse("#2F855A"));
        private static readonly IBrush CurrentExecutionFillBrush = new SolidColorBrush(Color.Parse("#1B3B2A"));
        private static readonly IPen BreakpointPen = new Pen(new SolidColorBrush(Color.Parse("#7D2020")), 1);
        private static readonly IPen DisabledBreakpointPen = new Pen(BreakpointBrush, 1.5);
        private static readonly IPen PendingBreakpointPen = new Pen(new SolidColorBrush(Color.Parse("#E9BD82")), 1.5);
        private static readonly IBrush TracepointBrush = new SolidColorBrush(Color.Parse("#65C9C5"));
        private static readonly IPen TracepointPen = new Pen(TracepointBrush, 1);
        private static readonly Geometry TracepointDiamond = Geometry.Parse("M7,-5 L12,0 7,5 2,0 Z");
        private static readonly IPen ParseIssuePen = new Pen(new SolidColorBrush(Color.Parse("#7D5E00")), 1);
        private static readonly IPen BookmarkPen = new Pen(new SolidColorBrush(Color.Parse("#173E99")), 1);
        private static readonly IPen CurrentExecutionPen = new Pen(new SolidColorBrush(Color.Parse("#1E5A3C")), 1);

        public DocumentTabViewModel? MarkerDocument { get; set; }

        public Func<int, Task>? ToggleBreakpointRequested { get; set; }

        protected override Size MeasureOverride(Size availableSize)
        {
            return new Size(14, 0);
        }

        public override void Render(DrawingContext drawingContext)
        {
            base.Render(drawingContext);

            if (TextView is null || MarkerDocument is null)
            {
                return;
            }

            TextView.EnsureVisualLines();
            if (!TextView.VisualLinesValid)
            {
                return;
            }

            foreach (var visualLine in TextView.VisualLines)
            {
                var lineNumber = visualLine.FirstDocumentLine.LineNumber;
                var top = TextView.GetVisualTopByDocumentLine(lineNumber) - TextView.VerticalOffset;
                var centerY = top + (TextView.DefaultLineHeight / 2);

                if (MarkerDocument.BreakpointLines.Contains(lineNumber))
                {
                    var disabled = MarkerDocument.DisabledBreakpointLines.Contains(lineNumber);
                    var pending = MarkerDocument.PendingBreakpointLines.Contains(lineNumber);
                    if (MarkerDocument.TracepointLines.Contains(lineNumber))
                    {
                        using var transform = drawingContext.PushTransform(Matrix.CreateTranslation(0, centerY));
                        drawingContext.DrawGeometry(disabled || pending ? null : TracepointBrush,
                            pending ? PendingBreakpointPen : TracepointPen, TracepointDiamond);
                    }
                    else
                    {
                        drawingContext.DrawEllipse(disabled || pending ? null : BreakpointBrush,
                            pending ? PendingBreakpointPen : disabled ? DisabledBreakpointPen : BreakpointPen,
                            new Point(7, centerY), 4.5, 4.5);
                    }
                }

                if (MarkerDocument.BookmarkLines.Contains(lineNumber))
                {
                    var geometry = new StreamGeometry();
                    using (var context = geometry.Open())
                    {
                        context.BeginFigure(new Point(7, centerY - 5), true);
                        context.LineTo(new Point(11, centerY - 1));
                        context.LineTo(new Point(9, centerY + 5));
                        context.LineTo(new Point(5, centerY + 5));
                        context.LineTo(new Point(3, centerY - 1));
                        context.EndFigure(true);
                    }

                    drawingContext.DrawGeometry(BookmarkBrush, BookmarkPen, geometry);
                }

                if (MarkerDocument.CurrentExecutionLine == lineNumber)
                {
                    drawingContext.DrawRectangle(CurrentExecutionFillBrush, null, new Rect(0, top + 1, Bounds.Width, Math.Max(2, TextView.DefaultLineHeight - 2)));
                    var geometry = new StreamGeometry();
                    using (var context = geometry.Open())
                    {
                        context.BeginFigure(new Point(3, centerY - 5), true);
                        context.LineTo(new Point(11, centerY));
                        context.LineTo(new Point(3, centerY + 5));
                        context.EndFigure(true);
                    }

                    drawingContext.DrawGeometry(CurrentExecutionBrush, CurrentExecutionPen, geometry);
                }

                if (MarkerDocument.ParseIssues.Any(issue => issue.Line == lineNumber))
                {
                    var geometry = new StreamGeometry();
                    using (var context = geometry.Open())
                    {
                        context.BeginFigure(new Point(7, centerY - 5), true);
                        context.LineTo(new Point(2, centerY + 4));
                        context.LineTo(new Point(12, centerY + 4));
                        context.EndFigure(true);
                    }

                    drawingContext.DrawGeometry(ParseIssueBrush, ParseIssuePen, geometry);
                }
            }
        }

        protected override async void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);

            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed is false || TextView is null)
            {
                return;
            }

            var documentLine = TextView.GetDocumentLineByVisualTop(e.GetPosition(this).Y + TextView.VerticalOffset);
            if (documentLine is null)
            {
                return;
            }

            e.Handled = true;
            if (ToggleBreakpointRequested is not null)
            {
                await ToggleBreakpointRequested(documentLine.LineNumber).ConfigureAwait(true);
            }
        }
    }

    private sealed class PowerShellRegionFoldingStrategy
    {
        public void UpdateFoldings(FoldingManager foldingManager, TextDocument document)
        {
            var newFoldings = CreateRegionFoldings(document);
            foldingManager.UpdateFoldings(newFoldings, -1);
        }

        private static IEnumerable<NewFolding> CreateRegionFoldings(TextDocument document)
        {
            var foldings = new List<NewFolding>();
            var regions = new Stack<(int StartOffset, string Name)>();

            foreach (var line in document.Lines)
            {
                var text = document.GetText(line);
                var trimmed = text.Trim();

                if (trimmed.StartsWith("#region", StringComparison.OrdinalIgnoreCase))
                {
                    var name = trimmed.Length > "#region".Length
                        ? trimmed["#region".Length..].Trim()
                        : string.Empty;
                    regions.Push((line.Offset, name));
                    continue;
                }

                if (trimmed.StartsWith("#endregion", StringComparison.OrdinalIgnoreCase) && regions.Count > 0)
                {
                    var region = regions.Pop();
                    if (line.EndOffset > region.StartOffset)
                    {
                        foldings.Add(new NewFolding(region.StartOffset, line.EndOffset)
                        {
                            Name = string.IsNullOrWhiteSpace(region.Name) ? "#region" : $"#region {region.Name}"
                        });
                    }
                }
            }

            return foldings.OrderBy(static folding => folding.StartOffset);
        }
    }
}
