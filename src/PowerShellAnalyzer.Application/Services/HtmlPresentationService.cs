using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using HtmlAgilityPack;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public sealed class HtmlPresentationService : IHtmlPresentationService
{
    private static readonly Regex HtmlRegex = new(
        @"<\s*(html|body|div|span|table|tr|td|th|p|pre|code|ul|ol|li|h[1-6]|a|section|article|header|footer)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex HtmlDocumentRegex = new(
        @"<!DOCTYPE\s+html|<\s*html\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public string BuildDocument(string title, string content, HtmlContentKind contentKind)
    {
        if (contentKind == HtmlContentKind.FullDocument)
        {
            return content;
        }

        var safeTitle = WebUtility.HtmlEncode(title);
        var body = contentKind == HtmlContentKind.Fragment
            ? content
            : $"<pre>{WebUtility.HtmlEncode(content)}</pre>";

        return $$"""
        <!DOCTYPE html>
        <html lang="en">
        <head>
          <meta charset="utf-8" />
          <meta name="viewport" content="width=device-width, initial-scale=1" />
          <title>{{safeTitle}}</title>
          <style>
            :root {
              color-scheme: light;
              --surface: #f5f7fb;
              --panel: #ffffff;
              --text: #142033;
              --muted: #5d6b82;
              --border: #d7deea;
              --accent: #2457d6;
            }
            body {
              margin: 0;
              padding: 20px;
              background: linear-gradient(180deg, #edf2fb 0%, var(--surface) 100%);
              color: var(--text);
              font-family: "SF Pro Text", "Segoe UI", sans-serif;
            }
            .surface {
              max-width: 1040px;
              margin: 0 auto;
              background: var(--panel);
              border: 1px solid var(--border);
              border-radius: 16px;
              box-shadow: 0 18px 48px rgba(20, 32, 51, 0.10);
              overflow: hidden;
            }
            header {
              padding: 18px 22px;
              border-bottom: 1px solid var(--border);
              background: linear-gradient(135deg, #ffffff 0%, #f6f9ff 100%);
            }
            h1 {
              margin: 0;
              font-size: 20px;
              font-weight: 700;
            }
            .content {
              padding: 20px 22px 24px;
            }
            pre, code {
              font-family: "Cascadia Code", "SFMono-Regular", Consolas, monospace;
            }
            pre {
              white-space: pre-wrap;
              line-height: 1.5;
              margin: 0;
            }
            table {
              width: 100%;
              border-collapse: collapse;
            }
            th, td {
              border: 1px solid var(--border);
              padding: 8px 10px;
              text-align: left;
            }
            th {
              background: #f4f7fd;
            }
            a {
              color: var(--accent);
            }
          </style>
        </head>
        <body>
          <div class="surface">
            <header>
              <h1>{{safeTitle}}</h1>
            </header>
            <div class="content">
              {{body}}
            </div>
          </div>
        </body>
        </html>
        """;
    }

    public Uri BuildDocumentUri(string title, string content, HtmlContentKind contentKind)
    {
        var html = BuildDocument(title, content, contentKind);
        return new Uri("data:text/html;charset=utf-8," + Uri.EscapeDataString(html));
    }

    public HtmlRenderDocument BuildRenderDocument(string title, string content, HtmlContentKind contentKind)
    {
        if (contentKind == HtmlContentKind.PlainText)
        {
            return new HtmlRenderDocument(title, [new HtmlPreformattedBlock(content)]);
        }

        var document = new HtmlDocument();
        document.LoadHtml(content);

        var blocks = new List<HtmlRenderBlock>();
        var root = document.DocumentNode.SelectSingleNode("//body") ?? document.DocumentNode;
        AppendBlocks(root.ChildNodes, blocks);

        if (blocks.Count == 0)
        {
            var fallback = NormalizeInlineText(root.InnerText);
            if (!string.IsNullOrWhiteSpace(fallback))
            {
                blocks.Add(new HtmlParagraphBlock(fallback));
            }
        }

        return new HtmlRenderDocument(title, blocks);
    }

    public bool LooksLikeHtml(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return HtmlRegex.IsMatch(text);
    }

    public bool LooksLikeHtmlDocument(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return HtmlDocumentRegex.IsMatch(text);
    }

    private static void AppendBlocks(IEnumerable<HtmlNode> nodes, ICollection<HtmlRenderBlock> blocks)
    {
        foreach (var node in nodes)
        {
            if (node.NodeType == HtmlNodeType.Comment)
            {
                continue;
            }

            if (node.NodeType == HtmlNodeType.Text)
            {
                var text = NormalizeInlineText(node.InnerText);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    blocks.Add(new HtmlParagraphBlock(text));
                }

                continue;
            }

            switch (node.Name.ToLowerInvariant())
            {
                case "html":
                case "body":
                case "main":
                case "section":
                case "article":
                    AppendBlocks(node.ChildNodes, blocks);
                    break;

                case "div":
                    if (HasDirectBlockChildren(node))
                    {
                        AppendBlocks(node.ChildNodes, blocks);
                    }
                    else
                    {
                        AppendParagraph(node, blocks);
                    }

                    break;

                case "h1":
                case "h2":
                case "h3":
                case "h4":
                case "h5":
                case "h6":
                    var headingText = NormalizeInlineText(node.InnerText);
                    if (!string.IsNullOrWhiteSpace(headingText))
                    {
                        blocks.Add(new HtmlHeadingBlock(headingText, int.Parse(node.Name[1..], System.Globalization.CultureInfo.InvariantCulture)));
                    }

                    break;

                case "p":
                    AppendParagraph(node, blocks);
                    break;

                case "pre":
                case "code":
                    var preText = WebUtility.HtmlDecode(node.InnerText).TrimEnd();
                    if (!string.IsNullOrWhiteSpace(preText))
                    {
                        blocks.Add(new HtmlPreformattedBlock(preText));
                    }

                    break;

                case "ul":
                case "ol":
                    var items = node.Elements("li")
                        .Select(static item => NormalizeInlineText(item.InnerText))
                        .Where(static item => !string.IsNullOrWhiteSpace(item))
                        .ToArray();
                    if (items.Length > 0)
                    {
                        blocks.Add(new HtmlListBlock(node.Name.Equals("ol", StringComparison.OrdinalIgnoreCase), items));
                    }

                    break;

                case "table":
                    var table = BuildTable(node);
                    if (table is not null)
                    {
                        blocks.Add(table);
                    }

                    break;

                case "blockquote":
                    var quote = NormalizeInlineText(node.InnerText);
                    if (!string.IsNullOrWhiteSpace(quote))
                    {
                        blocks.Add(new HtmlPreformattedBlock(quote));
                    }

                    break;

                case "br":
                    break;

                default:
                    if (HasDirectBlockChildren(node))
                    {
                        AppendBlocks(node.ChildNodes, blocks);
                    }
                    else
                    {
                        AppendParagraph(node, blocks);
                    }

                    break;
            }
        }
    }

    private static void AppendParagraph(HtmlNode node, ICollection<HtmlRenderBlock> blocks)
    {
        var text = NormalizeInlineText(node.InnerText);
        if (!string.IsNullOrWhiteSpace(text))
        {
            blocks.Add(new HtmlParagraphBlock(text));
        }
    }

    private static HtmlTableBlock? BuildTable(HtmlNode tableNode)
    {
        var rowNodes = tableNode.SelectNodes(".//tr");
        if (rowNodes is null || rowNodes.Count == 0)
        {
            return null;
        }

        var headers = tableNode.SelectNodes(".//thead/tr/th|.//tr[1]/th")
            ?.Select(static cell => NormalizeInlineText(cell.InnerText))
            .Where(static cell => !string.IsNullOrWhiteSpace(cell))
            .ToArray()
            ?? [];

        var rows = new List<IReadOnlyList<string>>();
        foreach (var rowNode in rowNodes)
        {
            var cells = rowNode.Elements("th")
                .Concat(rowNode.Elements("td"))
                .Select(static cell => NormalizeInlineText(cell.InnerText))
                .Where(static cell => !string.IsNullOrWhiteSpace(cell))
                .ToArray();

            if (cells.Length > 0)
            {
                rows.Add(cells);
            }
        }

        if (rows.Count == 0)
        {
            return null;
        }

        if (headers.Length > 0 && rows.Count > 0 && rows[0].SequenceEqual(headers, StringComparer.Ordinal))
        {
            rows.RemoveAt(0);
        }

        if (headers.Length == 0)
        {
            headers = Enumerable.Range(1, rows.Max(static row => row.Count))
                .Select(static index => $"Column {index}")
                .ToArray();
        }

        return new HtmlTableBlock(headers, rows);
    }

    private static bool HasDirectBlockChildren(HtmlNode node)
    {
        foreach (var child in node.ChildNodes.Where(static child => child.NodeType == HtmlNodeType.Element))
        {
            switch (child.Name.ToLowerInvariant())
            {
                case "div":
                case "section":
                case "article":
                case "header":
                case "footer":
                case "h1":
                case "h2":
                case "h3":
                case "h4":
                case "h5":
                case "h6":
                case "p":
                case "pre":
                case "code":
                case "ul":
                case "ol":
                case "table":
                case "blockquote":
                    return true;
            }
        }

        return false;
    }

    private static string NormalizeInlineText(string text)
    {
        var decoded = WebUtility.HtmlDecode(text);
        return Regex.Replace(decoded, @"\s+", " ").Trim();
    }
}
