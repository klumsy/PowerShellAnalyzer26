using System.Xml;
using PowerShellAnalyzer.Application.Abstractions;

namespace PowerShellAnalyzer.Application.Services;

public sealed class XmlPresentationService : IXmlPresentationService
{
    public string Format(XmlDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return WriteFormatted(document);
    }

    public string Format(string xmlText)
    {
        if (string.IsNullOrWhiteSpace(xmlText))
        {
            return string.Empty;
        }

        if (!LooksLikeXml(xmlText))
        {
            return xmlText;
        }

        try
        {
            var document = new XmlDocument();
            document.LoadXml(xmlText);
            return WriteFormatted(document);
        }
        catch (XmlException)
        {
            return xmlText;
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
