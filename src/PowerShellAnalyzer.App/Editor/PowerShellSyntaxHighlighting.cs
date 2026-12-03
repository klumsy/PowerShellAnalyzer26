using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Xml;
using System.Xml.Linq;
using Avalonia.Platform;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Highlighting.Xshd;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Editor;

internal static class PowerShellSyntaxHighlighting
{
    private static readonly object Sync = new();
    private static IHighlightingDefinition? _definition;
    private static readonly ConditionalWeakTable<ImmutableDictionary<EditorSyntaxElement, string>, IHighlightingDefinition> Custom = new();
    private static readonly Uri DefinitionUri = new("avares://PowerShellAnalyzer.App/Assets/PowerShell.xshd");

    public static IHighlightingDefinition GetDefinition()
    {
        lock (Sync)
        {
            if (_definition is not null)
            {
                return _definition;
            }

            using var stream = AssetLoader.Open(DefinitionUri);
            using var reader = XmlReader.Create(stream);
            var highlightingDefinition = HighlightingLoader.Load(reader, HighlightingManager.Instance);

            HighlightingManager.Instance.RegisterHighlighting(
                "PowerShell",
                [".ps1", ".psm1", ".psd1"],
                highlightingDefinition);

            _definition = highlightingDefinition;
            return highlightingDefinition;
        }
    }

    public static IHighlightingDefinition GetDefinition(EditorAppearance appearance) => appearance.SyntaxColors.IsEmpty
        ? GetDefinition() : Custom.GetValue(appearance.SyntaxColors, BuildCustomizedDefinition);

    private static IHighlightingDefinition BuildCustomizedDefinition(ImmutableDictionary<EditorSyntaxElement, string> colors)
    {
        // Only foregrounds change; the grammar and all token rules remain identical.
        using var stream = AssetLoader.Open(DefinitionUri);
        var definition = XElement.Load(stream, LoadOptions.PreserveWhitespace);
        foreach (var color in definition.Elements(definition.Name.Namespace + "Color"))
        {
            if (Enum.TryParse<EditorSyntaxElement>((string?)color.Attribute("name"), out var element) &&
                colors.TryGetValue(element, out var foreground))
                color.SetAttributeValue("foreground", foreground);
        }
        // Parse the adapted grammar through the same XML reader path as the default.
        using var text = new StringReader(definition.ToString(SaveOptions.DisableFormatting));
        using var reader = XmlReader.Create(text);
        return HighlightingLoader.Load(reader, HighlightingManager.Instance);
    }
}
