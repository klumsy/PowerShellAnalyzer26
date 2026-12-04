using System.Xml;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public sealed class XmlPresentationService : IXmlPresentationService
{
    internal const int MaxInputCharacters = 8 * 1024 * 1024;

    public XmlPresentationResult Format(XmlDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return FormatTree(document, ConformanceLevel.Document);
    }

    public XmlPresentationResult FormatNode(XmlNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node switch
        {
            XmlDocument document => Format(document),
            XmlElement or XmlDocumentFragment => FormatTree(node, ConformanceLevel.Fragment),
            _ => new XmlPresentationResult(node.OuterXml, false, null)
        };
    }

    public XmlPresentationResult Format(string xmlText)
    {
        if (string.IsNullOrWhiteSpace(xmlText))
        {
            return new XmlPresentationResult(string.Empty, false, null);
        }

        if (!LooksLikeXml(xmlText))
        {
            return new XmlPresentationResult(xmlText, false, null);
        }

        try
        {
            using var text = new StringReader(xmlText);
            using var reader = XmlReader.Create(text, CreateReaderSettings(ConformanceLevel.Document, MaxInputCharacters));
            var document = new XmlDocument { XmlResolver = null };
            document.Load(reader);
            return Format(document);
        }
        catch (XmlException exception)
        {
            return new XmlPresentationResult(xmlText, false, exception.Message);
        }
    }

    public bool LooksLikeXml(string value)
    {
        return !string.IsNullOrWhiteSpace(value)
            && value.TrimStart().StartsWith('<');
    }

    internal static XmlReaderSettings CreateReaderSettings(ConformanceLevel level, int maxCharacters) => new()
    {
        ConformanceLevel = level,
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = maxCharacters
    };

    private static XmlPresentationResult FormatTree(XmlNode node, ConformanceLevel level)
    {
        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = "  ",
            NewLineChars = Environment.NewLine,
            NewLineHandling = NewLineHandling.Replace,
            ConformanceLevel = level,
            OmitXmlDeclaration = true
        };

        using var stringWriter = new StringWriter();
        // This is a text preview, not a re-encoding. XmlWriter would declare the StringWriter's UTF-16.
        if (level == ConformanceLevel.Document && node.FirstChild is XmlDeclaration declaration)
            stringWriter.WriteLine(declaration.OuterXml);
        using var xmlWriter = XmlWriter.Create(stringWriter, settings);
        if (node is XmlDocument document) document.Save(xmlWriter);
        else node.WriteTo(xmlWriter);
        xmlWriter.Flush();
        var text = stringWriter.ToString();
        var (elements, limited) = XmlOutlineIndexer.Read(text, level);
        return new XmlPresentationResult(text, true, null)
        {
            Elements = elements, IsOutlineLimited = limited, IsFragment = level == ConformanceLevel.Fragment
        };
    }
}
