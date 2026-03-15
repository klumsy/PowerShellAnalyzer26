using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia;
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

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView : UserControl
{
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
        ParseIssueList.DoubleTapped += OnParseIssueDoubleTapped;
        ParseIssueList.SelectionChanged += OnParseIssueSelectionChanged;
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        AttachToDocument(DataContext as DocumentTabViewModel);
        SyncFromViewModel();
    }

    private void WireEditor()
    {
        Editor.TextChanged -= OnEditorTextChanged;
        Editor.TextArea.Caret.PositionChanged -= OnCaretPositionChanged;
        Editor.TextArea.TextEntered -= OnTextEntered;
        Editor.TextArea.TextEntering -= OnTextEntering;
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
        Editor.TextArea.Caret.PositionChanged += OnCaretPositionChanged;
        Editor.TextArea.TextEntered += OnTextEntered;
        Editor.TextArea.TextEntering += OnTextEntering;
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
        if (_syncingFromViewModel || _syncingFromEditor || sender is not DocumentTabViewModel document)
        {
            return;
        }

        if (e.PropertyName == nameof(DocumentTabViewModel.CurrentExecutionLine))
        {
            InvalidateEditorMarkers();
            if (document.CurrentExecutionLine is int currentExecutionLine)
            {
                Editor.ScrollTo(currentExecutionLine, 1);
            }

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

    public bool IsCompletionWindowOpen => _completionWindow is not null;

    public IReadOnlyList<string> VisibleCompletionItems =>
        _completionWindow?.CompletionList.CompletionData
            .Select(static item => item.Text)
            .Where(static item => !string.IsNullOrWhiteSpace(item))
            .ToArray()
        ?? [];

    public Task ShowCompletionForTestingAsync()
    {
        return ShowCompletionAsync(force: true);
    }

    private void RefreshFoldings()
    {
        if (_foldingManager is null || Editor.Document is null)
        {
            return;
        }

        _foldingStrategy.UpdateFoldings(_foldingManager, Editor.Document);
    }

    private void OnEditorTextChanged(object? sender, EventArgs e)
    {
        if (_syncingFromViewModel || DataContext is not DocumentTabViewModel document)
        {
            return;
        }

        _syncingFromEditor = true;
        try
        {
            UpdateDocumentCaretFromEditor(document);
            document.Text = Editor.Text;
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
        if (string.IsNullOrEmpty(e.Text))
        {
            return;
        }

        var trigger = e.Text[0];
        if (char.IsLetterOrDigit(trigger) || trigger is '-' or '$' or '.' or ':')
        {
            await ShowCompletionAsync().ConfigureAwait(false);
        }
    }

    private void OnTextEntering(object? sender, TextInputEventArgs e)
    {
        if (_completionWindow is null || string.IsNullOrEmpty(e.Text))
        {
            return;
        }

        if (!char.IsLetterOrDigit(e.Text[0]) && e.Text[0] is not '_' and not '-')
        {
            _completionWindow.CompletionList.RequestInsertion(e);
        }
    }

    private async void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && TryGetRegionHotkeyNumber(e.Key, out var hotkeyNumber))
        {
            e.Handled = true;
            await ExecuteRegionHotkeyAsync(hotkeyNumber).ConfigureAwait(false);
            return;
        }

        if (e.Key == Key.Space && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            await ShowCompletionAsync(force: true).ConfigureAwait(false);
        }
    }

    private async Task ShowCompletionAsync(bool force = false)
    {
        if (DataContext is not DocumentTabViewModel document)
        {
            return;
        }

        if (this.FindAncestorOfType<MainWindow>()?.DataContext is not MainWindowViewModel mainWindowViewModel)
        {
            return;
        }

        _completionRefresh?.Cancel();
        _completionRefresh?.Dispose();
        _completionRefresh = new CancellationTokenSource();

        IReadOnlyList<PowerShellAnalyzer.Application.Models.CompletionItem> completions;
        try
        {
            completions = await mainWindowViewModel.GetEditorCompletionsAsync(document, _completionRefresh.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!force && completions.Count == 0)
        {
            return;
        }

        _completionWindow?.Close();
        _completionWindow = new CompletionWindow(Editor.TextArea);
        var data = _completionWindow.CompletionList.CompletionData;
        foreach (var completion in completions.Take(24))
        {
            data.Add(new EditorCompletionData(completion));
        }

        if (data.Count == 0)
        {
            _completionWindow.Close();
            _completionWindow = null;
            return;
        }

        _completionWindow.Closed += (_, _) => _completionWindow = null;
        _completionWindow.Show();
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

            if (document.BreakpointLines.Contains(line.LineNumber))
            {
                ColorizeRange(line.Offset, line.EndOffset, static properties => properties.SetBackgroundBrush(BreakpointBrush));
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
                    drawingContext.DrawEllipse(BreakpointBrush, BreakpointPen, new Point(7, centerY), 4.5, 4.5);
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
