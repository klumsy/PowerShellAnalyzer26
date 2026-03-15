using System.Xml;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public sealed class XmlPresentationService : IXmlPresentationService
{
    public XmlPresentationResult Format(XmlDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return new XmlPresentationResult(WriteFormatted(document), true, null);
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
            var document = new XmlDocument();
            document.LoadXml(xmlText);
            return new XmlPresentationResult(WriteFormatted(document), true, null);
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

    private static string WriteFormatted(XmlDocument document)
    {
        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = "  ",
            NewLineChars = Environment.NewLine,
            NewLineHandling = NewLineHandling.Replace,
            OmitXmlDeclaration = document.FirstChild is not XmlDeclaration
        };

        using var stringWriter = new StringWriter();
        using var xmlWriter = XmlWriter.Create(stringWriter, settings);
        document.Save(xmlWriter);
        xmlWriter.Flush();
        return stringWriter.ToString();
    }
}
