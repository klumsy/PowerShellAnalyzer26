using System.Xml;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IXmlPresentationService
{
    XmlPresentationResult Format(XmlDocument document);

    XmlPresentationResult FormatNode(XmlNode node) =>
        node is XmlDocument document ? Format(document) : Format(node.OuterXml);

    XmlPresentationResult Format(string xmlText);

    bool LooksLikeXml(string value);
}
