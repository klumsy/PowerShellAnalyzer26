using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Tests;

public sealed class HtmlPresentationServiceTests
{
    private readonly HtmlPresentationService _service = new();

    [Fact]
    public void DetectsHtmlFragments()
    {
        Assert.True(_service.LooksLikeHtml("<table><tr><td>42</td></tr></table>"));
        Assert.False(_service.LooksLikeHtml("Get-Process | Select-Object Name"));
    }

    [Fact]
    public void WrapsPlainTextInPreformattedDocument()
    {
        var document = _service.BuildDocument("Help", "Line 1\nLine 2", HtmlContentKind.PlainText);

        Assert.Contains("<pre>Line 1", document, StringComparison.Ordinal);
        Assert.Contains("Line 2</pre>", document, StringComparison.Ordinal);
        Assert.Contains("<title>Help</title>", document, StringComparison.Ordinal);
    }

    [Fact]
    public void PreservesHtmlMarkupWhenRequested()
    {
        var document = _service.BuildDocument("HTML", "<table><tr><td>42</td></tr></table>", HtmlContentKind.Fragment);

        Assert.Contains("<table><tr><td>42</td></tr></table>", document, StringComparison.Ordinal);
    }

    [Fact]
    public void PreservesFullHtmlDocumentsWithoutWrapping()
    {
        const string html = "<!DOCTYPE html><html><body><p>Hello</p></body></html>";

        var document = _service.BuildDocument("HTML", html, HtmlContentKind.FullDocument);

        Assert.Equal(html, document);
    }

    [Fact]
    public void ProducesDataUri()
    {
        var uri = _service.BuildDocumentUri("HTML", "<p>Hello</p>", HtmlContentKind.Fragment);

        Assert.StartsWith("data:text/html", uri.OriginalString, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildsStructuredRenderDocumentForPlainText()
    {
        var document = _service.BuildRenderDocument("Plain", "Line 1\nLine 2", HtmlContentKind.PlainText);

        var block = Assert.IsType<HtmlPreformattedBlock>(Assert.Single(document.Blocks));
        Assert.Contains("Line 1", block.Text, StringComparison.Ordinal);
        Assert.Contains("Line 2", block.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildsStructuredRenderDocumentForHtmlFragments()
    {
        var document = _service.BuildRenderDocument(
            "HTML",
            """
            <h2>Heading</h2>
            <p>Paragraph text</p>
            <ul><li>One</li><li>Two</li></ul>
            <table><tr><th>Name</th><th>Count</th></tr><tr><td>alpha</td><td>3</td></tr></table>
            """,
            HtmlContentKind.Fragment);

        Assert.Contains(document.Blocks, static block => block is HtmlHeadingBlock heading && heading.Text == "Heading");
        Assert.Contains(document.Blocks, static block => block is HtmlParagraphBlock paragraph && paragraph.Text == "Paragraph text");
        Assert.Contains(document.Blocks, static block => block is HtmlListBlock list && list.Items.SequenceEqual(["One", "Two"]));
        Assert.Contains(document.Blocks, static block => block is HtmlTableBlock table &&
            table.Headers.SequenceEqual(["Name", "Count"]) &&
            table.Rows.Count == 1 &&
            table.Rows[0].SequenceEqual(["alpha", "3"]));
    }

    [Fact]
    public void DetectsFullHtmlDocuments()
    {
        Assert.True(_service.LooksLikeHtmlDocument("<!DOCTYPE html><html><body></body></html>"));
        Assert.True(_service.LooksLikeHtmlDocument("<html><body></body></html>"));
        Assert.False(_service.LooksLikeHtmlDocument("<table><tr><td>42</td></tr></table>"));
    }
}
