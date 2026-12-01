using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class CompletionSuggestionViewModel
{
    private static readonly CandidateStyle FallbackStyle = new("Completion", "M8,1 L15,8 8,15 1,8 Z");
    private static readonly CandidateStyle SplatStyle = new("Splat",
        "F0 M8,1 A7,7 0 1 0 8,15 H11 V13 H8 A5,5 0 1 1 13,8 V9.5 A1,1 0 0 1 11,9.5 V5 H9.5 V5.7 " +
        "A3,3 0 1 0 9.6,10.4 A2.7,2.7 0 0 0 15,9.4 V8 A7,7 0 0 0 8,1 Z M7.5,6.5 A1.5,1.5 0 1 1 7.5,9.5 A1.5,1.5 0 0 1 7.5,6.5 Z");
    private static readonly IReadOnlyDictionary<CompletionKind, CandidateStyle> KindStyles =
        new Dictionary<CompletionKind, CandidateStyle>
        {
            [CompletionKind.Text] = new("Text", "M2,3 H14 V5 H9 V14 H7 V5 H2 Z"),
            [CompletionKind.History] = new("History", "F0 M8,1 A7,7 0 1 1 7.99,1 Z M8,3 A5,5 0 1 0 8.01,3 Z M7,4 H9 V7 L12,9 11,11 7,8 Z"),
            [CompletionKind.Command] = new("Command", "M2,3 L8,8 2,13 1,11 5,8 1,5 Z M8,11 H15 V13 H8 Z"),
            [CompletionKind.ProviderItem] = new("Provider item", "F0 M3,1 H9 L13,5 V15 H3 Z M5,3 V13 H11 V6 H8 V3 Z"),
            [CompletionKind.ProviderContainer] = new("Provider container", "M1,3 H7 L9,5 H15 V13 H1 Z"),
            [CompletionKind.Property] = new("Property", "F0 M8,1 L15,8 8,15 1,8 Z M8,4 L4,8 8,12 12,8 Z"),
            [CompletionKind.Method] = new("Method", "M6,2 L1,8 6,14 8,13 4,8 8,3 Z M10,2 L15,8 10,14 8,13 12,8 8,3 Z"),
            [CompletionKind.Event] = new("Event", "M8,1 H14 L10,6 H14 L5,15 7,9 H2 Z"),
            [CompletionKind.ParameterName] = new("Parameter name", "M2,7 H14 V9 H2 Z"),
            [CompletionKind.ParameterValue] = new("Parameter value", "M2,4 H14 V6 H2 Z M2,10 H14 V12 H2 Z"),
            [CompletionKind.Variable] = new("Variable", "M7,1 H9 V3 H12 V5 H5 V7 H12 V13 H9 V15 H7 V13 H4 V11 H10 V9 H3 V3 H7 Z"),
            [CompletionKind.Namespace] = new("Namespace", "M2,2 H7 V7 H2 Z M9,2 H14 V7 H9 Z M2,9 H7 V14 H2 Z M9,9 H14 V14 H9 Z"),
            [CompletionKind.Type] = new("Type", "M8,1 L14,4 8,7 2,4 Z M1,6 L7,9 V15 L1,12 Z M15,6 L9,9 V15 L15,12 Z"),
            [CompletionKind.Keyword] = new("Keyword", "M5,2 H7 L6,6 H10 L11,2 H13 L12,6 H15 V8 H11 L10,11 H13 V13 H10 L9,15 H7 L8,13 H4 L3,15 H1 L2,13 H0 V11 H3 L4,8 H1 V6 H4 Z M6,8 L5,11 H8 L9,8 Z"),
            [CompletionKind.DynamicKeyword] = new("Dynamic keyword", "M8,1 L9,6 14,4 11,8 15,10 10,10 11,15 8,11 5,15 6,10 1,10 5,8 2,4 7,6 Z")
        };

    private readonly CandidateStyle _style;

    public CompletionSuggestionViewModel(CompletionItem item)
    {
        Item = item;
        var splat = item.Kind == CompletionKind.Variable && item.CompletionText.StartsWith('@');
        _style = splat ? SplatStyle : KindStyles.GetValueOrDefault(item.Kind, FallbackStyle);
        DisplayText = splat || string.IsNullOrWhiteSpace(ListItemText) ? CompletionText : ListItemText;
        DetailsText = string.IsNullOrWhiteSpace(item.ToolTip) ? item.CompletionText : item.ToolTip.Trim();
        if (item.Kind == CompletionKind.ParameterValue && ShowEdgeWhitespace(ListItemText) is { } visible)
        {
            DisplayText = visible;
            var whitespace = visible.Contains('\u2409')
                ? "Edge whitespace: \u2420 space, \u2409 tab"
                : "Edge whitespace: \u2420 space";
            DetailsText = item.ToolTip == ListItemText || string.IsNullOrWhiteSpace(item.ToolTip)
                ? $"{visible}\n{whitespace}"
                : $"{visible}\n{whitespace}\n{DetailsText}";
        }
    }

    public CompletionItem Item { get; }

    public string CompletionText => Item.CompletionText;

    public string ListItemText => Item.ListItemText;

    public int ReplacementIndex => Item.ReplacementIndex;

    public int ReplacementLength => Item.ReplacementLength;

    public string DisplayText { get; }

    public string KindName => _style.Name;

    public string KindIconPath => _style.Path;

    public string DetailsText { get; }

    private static string? ShowEdgeWhitespace(string label)
    {
        var afterLeading = label.AsSpan().TrimStart(" \t");
        var first = label.Length - afterLeading.Length;
        var last = first + afterLeading.TrimEnd(" \t").Length;
        if (first == 0 && last == label.Length)
        {
            return null;
        }

        var visible = label.ToCharArray();
        for (var i = 0; i < visible.Length; i++)
        {
            if (i < first || i >= last)
            {
                visible[i] = visible[i] == ' ' ? '\u2420' : '\u2409';
            }
        }
        return new string(visible);
    }

    private sealed record CandidateStyle(string Name, string Path);
}
