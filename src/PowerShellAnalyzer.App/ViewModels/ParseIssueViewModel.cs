namespace PowerShellAnalyzer.App.ViewModels;

public sealed class ParseIssueViewModel
{
    public ParseIssueViewModel(string message, int line, int column, string extentText)
    {
        Message = message;
        Line = line;
        Column = column;
        ExtentText = extentText;
    }

    public string Message { get; }

    public int Line { get; }

    public int Column { get; }

    public string ExtentText { get; }

    public int SpanLength => Math.Max(1, string.IsNullOrWhiteSpace(ExtentText) ? 1 : ExtentText.Length);

    public int EndColumn => Column + SpanLength;

    public string DisplayText => $"Ln {Line}, Col {Column}: {Message}";

    public string InlineSummary => $"Ln {Line}, Col {Column}: {Message}";
}
