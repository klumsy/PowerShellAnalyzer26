using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    private MainWindowViewModel? _dataTipOwner;

    internal string? GetQuickWatchExpression()
    {
        if (!string.IsNullOrWhiteSpace(Editor.SelectedText))
        {
            return Editor.SelectedText;
        }

        if (DataContext is not DocumentTabViewModel document ||
            _dataTipOwner?.GetDebuggerDataTips(document) is not { } snapshot)
        {
            return null;
        }

        var caret = Editor.CaretOffset;
        return (snapshot.FindAtOffset(caret) ??
            snapshot.Tips.FirstOrDefault(tip => tip.EndOffset == caret))?.Expression;
    }

    private void WireDataTips()
    {
        var textView = Editor.TextArea.TextView;
        ToolTip.SetShouldUseOverlayLayer(textView, true);
        textView.PointerHover += OnEditorHover;
        textView.PointerMoved += (_, _) => DismissDataTip();
        textView.PointerExited += (_, _) => DismissDataTip();
        textView.PointerPressed += (_, _) => DismissDataTip();
        textView.ScrollOffsetChanged += (_, _) => DismissDataTip();
        textView.VisualLinesChanged += (_, _) =>
        {
            if (_diagnosticHoverLine?.IsDisposed == true)
            {
                DismissDataTip();
            }
        };
        Editor.DocumentChanged += (_, _) => DismissDataTip();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _dataTipOwner = this.FindAncestorOfType<MainWindow>()?.DataContext as MainWindowViewModel;
        if (_dataTipOwner is not null)
        {
            _dataTipOwner.DebuggerDataTipsInvalidated += OnDataTipsInvalidated;
            InvalidateEditorWatchPins();
        }
    }

    private void DetachDataTips()
    {
        DismissDataTip();
        EditorWatchPinOverlay.Children.Clear();
        if (_dataTipOwner is not null)
        {
            _dataTipOwner.DebuggerDataTipsInvalidated -= OnDataTipsInvalidated;
            _dataTipOwner = null;
        }
    }

    private void OnDataTipsInvalidated(object? sender, EventArgs e)
    {
        DismissDataTip();
        InvalidateEditorWatchPins();
    }

    private void OnEditorHover(object? sender, PointerEventArgs e)
    {
        if (!ToolTip.GetServiceEnabled(Editor.TextArea.TextView))
        {
            return;
        }
        if (!TryShowDiagnosticHover(e) && !TryShowDataTip(e))
        {
            _ = ShowCommandHoverAsync(e);
        }
    }

    private bool TryShowDataTip(PointerEventArgs e)
    {
        if (_completionWindow is not null || HasSignatureHelp || DataContext is not DocumentTabViewModel document ||
            _dataTipOwner?.GetDebuggerDataTips(document) is not { } snapshot || Editor.Document is not { } text)
        {
            return false;
        }

        var textView = Editor.TextArea.TextView;
        var pointer = e.GetCurrentPoint(textView);
        if (pointer.Properties.IsLeftButtonPressed || pointer.Properties.IsRightButtonPressed ||
            !textView.VisualLinesValid || !new Rect(textView.Bounds.Size).Contains(pointer.Position) ||
            textView.GetPositionFloor(pointer.Position + textView.ScrollOffset) is not { } position ||
            snapshot.FindAtOffset(text.GetOffset(position.Location)) is not { } tip)
        {
            return false;
        }

        var value = tip.DisplayValue;
        if (value is { Length: > 200 })
        {
            value = value[..200] + "...";
        }

        if (tip.TypeName == "System.String" && value is not null)
        {
            value = $"\"{value}\"";
        }

        ShowEditorHoverTip("DebuggerDataTipText",
            value is null ? $"{tip.Expression}  [{tip.TypeName}]" : $"{tip.Expression}  [{tip.TypeName}] = {value}");
        return true;
    }

    private void ShowEditorHoverTip(string name, string text)
    {
        var textView = Editor.TextArea.TextView;
        if (!ToolTip.GetServiceEnabled(textView))
        {
            return;
        }
        ToolTip.SetTip(textView, new TextBlock
        {
            Name = name,
            Text = text,
            MaxWidth = 440,
            MaxLines = 4,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        ToolTip.SetIsOpen(textView, true);
    }

    private void DismissDataTip()
    {
        // The text view has one tooltip slot shared by editor hovers.
        _diagnosticHoverLine = null;
        CancelCommandHover();
        var textView = Editor.TextArea.TextView;
        if (ToolTip.GetTip(textView) is not null)
        {
            ToolTip.SetIsOpen(textView, false);
            ToolTip.SetTip(textView, null);
        }
    }
}
