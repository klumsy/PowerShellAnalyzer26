using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public sealed class OwnedCapturedSourceEditor : TextEditor
{
    public static readonly StyledProperty<OwnedSourceExcerpt?> ExcerptProperty =
        AvaloniaProperty.Register<OwnedCapturedSourceEditor, OwnedSourceExcerpt?>(nameof(Excerpt));

    private static readonly IBrush ExecutionAccent = new SolidColorBrush(Color.Parse("#66D398"));
    private static readonly IBrush CallerAccent = new SolidColorBrush(Color.Parse("#86DBD0"));
    private static readonly IBrush ExecutionTint = new SolidColorBrush(Color.Parse("#172B25"));
    private static readonly IBrush CallerTint = new SolidColorBrush(Color.Parse("#162A30"));
    private static readonly IBrush LineNumberBrush = new SolidColorBrush(Color.Parse("#899DB5"));
    private static readonly Geometry ExecutionArrow = Geometry.Parse("M0,0 L5,3 L0,6 Z");
    private SourceLineNumbers _lineNumbers;
    private IPointer? _textSelectionPointer;
    private bool _revealPending;

    public OwnedCapturedSourceEditor()
    {
        IsReadOnly = true;
        Options.AcceptsTab = false;
        Options.EnableHyperlinks = Options.EnableEmailHyperlinks = false;
        Options.EnableRectangularSelection = false;
        Options.EnableTextDragDrop = false;
        SyntaxHighlighting = PowerShellSyntaxHighlighting.GetDefinition();
        AutomationProperties.SetName(TextArea, "Captured source for selected frame");
        _lineNumbers = new SourceLineNumbers(this);
        TextArea.LeftMargins.Add(_lineNumbers);
        TextArea.TextView.BackgroundRenderers.Add(new MarkedLineBackground(this));
        LayoutUpdated += (_, _) => RevealPendingLocation();
        TextArea.AddHandler(PointerPressedEvent, PreventUnanchoredWordDrag, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, OnTextSelectionPressed, RoutingStrategies.Bubble, handledEventsToo: true);
        TextArea.PointerCaptureLost += OnTextSelectionCaptureLost;

        // Retain the platform shortcut and routed command, but bypass its line-ending normalization.
        var bindings = TextArea.DefaultInputHandler.Editing.CommandBindings;
        if (bindings.FirstOrDefault(binding => binding.Command == ApplicationCommands.Copy) is { } copy)
        {
            bindings.Remove(copy);
        }
        bindings.Add(new RoutedCommandBinding(ApplicationCommands.Copy, CopySelection,
            (_, e) => e.CanExecute = Excerpt is not null && !TextArea.Selection.IsEmpty));
    }

    private void PreventUnanchoredWordDrag(object? sender, PointerPressedEventArgs e)
    {
        var view = TextArea.TextView;
        if (e.ClickCount == 1 && e.KeyModifiers.HasFlag(KeyModifiers.Control) &&
            e.GetCurrentPoint(view).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed &&
            new Rect(view.Bounds.Size).Contains(e.GetPosition(view)))
        {
            // AvaloniaEdit enters whole-word mode on Ctrl+press without building an anchor.
            // A double-click still selects whole words with an anchor in the current excerpt.
            e.Handled = true;
        }
    }

    protected override Type StyleKeyOverride => typeof(TextEditor);

    public OwnedSourceExcerpt? Excerpt
    {
        get => GetValue(ExcerptProperty);
        set => SetValue(ExcerptProperty, value);
    }

    internal RunToCursorPosition? GetCapturedCaretPosition()
    {
        if (Excerpt is not { IsHistorical: false } excerpt)
        {
            return null;
        }

        var location = Document.GetLocation(CaretOffset);
        var line = excerpt.FirstLine + location.Line - 1;
        return new(line, location.Column + ClippedPrefix(excerpt, line));
    }

    internal void RestoreCapturedCaret(RunToCursorPosition position)
    {
        if (Excerpt is not { IsHistorical: false } excerpt)
        {
            return;
        }

        var lineNumber = position.Line - excerpt.FirstLine + 1;
        if (lineNumber < 1 || lineNumber > Document.LineCount)
        {
            return;
        }

        var line = Document.GetLineByNumber(lineNumber);
        var withinLine = position.Column - ClippedPrefix(excerpt, position.Line) - 1;
        if ((uint)withinLine > (uint)line.Length)
        {
            return;
        }

        _revealPending = false;
        var offset = line.Offset + withinLine;
        CaretOffset = offset;
        TextArea.ClearSelection();
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(Excerpt, excerpt) && CaretOffset == offset)
            {
                TextArea.Caret.BringCaretToView();
            }
        }, DispatcherPriority.Loaded);
    }

    private static int ClippedPrefix(OwnedSourceExcerpt excerpt, int line) => line == excerpt.MarkedLine &&
        excerpt.MarkedColumn is { } original && excerpt.ExcerptColumn is { } shown ? original - shown : 0;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != ExcerptProperty)
        {
            return;
        }

        var excerpt = Excerpt;
        _revealPending = false;
        // AvaloniaEdit's gutter keeps drag anchors in the old document until pointer release.
        _lineNumbers.ReleaseGesture();
        TextArea.LeftMargins.Remove(_lineNumbers);

        // A new document retires the old selection, undo history and scroll offsets without moving keyboard focus.
        ReplaceDocument(excerpt?.Text ?? string.Empty);
        if (excerpt is not null)
        {
            var line = Document.GetLineByNumber(excerpt.MarkedLine - excerpt.FirstLine + 1);
            TextArea.Caret.Offset = line.Offset + (excerpt.ExcerptColumn ?? 1) - 1;
        }
        AutomationProperties.SetHelpText(TextArea, excerpt is null ? "No captured source." :
            $"Read-only {(excerpt.IsFullSource ? "full captured source" : "excerpt")}. " +
            $"{(excerpt.IsError ? "Recorded error" : excerpt.IsHistorical ? "Recorded stop" : excerpt.IsExecution ? "Execution" : "Inspected caller")} at line {excerpt.MarkedLine}" +
            (excerpt.MarkedColumn is { } column ? $", column {column}." : "."));
        _lineNumbers = new SourceLineNumbers(this)
        {
            MinWidthInDigits = excerpt is null ? 2 :
                Math.Max(2, ((long)excerpt.FirstLine + Document.LineCount - 1).ToString(CultureInfo.CurrentCulture).Length)
        };
        TextArea.LeftMargins.Add(_lineNumbers);
        TextArea.TextView.InvalidateLayer(KnownLayer.Background);
        RevealMarkedLocation();
    }

    internal void RevealMarkedLocation(bool moveCaret = false)
    {
        if (Excerpt is not { } excerpt)
        {
            return;
        }
        if (moveCaret)
        {
            var line = Document.GetLineByNumber(excerpt.MarkedLine - excerpt.FirstLine + 1);
            TextArea.Caret.Offset = line.Offset + (excerpt.ExcerptColumn ?? 1) - 1;
            TextArea.ClearSelection();
        }
        if (!_revealPending)
        {
            _revealPending = true;
            Dispatcher.UIThread.Post(RevealPendingLocation, DispatcherPriority.Loaded);
        }
    }

    private void RevealPendingLocation()
    {
        var view = TextArea.TextView;
        if (!_revealPending || Excerpt is not { } excerpt || !IsEffectivelyVisible ||
            !view.VisualLinesValid || view.Bounds.Width <= 0 || view.Bounds.Height <= 0)
        {
            return;
        }

        _revealPending = false;
        var position = view.GetVisualPosition(new TextViewPosition(excerpt.MarkedLine - excerpt.FirstLine + 1,
            excerpt.ExcerptColumn ?? 1), VisualYPosition.TextMiddle);
        var left = Math.Max(0, position.X - 6);
        var top = Math.Max(0, position.Y - view.DefaultLineHeight / 2);
        // Reveal the actual text bounds in the inner editor rather than the outer ScrollViewer's stale extent.
        view.MakeVisible(new Rect(left, top, view.Bounds.Width * 0.7, view.DefaultLineHeight));
    }

    private void OnTextSelectionPressed(object? sender, PointerPressedEventArgs e)
    {
        // Observe capture after AvaloniaEdit handles the press in the TextArea.
        if (ReferenceEquals(e.Pointer.Captured, TextArea))
        {
            _textSelectionPointer = e.Pointer;
        }
    }

    private void OnTextSelectionCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (ReferenceEquals(_textSelectionPointer, e.Pointer))
        {
            _textSelectionPointer = null;
        }
    }

    private void ReplaceDocument(string text)
    {
        // Detaching the mouse handler resets its old-document drag mode before a scroll or pointer event can extend it.
        var input = TextArea.DefaultInputHandler;
        var mouseSelection = input.MouseSelection;
        var removed = input.NestedInputHandlers.Remove(mouseSelection);
        try
        {
            var pointer = _textSelectionPointer;
            _textSelectionPointer = null;
            if (pointer is not null && ReferenceEquals(pointer.Captured, TextArea))
            {
                pointer.Capture(null);
            }
            Document = new TextDocument(text);
        }
        finally
        {
            if (removed)
            {
                input.NestedInputHandlers.Add(mouseSelection);
            }
        }
    }

    private async void CopySelection(object? sender, ExecutedRoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(TextArea.Selection.GetText());
        }
    }

    // Reuse AvaloniaEdit's line selection and measurement; the excerpt's first document line is not source line 1.
    private sealed class SourceLineNumbers(OwnedCapturedSourceEditor editor) : LineNumberMargin
    {
        private IPointer? _selectionPointer;

        public void ReleaseGesture()
        {
            var pointer = _selectionPointer;
            _selectionPointer = null;
            if (pointer?.Captured == this)
            {
                pointer.Capture(null);
            }
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            if (_selectionPointer is not null && _selectionPointer != e.Pointer)
            {
                return;
            }
            base.OnPointerPressed(e);
            if (e.Pointer.Captured == this)
            {
                _selectionPointer = e.Pointer;
            }
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            if (_selectionPointer == e.Pointer && e.Pointer.Captured == this)
            {
                base.OnPointerMoved(e);
            }
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            if (_selectionPointer == e.Pointer && e.Pointer.Captured == this)
            {
                _selectionPointer = null;
                base.OnPointerReleased(e);
            }
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            if (_selectionPointer == e.Pointer)
            {
                _selectionPointer = null;
            }
            base.OnPointerCaptureLost(e);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var measured = base.MeasureOverride(availableSize);
            return measured.WithWidth(measured.Width + 15);
        }

        public override void Render(DrawingContext drawingContext)
        {
            if (editor.Excerpt is not { } excerpt || TextView is not { VisualLinesValid: true } view)
            {
                return;
            }

            using var clip = drawingContext.PushClip(new Rect(Bounds.Size));
            drawingContext.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));
            foreach (var line in view.VisualLines)
            {
                var number = (long)excerpt.FirstLine + line.FirstDocumentLine.LineNumber - 1;
                var marked = number == excerpt.MarkedLine;
                var accent = excerpt.IsExecution ? ExecutionAccent : CallerAccent;
                var y = line.GetTextLineVisualYPosition(line.TextLines[0], VisualYPosition.TextTop) - view.VerticalOffset;
                if (marked)
                {
                    var center = line.VisualTop - view.VerticalOffset + line.Height / 2;
                    if (excerpt.IsExecution)
                    {
                        using var translate = drawingContext.PushTransform(Matrix.CreateTranslation(3, center - 3));
                        drawingContext.DrawGeometry(accent, null, ExecutionArrow);
                    }
                    else
                    {
                        drawingContext.DrawRectangle(accent, null, new Rect(4, center - 3, 2, 6));
                    }
                }

                var culture = CultureInfo.CurrentCulture;
                var label = new FormattedText(number.ToString(culture), culture, FlowDirection.LeftToRight,
                    Typeface, EmSize, marked ? accent : LineNumberBrush);
                drawingContext.DrawText(label, new Point(Bounds.Width - label.Width - 6, y));
            }
        }
    }

    private sealed class MarkedLineBackground(OwnedCapturedSourceEditor editor) : IBackgroundRenderer
    {
        public KnownLayer Layer => KnownLayer.Background;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (editor.Excerpt is not { } excerpt || !textView.VisualLinesValid ||
                textView.GetVisualLine(excerpt.MarkedLine - excerpt.FirstLine + 1) is not { } line)
            {
                return;
            }

            using var clip = drawingContext.PushClip(new Rect(textView.Bounds.Size));
            var bounds = new Rect(0, line.VisualTop - textView.VerticalOffset, textView.Bounds.Width, line.Height);
            drawingContext.DrawRectangle(excerpt.IsExecution ? ExecutionTint : CallerTint, null, bounds);
            if (excerpt.ExcerptColumn is { } column)
            {
                var location = textView.GetVisualPosition(new TextViewPosition(line.FirstDocumentLine.LineNumber, column),
                    VisualYPosition.LineTop);
                var x = location.X - textView.HorizontalOffset;
                if (x >= 0 && x < bounds.Width)
                {
                    drawingContext.DrawRectangle(excerpt.IsExecution ? ExecutionAccent : CallerAccent, null,
                        new Rect(Math.Max(0, x - 2), bounds.Y, 2, bounds.Height));
                }
            }
        }
    }
}
