namespace PowerShellAnalyzer.Application.Models;

public sealed record CompletionItem(
    string CompletionText,
    string ListItemText,
    string ToolTip,
    int ReplacementIndex = -1,
    int ReplacementLength = -1);

public sealed record CommandTextEditResult(string Text, int CaretIndex);
