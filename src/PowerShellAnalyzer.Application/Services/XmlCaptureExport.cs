using System.Xml;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public static class XmlCaptureExport
{
    private const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";
    private const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";

    public static string PrepareDocument(XmlPresentationResult preview, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!preview.IsWellFormed)
            throw new InvalidDataException("This preview is not a complete XML document. Use Copy Source to keep the raw text.");
        try
        {
            using var text = new StringReader(preview.Text);
            using var reader = XmlReader.Create(text, XmlPresentationService.CreateReaderSettings(
                ConformanceLevel.Document, XmlPresentationService.MaxInputCharacters));
            var document = CreateDocument();
            document.Load(reader);
            token.ThrowIfCancellationRequested();
            if (document.FirstChild is XmlDeclaration declaration && declaration.Encoding.Length != 0)
                declaration.Encoding = "utf-8";
            return document.OuterXml;
        }
        catch (XmlException error)
        {
            throw new InvalidDataException("Save XML needs one complete document without a DTD. Copy Source or export one element instead.", error);
        }
    }

    public static string ExtractElement(XmlPresentationResult preview, XmlElementSpan selected, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!preview.IsWellFormed || selected.End <= selected.Start)
            throw ElementUnavailable();
        using var text = new StringReader(preview.Text);
        using var reader = XmlReader.Create(text, XmlPresentationService.CreateReaderSettings(
            preview.IsFragment ? ConformanceLevel.Fragment : ConformanceLevel.Document, XmlPresentationService.MaxInputCharacters));
        var ordinal = 0;
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (reader.NodeType != XmlNodeType.Element) continue;
            if (ordinal >= preview.Elements.Count || reader.Name != preview.Elements[ordinal].Name)
                break;
            if (!ReferenceEquals(preview.Elements[ordinal++], selected)) continue;

            // In-scope bindings can also be used in QName-valued attributes, not just tag names.
            var namespaces = ((IXmlNamespaceResolver)reader).GetNamespacesInScope(XmlNamespaceScope.ExcludeXml);
            var lang = reader.XmlLang;
            var space = reader.XmlSpace;
            var document = CreateDocument();
            if (document.ReadNode(reader) is not XmlElement element) throw ElementUnavailable();
            foreach (var (prefix, uri) in namespaces.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                var local = prefix.Length == 0 ? "xmlns" : prefix;
                if (uri.Length != 0 && !element.HasAttribute(local, XmlnsNamespace))
                {
                    var declaration = document.CreateAttribute(prefix.Length == 0 ? "" : "xmlns", local, XmlnsNamespace);
                    declaration.Value = uri;
                    element.Attributes.Append(declaration);
                }
            }
            AddInheritedAttribute("lang", lang);
            AddInheritedAttribute("space", space switch { XmlSpace.Preserve => "preserve", XmlSpace.Default => "default", _ => "" });
            token.ThrowIfCancellationRequested();
            return element.OuterXml;

            void AddInheritedAttribute(string name, string value)
            {
                if (value.Length == 0 || element.HasAttribute(name, XmlNamespace)) return;
                var attribute = document.CreateAttribute("xml", name, XmlNamespace);
                attribute.Value = value;
                element.Attributes.Append(attribute);
            }
        }
        throw ElementUnavailable();
    }

    private static XmlDocument CreateDocument() => new() { XmlResolver = null, PreserveWhitespace = true };

    private static InvalidDataException ElementUnavailable() => new("The selected XML element is no longer available.");
}
