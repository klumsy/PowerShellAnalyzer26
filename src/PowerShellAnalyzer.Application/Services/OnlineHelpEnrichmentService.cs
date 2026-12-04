using System.Net;
using System.Text.RegularExpressions;
using System.Linq;
using HtmlAgilityPack;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public sealed class OnlineHelpEnrichmentService : IOnlineHelpEnrichmentService
{
    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);
    private readonly Func<Uri, CancellationToken, Task<string>> _fetchHtmlAsync;

    public OnlineHelpEnrichmentService()
        : this(CreateDefaultFetcher())
    {
    }

    public OnlineHelpEnrichmentService(Func<Uri, CancellationToken, Task<string>> fetchHtmlAsync)
    {
        ArgumentNullException.ThrowIfNull(fetchHtmlAsync);
        _fetchHtmlAsync = fetchHtmlAsync;
    }

    public async Task<HelpContent> EnrichAsync(HelpContent localHelp, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(localHelp);
        cancellationToken.ThrowIfCancellationRequested();

        if (!localHelp.IsPartialLocalHelp
            || string.IsNullOrWhiteSpace(localHelp.OnlineHelpUri)
            || !Uri.TryCreate(localHelp.OnlineHelpUri, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("https" or "http"))
        {
            return localHelp;
        }
        if (localHelp.CommandType == "Provider" &&
            PowerShellProviderTopics.Reference(localHelp.CommandName, localHelp.ModuleName)?.Uri != localHelp.OnlineHelpUri)
            return localHelp;

        try
        {
            var html = await _fetchHtmlAsync(uri, cancellationToken).ConfigureAwait(false);
            return EnrichFromHtml(localHelp, html);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return localHelp;
        }
    }

    public HelpContent EnrichFromHtml(HelpContent localHelp, string html)
    {
        ArgumentNullException.ThrowIfNull(localHelp);
        if (string.IsNullOrWhiteSpace(html))
        {
            return localHelp;
        }

        var document = new HtmlDocument();
        document.LoadHtml(html);

        if (localHelp.CommandType == "Provider")
            return localHelp.IsPartialLocalHelp && PowerShellProviderTopics.Reference(localHelp.CommandName, localHelp.ModuleName) is { } reference &&
                localHelp.OnlineHelpUri == reference.Uri ? EnrichReference(localHelp, document, reference.Topic) : localHelp;

        if (PowerShellConceptTopics.GetReferenceUri(localHelp.CommandName) is not null && localHelp.IsPartialLocalHelp)
            return EnrichReference(localHelp, document, localHelp.CommandName);

        var parsed = ParseDocument(document);
        var mergedDescription = localHelp.DescriptionParagraphs.Count > 0
            ? localHelp.DescriptionParagraphs
            : parsed.DescriptionParagraphs;
        var localExamples = localHelp.Examples.Where(static example => example.HasRenderableContent).ToArray();
        var mergedExamples = localExamples.Length > 0
            ? localExamples
            : parsed.Examples;
        var mergedParameters = MergeParameters(localHelp.Parameters, parsed.ParameterDescriptions);
        var mergedSyntax = localHelp.SyntaxItems.Count > 0
            ? localHelp.SyntaxItems
            : parsed.SyntaxItems;

        var enriched = (localHelp.DescriptionParagraphs.Count == 0 && mergedDescription.Count > 0)
            || (localExamples.Length == 0 && mergedExamples.Count > 0)
            || !ReferenceEquals(mergedParameters, localHelp.Parameters)
            || (localHelp.SyntaxItems.Count == 0 && mergedSyntax.Count > 0);

        if (!enriched)
        {
            return localHelp;
        }

        return localHelp with
        {
            SyntaxItems = mergedSyntax,
            DescriptionParagraphs = mergedDescription,
            Parameters = mergedParameters,
            Examples = mergedExamples,
            HasOnlineEnrichment = true
        };
    }

    private static HelpContent EnrichReference(HelpContent localHelp, HtmlDocument document, string topic)
    {
        var heading = document.DocumentNode.Descendants("h1").FirstOrDefault(node =>
            NormalizeText(node.InnerText).Equals(topic, StringComparison.OrdinalIgnoreCase));
        if (heading is null) return localHelp;
        var scope = heading.Ancestors("main").FirstOrDefault() ?? heading.ParentNode;
        var bodyStart = scope?.Descendants("h2").FirstOrDefault(node => node.Id == "short-description") ?? heading.NextSibling;

        var sections = new List<ConceptHelpSection>();
        var blocks = new List<ConceptHelpBlock>();
        var sectionTitle = string.Empty;
        var synopsis = string.Empty;
        var readingIntro = false;
        for (var node = bodyStart; node is not null && sections.Count < 64; node = node.NextSibling)
        {
            if (node.Name is "h2" or "h3" or "h4")
            {
                FinishSection();
                sectionTitle = NormalizeText(node.InnerText);
                readingIntro = sectionTitle.Equals("Short description", StringComparison.OrdinalIgnoreCase);
            }
            else if (node.Name == "p" && readingIntro && synopsis.Length == 0)
            {
                synopsis = NormalizeText(node.InnerText);
            }
            else if (node.Name is "p" or "blockquote") Add(NormalizeText(node.InnerText));
            else if (node.Name == "pre") Add(NormalizeCode(node.InnerText), code: true);
            else if (node.Name is "ul" or "ol")
            {
                var index = 0;
                foreach (var item in node.Elements("li"))
                    Add((node.Name == "ol" ? $"{++index}. " : "\u2022 ") + NormalizeText(item.InnerText));
            }
            else if (node.Name == "table")
            {
                var rows = node.Descendants("tr").Take(80).Select(row =>
                    string.Join("  |  ", row.ChildNodes.Where(cell => cell.Name is "th" or "td").Select(cell => NormalizeText(cell.InnerText))));
                Add(string.Join('\n', rows), code: true);
            }
            else if (node.Name == "div" && node.HasClass("NOTE")) Add(NormalizeText(node.InnerText));
        }
        FinishSection();
        if (sections.Count == 0) return localHelp;
        return localHelp with
        {
            ConceptSections = [.. localHelp.ConceptSections, .. sections], Synopsis = synopsis, HasOnlineEnrichment = true
        };

        void Add(string text, bool code = false)
        {
            if (blocks.Count == 160 || string.IsNullOrWhiteSpace(text)) return;
            blocks.Add(new(text.Length <= 16000 ? text : text[..16000], code));
        }

        void FinishSection()
        {
            if (blocks.Count == 0) return;
            sections.Add(new(sectionTitle, blocks.AsReadOnly()));
            blocks = [];
        }
    }

    private static IReadOnlyList<HelpParameter> MergeParameters(
        IReadOnlyList<HelpParameter> parameters,
        IReadOnlyDictionary<string, IReadOnlyList<string>> onlineDescriptions)
    {
        if (parameters.Count == 0 || onlineDescriptions.Count == 0)
        {
            return parameters;
        }

        var changed = false;
        var merged = new HelpParameter[parameters.Count];
        for (var index = 0; index < parameters.Count; index++)
        {
            var parameter = parameters[index];
            if (parameter.DescriptionParagraphs.Count == 0
                && onlineDescriptions.TryGetValue(parameter.Name, out var description)
                && description.Count > 0)
            {
                merged[index] = parameter with { DescriptionParagraphs = description };
                changed = true;
            }
            else
            {
                merged[index] = parameter;
            }
        }

        return changed ? merged : parameters;
    }

    private static ParsedOnlineHelp ParseDocument(HtmlDocument document)
    {
        var syntaxItems = ParseSyntax(document);
        var descriptionParagraphs = ParseSectionParagraphs(document, "description");
        var examples = ParseExamples(document);
        var parameterDescriptions = ParseParameterDescriptions(document);
        return new ParsedOnlineHelp(syntaxItems, descriptionParagraphs, examples, parameterDescriptions);
    }

    private static IReadOnlyList<string> ParseSyntax(HtmlDocument document)
    {
        var heading = FindSectionHeading(document, "syntax");
        if (heading is null)
        {
            return [];
        }

        var items = new List<string>();
        foreach (var sibling in EnumerateSectionSiblings(heading))
        {
            foreach (var pre in sibling.DescendantsAndSelf("pre"))
            {
                var code = ReadPreformatted(pre);
                if (!HasLanguage(code, "syntax") && !HasLanguage(pre, "syntax")) continue;
                var text = NormalizeCode(code.InnerText);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    items.Add(text);
                }
            }
        }

        return items;
    }

    private static IReadOnlyList<string> ParseSectionParagraphs(HtmlDocument document, string sectionId)
    {
        var heading = FindSectionHeading(document, sectionId);
        if (heading is null)
        {
            return [];
        }

        var paragraphs = new List<string>();
        foreach (var sibling in EnumerateSectionSiblings(heading))
        {
            foreach (var paragraphNode in sibling.DescendantsAndSelf("p"))
            {
                var text = NormalizeText(paragraphNode.InnerText);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    paragraphs.Add(text);
                }
            }
        }

        return paragraphs;
    }

    private static IReadOnlyList<HelpExample> ParseExamples(HtmlDocument document)
    {
        var heading = FindSectionHeading(document, "examples");
        if (heading is null)
        {
            return [];
        }

        var examples = new List<HelpExample>();
        var blocks = new List<HelpExampleBlock>();
        var title = "Example";
        foreach (var sibling in EnumerateSectionSiblings(heading))
        {
            if (IsSectionHeading(sibling, level: "h3"))
            {
                FinishExample();
                title = NormalizeText(sibling.InnerText);
            }
            else
                ReadExampleBlocks(sibling, blocks);
        }
        FinishExample();
        return examples;

        void FinishExample()
        {
            if (blocks.Count == 0) return;
            var code = string.Join("\n\n", blocks.Where(block => block.Kind == HelpExampleBlockKind.PowerShell).Select(block => block.Text));
            var remarks = blocks.Where(block => block.IsExplanation).Select(block => block.Text).ToArray();
            examples.Add(new HelpExample(title.Length == 0 ? "Example" : title, [], code, remarks) { OnlineBlocks = blocks.AsReadOnly() });
            blocks = [];
        }
    }

    private static void ReadExampleBlocks(HtmlNode node, List<HelpExampleBlock> blocks, int depth = 0)
    {
        switch (node.Name)
        {
            case "pre":
                var code = ReadPreformatted(node);
                var kind = HasLanguage(node, "output") || HasLanguage(code, "output") ? HelpExampleBlockKind.Output :
                    HasLanguage(node, "powershell") || HasLanguage(code, "powershell") ? HelpExampleBlockKind.PowerShell : HelpExampleBlockKind.Listing;
                Add(kind, NormalizeCode(code.InnerText));
                break;
            case "p" or "blockquote" or "h4":
                Add(HelpExampleBlockKind.Explanation, NormalizeText(node.InnerText));
                break;
            case "ul" or "ol":
                var number = 0;
                foreach (var item in node.Elements("li"))
                    Add(HelpExampleBlockKind.Explanation, (node.Name == "ol" ? $"{++number}. " : "\u2022 ") + NormalizeText(item.InnerText));
                break;
            case "div" or "section" or "article" when depth < 32:
                foreach (var child in node.ChildNodes)
                    ReadExampleBlocks(child, blocks, depth + 1);
                break;
        }

        void Add(HelpExampleBlockKind kind, string text)
        {
            if (!string.IsNullOrWhiteSpace(text)) blocks.Add(new(kind, text));
        }
    }

    private static HtmlNode ReadPreformatted(HtmlNode node) => node.Element("code") ?? node;

    private static bool HasLanguage(HtmlNode node, string language) => node.GetClasses().Any(name =>
        name.Equals("lang-" + language, StringComparison.OrdinalIgnoreCase) || name.Equals("language-" + language, StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> ParseParameterDescriptions(HtmlDocument document)
    {
        var heading = FindSectionHeading(document, "parameters");
        if (heading is null)
        {
            return new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        }

        var descriptions = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        var sibling = heading.NextSibling;
        while (sibling is not null && !IsSectionHeading(sibling, level: "h2"))
        {
            if (IsSectionHeading(sibling, level: "h3"))
            {
                var parameterName = NormalizeParameterName(sibling.InnerText);
                var paragraphs = new List<string>();
                var cursor = sibling.NextSibling;
                while (cursor is not null && !IsSectionHeading(cursor, level: "h2") && !IsSectionHeading(cursor, level: "h3"))
                {
                    if (cursor.Name.Equals("p", StringComparison.OrdinalIgnoreCase))
                    {
                        var text = NormalizeText(cursor.InnerText);
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            paragraphs.Add(text);
                        }
                    }

                    cursor = cursor.NextSibling;
                }

                if (!string.IsNullOrWhiteSpace(parameterName) && paragraphs.Count > 0)
                {
                    descriptions[parameterName] = paragraphs;
                }

                sibling = cursor;
                continue;
            }

            sibling = sibling.NextSibling;
        }

        return descriptions;
    }

    private static HtmlNode? FindSectionHeading(HtmlDocument document, string sectionId)
    {
        return document.DocumentNode.SelectSingleNode($"//h2[@id='{sectionId}']");
    }

    private static IEnumerable<HtmlNode> EnumerateSectionSiblings(HtmlNode heading)
    {
        var sibling = heading.NextSibling;
        while (sibling is not null && !IsSectionHeading(sibling, level: "h2"))
        {
            if (sibling.NodeType == HtmlNodeType.Element)
            {
                yield return sibling;
            }

            sibling = sibling.NextSibling;
        }
    }

    private static bool IsSectionHeading(HtmlNode? node, string level)
    {
        return node is not null
            && node.NodeType == HtmlNodeType.Element
            && node.Name.Equals(level, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeParameterName(string text)
    {
        var normalized = NormalizeText(text).Replace(" ", string.Empty, StringComparison.Ordinal);
        return normalized.TrimStart('-');
    }

    private static string NormalizeText(string text)
    {
        var decoded = WebUtility.HtmlDecode(text).Replace('\u00A0', ' ');
        return WhitespaceRegex.Replace(decoded, " ").Trim();
    }

    private static string NormalizeCode(string text)
    {
        return WebUtility.HtmlDecode(text)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Trim('\n', '\r');
    }

    private static Func<Uri, CancellationToken, Task<string>> CreateDefaultFetcher()
    {
        var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 4 * 1024 * 1024 };
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("PowerShellAnalyzer26/1.0");
        return (uri, cancellationToken) => httpClient.GetStringAsync(uri, cancellationToken);
    }

    private sealed record ParsedOnlineHelp(
        IReadOnlyList<string> SyntaxItems,
        IReadOnlyList<string> DescriptionParagraphs,
        IReadOnlyList<HelpExample> Examples,
        IReadOnlyDictionary<string, IReadOnlyList<string>> ParameterDescriptions);
}
