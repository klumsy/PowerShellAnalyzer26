namespace PowerShellAnalyzer.App.ViewModels;

public sealed class CompletionSuggestionViewModel
{
    public CompletionSuggestionViewModel(string completionText, string listItemText, string toolTip)
    {
        CompletionText = completionText;
        ListItemText = listItemText;
        ToolTip = toolTip;
    }

    public string CompletionText { get; }

    public string ListItemText { get; }

    public string ToolTip { get; }

    public string DisplayText => string.IsNullOrWhiteSpace(ListItemText) ? CompletionText : ListItemText;
}
