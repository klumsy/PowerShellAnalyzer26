using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    private static readonly IBrush WatchPinBackground = new SolidColorBrush(Color.Parse("#142A34"));
    private static readonly IBrush WatchPinAccent = new SolidColorBrush(Color.Parse("#4DC1B1"));
    private static readonly IBrush WatchPinText = new SolidColorBrush(Color.Parse("#CAEEE9"));
    private bool _editorWatchPinsQueued;

    private void WireEditorWatchPins()
    {
        var view = Editor.TextArea.TextView;
        view.VisualLinesChanged += (_, _) => QueueEditorWatchPins();
        view.ScrollOffsetChanged += (_, _) => InvalidateEditorWatchPins();
        view.SizeChanged += (_, _) => InvalidateEditorWatchPins();
        Editor.TextChanged += (_, _) => InvalidateEditorWatchPins();
    }

    private void InvalidateEditorWatchPins()
    {
        EditorWatchPinOverlay.Children.Clear();
        QueueEditorWatchPins();
    }

    private void QueueEditorWatchPins()
    {
        if (!_editorWatchPinsQueued && _dataTipOwner is not null)
        {
            _editorWatchPinsQueued = true;
            Dispatcher.UIThread.Post(() =>
            {
                _editorWatchPinsQueued = false;
                DrawEditorWatchPins();
            }, DispatcherPriority.Loaded);
        }
    }

    private void DrawEditorWatchPins()
    {
        EditorWatchPinOverlay.Children.Clear();
        var view = Editor.TextArea.TextView;
        if (!IsEffectivelyVisible || !view.VisualLinesValid || DataContext is not DocumentTabViewModel document ||
            _dataTipOwner?.GetEditorWatchPins(document) is not { Count: > 0 } pins)
        {
            return;
        }

        const double preferredBadgeHeight = 16;
        const double gap = 10;
        const double minimumWidth = 68;
        const double maximumWidth = 300;
        var source = Editor.Document;
        var pinsPerLine = pins.Where(tip => tip.StartOffset >= 0 && tip.EndOffset <= source.TextLength)
            .GroupBy(tip => source.GetLineByOffset(tip.StartOffset).LineNumber)
            .ToDictionary(group => group.Key, group => string.Join("  |  ", group.Select(FormatEditorWatchPin)));

        foreach (var line in view.VisualLines)
        {
            var sourceLine = line.FirstDocumentLine;
            if (sourceLine != line.LastDocumentLine || !pinsPerLine.TryGetValue(sourceLine.LineNumber, out var preview))
            {
                continue;
            }

            // Anchor beyond the last rendered character, never over source or folded text.
            var end = new TextViewPosition(source.GetLocation(sourceLine.EndOffset));
            var point = view.GetVisualPosition(end, VisualYPosition.TextMiddle) - view.ScrollOffset;
            var lineHeight = view.GetVisualPosition(end, VisualYPosition.LineBottom).Y -
                view.GetVisualPosition(end, VisualYPosition.LineTop).Y;
            var badgeHeight = Math.Min(preferredBadgeHeight, lineHeight);
            var width = Math.Min(maximumWidth, view.Bounds.Width - point.X - gap - 4);
            var top = point.Y - badgeHeight / 2;
            if (point.X < 0 || width < minimumWidth || badgeHeight < 14 || top < 0 || top + badgeHeight > view.Bounds.Height ||
                view.TranslatePoint(new Point(point.X + gap, top), EditorWatchPinOverlay) is not { } position)
            {
                continue;
            }

            var badge = new Border
            {
                Name = "EditorWatchPinBadge",
                Height = badgeHeight,
                MaxWidth = width,
                Background = WatchPinBackground,
                BorderBrush = WatchPinAccent,
                BorderThickness = new Thickness(2, 0, 0, 0),
                CornerRadius = new CornerRadius(2),
                Padding = new Thickness(5, 0),
                Child = new TextBlock
                {
                    Text = preview,
                    Foreground = WatchPinText,
                    FontFamily = Editor.FontFamily,
                    FontSize = 10.5,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Canvas.SetLeft(badge, position.X);
            Canvas.SetTop(badge, position.Y);
            EditorWatchPinOverlay.Children.Add(badge);
        }
    }

    private static string FormatEditorWatchPin(DebugDataTip tip)
    {
        var preview = tip.DisplayValue ?? $"<{tip.TypeName}>";
        if (preview.Length > 160)
        {
            preview = preview[..160] + "...";
        }

        preview = preview.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
        return $"{tip.Expression} = {preview}";
    }
}
