using System.Xml;

namespace PowerShellAnalyzer.Application.Abstractions;

public interface IXmlPresentationService
{
    string Format(XmlDocument document);

    string Format(string xmlText);

    bool LooksLikeXml(string value);
}
