using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;
using AvaloniaEdit.Document;
using AvaloniaEdit.Highlighting;

namespace PowerShellAnalyzer.App.Editor;

// The TextBox still owns editing, scrolling and hit testing. Only its text layout changes.
public sealed class CommandSyntaxPresenter : TextPresenter
{
    internal const int HighlightLimit = 4096;
    private (string Text, ColorSpan[] Spans)? _highlight;

    protected override TextLayout CreateTextLayout()
    {
        if (Text is not { Length: > 0 and <= HighlightLimit } text ||
            !string.IsNullOrEmpty(PreeditText) || SelectionStart != SelectionEnd || PasswordChar != default ||
            TextWrapping != TextWrapping.NoWrap || TextAlignment != TextAlignment.Left)
            return base.CreateTextLayout();

        if (_highlight is not { } highlight || highlight.Text != text)
        {
            highlight = (text, ReadColors(text));
            _highlight = highlight;
        }

        if (highlight.Spans.Length == 0) return base.CreateTextLayout();

        // Keep the same font metrics in plain and colored layouts.
        var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
        var styles = highlight.Spans.Select(span => new ValueSpan<TextRunProperties>(span.Start, span.Length,
            new GenericTextRunProperties(typeface, FontSize, foregroundBrush: span.Brush, fontFeatures: FontFeatures))).ToArray();
        return new TextLayout(text, typeface, FontSize, Foreground, TextAlignment, TextWrapping,
            flowDirection: FlowDirection, lineHeight: LineHeight, letterSpacing: LetterSpacing,
            fontFeatures: FontFeatures, textStyleOverrides: styles);
    }

    private static ColorSpan[] ReadColors(string text)
    {
        var document = new TextDocument(text);
        var engine = new HighlightingEngine(PowerShellSyntaxHighlighting.GetDefinition().MainRuleSet);
        var brushes = new IBrush?[text.Length];
        for (var number = 1; number <= document.LineCount; number++)
        {
            // The grammar returns outer spans first, then their more specific interpolated children.
            var line = engine.HighlightLine(document, document.GetLineByNumber(number));
            foreach (var section in line.Sections)
                if (section.Color.Foreground?.GetBrush(null) is { } brush)
                    brushes.AsSpan(section.Offset, section.Length).Fill(brush);
        }

        var spans = new List<ColorSpan>();
        for (var start = 0; start < brushes.Length;)
        {
            var brush = brushes[start];
            var end = start + 1;
            while (end < brushes.Length && Equals(brush, brushes[end])) end++;
            if (brush is not null) spans.Add(new(start, end - start, brush));
            start = end;
        }
        return [.. spans];
    }

    private readonly record struct ColorSpan(int Start, int Length, IBrush Brush);
}
