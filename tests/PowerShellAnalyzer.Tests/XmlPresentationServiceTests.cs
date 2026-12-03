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

        Assert.True(formatted.IsWellFormed);
        Assert.Contains("<root>", formatted.Text, StringComparison.Ordinal);
        Assert.Contains("  <item", formatted.Text, StringComparison.Ordinal);
        Assert.Contains(Environment.NewLine, formatted.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatsXmlStringWhenParseable()
    {
        var formatted = _service.Format("<root><item>value</item></root>");

        Assert.True(formatted.IsWellFormed);
        Assert.Contains("  <item>", formatted.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""<?xml version="1.0" encoding="utf-8" standalone="yes"?>""")]
    [InlineData("""<?xml version="1.0" encoding="us-ascii"?>""")]
    [InlineData("""<?xml version="1.0"?>""")]
    public void FormattingPreservesTheDeclaredEncodingRatherThanDeclaringTheStringWritersEncoding(string declaration)
    {
        var formatted = _service.Format(declaration + "<root><item>value</item></root>");

        Assert.True(formatted.IsWellFormed);
        Assert.StartsWith(declaration + Environment.NewLine + "<root>", formatted.Text, StringComparison.Ordinal);
        Assert.Equal(2, formatted.Elements.Count);
        Assert.Equal(2, formatted.Elements[0].Line);
    }

    [Fact]
    public void ReturnsOriginalTextForNonXmlContent()
    {
        const string value = "not-xml";

        var formatted = _service.Format(value);
        Assert.False(formatted.IsWellFormed);
        Assert.Equal(value, formatted.Text);
    }

    [Fact]
    public void ReturnsOriginalTextForInvalidXml()
    {
        const string value = "<root><item></root>";

        var formatted = _service.Format(value);
        Assert.False(formatted.IsWellFormed);
        Assert.Equal(value, formatted.Text);
        Assert.NotNull(formatted.ErrorMessage);
    }
}
