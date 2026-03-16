using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class CompletionSuggestionViewModel
{
    public CompletionSuggestionViewModel(CompletionItem item)
    {
        Item = item;
    }

    public CompletionItem Item { get; }

    public string CompletionText => Item.CompletionText;

    public string ListItemText => Item.ListItemText;

    public string ToolTip => Item.ToolTip;

    public int ReplacementIndex => Item.ReplacementIndex;

    public int ReplacementLength => Item.ReplacementLength;

    public string DisplayText => string.IsNullOrWhiteSpace(ListItemText) ? CompletionText : ListItemText;
}
