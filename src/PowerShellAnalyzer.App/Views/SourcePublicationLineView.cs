using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using PowerShellAnalyzer.App.Editor;

namespace PowerShellAnalyzer.App.Views;

public sealed class SourcePublicationLineView : TextBlock
{
    private static readonly IBrush[] Ink = SourcePublisher.Palette
        .Select(entry => new SolidColorBrush(Color.Parse("#" + entry.Hex))).ToArray();

    public SourcePublicationLineView() => DataContextChanged += (_, _) =>
    {
        Inlines!.Clear();
        if (DataContext is not SourcePublicationLine line) return;
        foreach (var part in line.Runs)
        {
            Inlines.Add(new Run(part.Text)
            {
                Foreground = Ink[part.Style],
                FontWeight = SourcePublisher.Palette[part.Style].Bold ? FontWeight.Bold : FontWeight.Normal
            });
        }
    };
}
