using System.Xml;
using Avalonia.Platform;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Highlighting.Xshd;

namespace PowerShellAnalyzer.App.Editor;

internal static class XmlSyntaxHighlighting
{
    private static readonly object Sync = new();
    private static IHighlightingDefinition? _definition;

    public static IHighlightingDefinition GetDefinition()
    {
        lock (Sync)
        {
            if (_definition is not null)
            {
                return _definition;
            }

            using var stream = AssetLoader.Open(new Uri("avares://PowerShellAnalyzer.App/Assets/Xml.xshd"));
            using var reader = XmlReader.Create(stream);
            var highlightingDefinition = HighlightingLoader.Load(reader, HighlightingManager.Instance);

            HighlightingManager.Instance.RegisterHighlighting(
                "XML",
                [".xml", ".config", ".xaml"],
                highlightingDefinition);

            _definition = highlightingDefinition;
            return highlightingDefinition;
        }
    }
}
