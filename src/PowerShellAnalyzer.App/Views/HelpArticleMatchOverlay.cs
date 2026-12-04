using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace PowerShellAnalyzer.App.Views;

public sealed class HelpArticleMatchOverlay : Control
{
    private static readonly IBrush Fill = new SolidColorBrush(Color.Parse("#36F1BC60"));
    private static readonly Pen Outline = new(new SolidColorBrush(Color.Parse("#C9F1BC60")), 1);
    internal TextBlock? Target { get; private set; }
    internal int Start { get; private set; }
    internal int Length { get; private set; }

    internal void SetMatch(TextBlock? target, int start = 0, int length = 0)
    {
        Target = target;
        Start = start;
        Length = length;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (Target is not { IsEffectivelyVisible: true } text ||
            text.FindAncestorOfType<ScrollContentPresenter>() is not { } viewport ||
            viewport.TranslatePoint(default, this) is not { } clip ||
            text.TranslatePoint(new(text.Padding.Left, text.Padding.Top), this) is not { } origin)
            return;

        using var bounds = context.PushClip(new Rect(clip, viewport.Bounds.Size));
        foreach (var rect in text.TextLayout.HitTestTextRange(Start, Length))
        {
            if (rect.Width > 0 && rect.Height > 0)
                context.DrawRectangle(Fill, Outline, new Rect(rect.X + origin.X, rect.Y + origin.Y, rect.Width, rect.Height), 2, 2);
        }
    }
}
