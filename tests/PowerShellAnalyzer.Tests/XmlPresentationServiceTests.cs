using System.Xml;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class XmlPresentationServiceTests
{
    private readonly XmlPresentationService _service = new();

    [Fact]
    public void FormatsXmlDocumentWithIndentation()
    {
        var document = new XmlDocument();
        document.LoadXml("<root><item id='1'>value</item></root>");

        var formatted = _service.Format(document);

        Assert.Contains("<root>", formatted, StringComparison.Ordinal);
        Assert.Contains("  <item", formatted, StringComparison.Ordinal);
        Assert.Contains(Environment.NewLine, formatted, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatsXmlStringWhenParseable()
    {
        var formatted = _service.Format("<root><item>value</item></root>");

        Assert.Contains("  <item>", formatted, StringComparison.Ordinal);
    }

    [Fact]
    public void ReturnsOriginalTextForNonXmlContent()
    {
        const string value = "not-xml";

        Assert.Equal(value, _service.Format(value));
    }

    [Fact]
    public void ReturnsOriginalTextForInvalidXml()
    {
        const string value = "<root><item></root>";

        Assert.Equal(value, _service.Format(value));
    }
}
