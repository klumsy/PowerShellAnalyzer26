using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    private IReadOnlyList<HtmlBlockViewModel>? _resultsHtmlBlocks;

    internal ResultsHtmlReport? ActiveResultsHtml { get; private set; }
    public bool HasResultsHtml => ActiveResultsHtml is not null;
    public string HtmlCaptureCaption => ActiveResultsHtml is { } report ? $"Results report  /  {report.Coverage}" : "Pipeline HTML";

    internal void ShowResultsHtml(ResultsHtmlReport report, IReadOnlyList<HtmlBlockViewModel> blocks)
    {
        ActiveResultsHtml = report;
        _resultsHtmlBlocks = blocks;
        NotifyReport();
    }

    internal void CloseResultsHtml()
    {
        if (!HasResultsHtml) return;
        ActiveResultsHtml = null;
        _resultsHtmlBlocks = null;
        NotifyReport();
    }

    private void NotifyReport()
    {
        OnPropertyChanged(nameof(HasResultsHtml));
        OnPropertyChanged(nameof(HtmlCaptureCaption));
        NotifyHtmlDocument();
    }
}
