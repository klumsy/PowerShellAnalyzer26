using System.Text;
using System.Xml;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class XmlCaptureExportTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private readonly XmlPresentationService _presentation = new();

    [Fact]
    public void DocumentExportUsesTheEncodingItDeclares()
    {
        var preview = _presentation.Format("""<?xml version="1.0" encoding="iso-8859-1" standalone="yes"?><survey><!-- retained --><site>Qu&#233;bec</site></survey>""");
        var text = XmlCaptureExport.PrepareDocument(preview, Token);
        Assert.Contains("iso-8859-1", preview.Text);
        Assert.Contains("encoding=\"utf-8\"", text);
        Assert.Contains("standalone=\"yes\"", text);
        Assert.Contains("<!-- retained -->", text);
        using var bytes = new MemoryStream(Encoding.UTF8.GetBytes(text));
        var document = new XmlDocument();
        document.Load(bytes);
        Assert.Equal("Qu\u00e9bec", document.DocumentElement!.InnerText);
    }

    [Fact]
    public void ExtractsTheExactOccurrenceWithInheritedBindingsAndXmlAttributes()
    {
        var preview = _presentation.Format("""
            <routes xmlns="urn:survey" xmlns:p="urn:outer" xmlns:t="urn:types" xml:lang="fr">
              <p:stop id="outer">North</p:stop>
              <group xmlns:p="urn:inner" xml:space="preserve">
                <p:stop id="inner" type="t:Survey">  East  </p:stop>
              </group>
            </routes>
            """);
        var selected = Assert.Single(preview.Elements, row => row.Key == "inner");
        var xml = XmlCaptureExport.ExtractElement(preview, selected, Token);
        var document = new XmlDocument();
        document.LoadXml(xml);
        var root = document.DocumentElement!;
        Assert.Equal("inner", root.GetAttribute("id"));
        Assert.Equal("urn:inner", root.NamespaceURI);
        Assert.Equal("urn:survey", root.GetNamespaceOfPrefix(""));
        Assert.Equal("urn:types", root.GetNamespaceOfPrefix("t"));
        Assert.Equal("t:Survey", root.GetAttribute("type"));
        Assert.Equal("fr", root.GetAttribute("xml:lang"));
        Assert.Equal("preserve", root.GetAttribute("xml:space"));
        Assert.Equal("  East  ", root.InnerText);
        Assert.DoesNotContain("North", xml);
        Assert.Throws<InvalidDataException>(() => XmlCaptureExport.ExtractElement(preview, selected with { }, Token));
    }

    [Fact]
    public void MultipleRootsCannotBeSavedAsADocumentButOneElementCan()
    {
        var document = new XmlDocument();
        var fragment = document.CreateDocumentFragment();
        fragment.InnerXml = "<station id='first'/><station id='second'/>";
        var preview = _presentation.FormatNode(fragment);
        Assert.Throws<InvalidDataException>(() => XmlCaptureExport.PrepareDocument(preview, Token));
        document.LoadXml(XmlCaptureExport.ExtractElement(preview, preview.Elements[1], Token));
        Assert.Equal("second", document.DocumentElement!.GetAttribute("id"));
    }

    [Fact]
    public void RejectsDtdAndMalformedCaptureWithoutReparsingExternalResources()
    {
        var dtd = new XmlPresentationResult("<!DOCTYPE root SYSTEM 'file:///not-a-dtd'><root/>", true, null);
        Assert.Throws<InvalidDataException>(() => XmlCaptureExport.PrepareDocument(dtd, Token));
        Assert.Throws<InvalidDataException>(() => XmlCaptureExport.PrepareDocument(_presentation.Format("<root>"), Token));
    }
}
