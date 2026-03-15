namespace PowerShellAnalyzer.Application.Abstractions;

using PowerShellAnalyzer.Application.Models;

public interface IHtmlPresentationService
{
    string BuildDocument(string title, string content, HtmlContentKind contentKind);

    Uri BuildDocumentUri(string title, string content, HtmlContentKind contentKind);

    HtmlRenderDocument BuildRenderDocument(string title, string content, HtmlContentKind contentKind);

    bool LooksLikeHtml(string text);

    bool LooksLikeHtmlDocument(string text);
}
