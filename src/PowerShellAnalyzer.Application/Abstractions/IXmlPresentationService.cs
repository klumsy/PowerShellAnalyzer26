using System.Xml;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IXmlPresentationService
{
    XmlPresentationResult Format(XmlDocument document);

    XmlPresentationResult Format(string xmlText);

    bool LooksLikeXml(string value);
}
