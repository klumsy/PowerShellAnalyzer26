using System.Globalization;
using System.Net;
using System.Text;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public sealed record ResultsHtmlReport(string Document, IReadOnlyList<HtmlRenderBlock> Blocks, string Coverage)
{
    public const int RowLimit = 256;
    private const int ColumnLimit = 24;
    private const int SectionLimit = 48;
    private const int CellLimit = 512;
    private const int EncodedCellBudget = 512 * 1024;

    public static ResultsHtmlReport? Build(string scope, int totalRows, IReadOnlyList<string> visibleColumns,
        IEnumerable<(int SectionId, string? Section, ResultTableRow Row)> entries, CancellationToken token)
    {
        var columns = visibleColumns.Take(ColumnLimit).ToArray();
        if (columns.Length == 0) return null;

        var clipped = false;
        var headers = columns.Select(column => Bound(ResultTableColumn.Label(column))).ToArray();
        scope = Bound(scope);
        var count = 0;
        var encodedLength = 0;
        var sections = new List<(int Id, string? Label, List<IReadOnlyList<string>> Rows)>();
        foreach (var (id, section, row) in entries.Take(RowLimit))
        {
            token.ThrowIfCancellationRequested();
            var startsSection = sections.Count == 0 || sections[^1].Id != id;
            if (startsSection && sections.Count == SectionLimit) break;
            var cells = columns.Select(column => Bound(row[column])).ToArray();
            encodedLength += cells.Sum(cell => WebUtility.HtmlEncode(cell).Length);
            if (encodedLength > EncodedCellBudget && count > 0) break;
            // Distinct typed groups can have the same visible caption.
            if (startsSection) sections.Add((id, section, []));
            sections[^1].Rows.Add(Array.AsReadOnly(cells));
            count++;
        }
        if (count == 0) return null;

        var coverage = $"{count.ToString("N0", CultureInfo.InvariantCulture)} of {totalRows.ToString("N0", CultureInfo.InvariantCulture)} rows";
        var headersMarkup = new StringBuilder("<thead><tr>");
        foreach (var header in headers) headersMarkup.Append("<th scope=\"col\">").Append(Encode(header)).Append("</th>");
        headersMarkup.Append("</tr></thead>");
        var blocks = new List<HtmlRenderBlock> { new HtmlHeadingBlock("Results report", 1), new HtmlParagraphBlock(scope) };
        var body = new StringBuilder();
        foreach (var (_, label, rows) in sections)
        {
            token.ThrowIfCancellationRequested();
            body.Append("<section class=\"group\">");
            if (label is not null)
            {
                var title = Bound(label);
                body.Append("<h2>").Append(Encode(title)).Append("</h2>");
                blocks.Add(new HtmlHeadingBlock(title, 2));
            }
            body.Append("<div class=\"table-scroll\"><table>").Append(headersMarkup).Append("<tbody>");
            foreach (var row in rows)
            {
                body.Append("<tr>");
                foreach (var cell in row) body.Append("<td>").Append(Encode(cell)).Append("</td>");
                body.Append("</tr>");
            }
            body.Append("</tbody></table></div></section>");
            blocks.Add(new HtmlTableBlock(headers, rows.AsReadOnly()));
        }

        var notes = $"{coverage} in captured grid order. {columns.Length} of {visibleColumns.Count} visible columns." +
            (clipped ? " Long values or labels were shortened." : "");
        blocks.Insert(2, new HtmlParagraphBlock(notes));
        var document = $$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'">
            <title>PowerShell Analyzer | Results report</title>
            <style>
            *{box-sizing:border-box} body{margin:0;background:#edf2ed;color:#192e28;font:15px/1.5 "Segoe UI",sans-serif}
            main{max-width:78rem;margin:auto;padding:clamp(12px,3vw,36px)}
            header{padding:clamp(16px,4vw,36px);color:#eaf7ec;background:linear-gradient(115deg,#122d26,#224e44);border-radius:12px;border-left:6px solid #d0a668}
            .eyebrow{font:600 11px/1.5 ui-monospace,monospace;letter-spacing:.14em;color:#dbbd8a;margin:0}
            h1{font:600 clamp(30px,5vw,48px)/1.12 Georgia,serif;margin:8px 0} header p{margin:3px 0;overflow-wrap:anywhere}
            .coverage{font-size:13px;color:#cce1d2} .group{margin-top:16px;background:#fcfffc;border:1px solid #ccd9ce;border-radius:8px;break-inside:avoid}
            h2{font:600 14px/1.45 "Segoe UI",sans-serif;margin:0;padding:10px 12px;border-bottom:1px solid #ccd9ce;background:#dce8db;overflow-wrap:anywhere}
            .table-scroll{overflow:auto} table{width:100%;border-collapse:collapse;font-size:13px}
            td,th{padding:7px 12px;border-bottom:1px solid #e1eae2;text-align:left;vertical-align:top;white-space:pre-wrap;overflow-wrap:anywhere}
            th{color:#37594e;background:#f3f7f2} tbody tr:nth-child(even){background:#f2f7f2} tr:last-child td{border-bottom:0}
            @media print{body{background:white} main{padding:0} header{color:#192e28;background:white;border-radius:0} .eyebrow,.coverage{color:#37594e} }
            </style>
            </head>
            <body><main><header><p class="eyebrow">POWERSHELL ANALYZER / CAPTURED PIPELINE</p>
            <h1>Results report</h1><p>{{Encode(scope)}}</p><p class="coverage">{{Encode(notes)}}</p></header>{{body}}</main></body></html>
            """;
        return new(document, blocks.AsReadOnly(), coverage);

        string Bound(string value)
        {
            if (value.Length <= CellLimit) return value;
            clipped = true;
            var end = CellLimit - 3;
            if (char.IsHighSurrogate(value[end - 1])) end--;
            return string.Concat(value.AsSpan(0, end), "...");
        }

        static string Encode(string text) => WebUtility.HtmlEncode(text);
    }
}
