namespace PowerShellAnalyzer.Application.Abstractions;

using PowerShellAnalyzer.Application.Models;

public interface IHtmlPresentationService
{
    string BuildDocument(string title, string content, bool contentIsHtml);

    Uri BuildDocumentUri(string title, string content, bool contentIsHtml);

    HtmlRenderDocument BuildRenderDocument(string title, string content, bool contentIsHtml);

    bool LooksLikeHtml(string text);
}
