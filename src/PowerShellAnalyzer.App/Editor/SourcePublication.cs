using System.Globalization;
using System.Net;
using System.Text;
using AvaloniaEdit.Document;
using AvaloniaEdit.Highlighting;

namespace PowerShellAnalyzer.App.Editor;

internal sealed record SourcePublicationRequest(string Title, string Text, bool IsDirty, int Start = 0, int? Length = null);
internal sealed record SourcePublicationRun(string Text, int Style);
internal sealed record SourcePublicationLine(int Number, IReadOnlyList<SourcePublicationRun> Runs, bool BreakAfter);
internal sealed record SourcePublication(string Title, string Scope, string Text, IReadOnlyList<SourcePublicationLine> Lines);

internal static class SourcePublisher
{
    internal const int SourceLimit = 1_048_576;
    internal const int PublicationLimit = 262_144;
    private const int LineLimit = 12_000;
    internal static readonly PaletteEntry[] Palette =
    [
        new("", "243247"), new("Comment", "426746"), new("Keyword", "233D9B", true),
        new("Command", "714007"), new("String", "A12D26"), new("Number", "0B685B"),
        new("Variable", "1E4F83"), new("Type", "00646A"), new("Operator", "763B85"),
        new("Attribute", "79521F"), new("Boolean", "233D9B", true), new("Region", "52627C"), new("Code", "243247")
    ];

    internal sealed record PaletteEntry(string Name, string Hex, bool Bold = false);

    internal static SourcePublication Prepare(SourcePublicationRequest source, CancellationToken token)
    {
        var start = source.Start;
        var length = source.Length ?? source.Text.Length;
        if (start < 0 || length < 0 || start > source.Text.Length - length)
            throw new ArgumentException("The source selection is no longer valid.");
        if (source.Text.Length > SourceLimit || length > PublicationLimit)
            throw new InvalidDataException("The source is too large to publish. Select a smaller range from a script under 1 MiB.");

        token.ThrowIfCancellationRequested();
        var end = start + length;
        var document = new TextDocument(source.Text);
        var first = document.GetLineByOffset(start).LineNumber;
        var engine = new HighlightingEngine(PowerShellSyntaxHighlighting.GetDefinition().MainRuleSet);
        var lines = new List<SourcePublicationLine>();
        // The indexed lookups work on this thread-owned snapshot; AvaloniaEdit's line enumerator is dispatcher-bound.
        for (var number = 1; number <= document.LineCount; number++)
        {
            token.ThrowIfCancellationRequested();
            var line = document.GetLineByNumber(number);
            if (line.LineNumber < first)
            {
                engine.ScanLine(document, line);
                continue;
            }
            if (line.Offset >= end && lines.Count != 0) break;
            if (lines.Count >= LineLimit)
                throw new InvalidDataException("The selection is too long to publish. Select no more than 12,000 lines.");

            var low = Math.Clamp(start, line.Offset, line.EndOffset);
            var high = Math.Clamp(end, low, line.EndOffset);
            var highlighted = engine.HighlightLine(document, line);
            lines.Add(new(line.LineNumber, CaptureRuns(document, highlighted, low, high), end > line.EndOffset));
        }

        var scope = source.Length.HasValue ? $"Selection, lines {lines[0].Number} to {lines[^1].Number}" : "Entire document";
        if (source.IsDirty) scope += " / Includes unsaved edits";
        return new(source.Title, scope, source.Text.Substring(start, length), lines);
    }

    private static SourcePublicationRun[] CaptureRuns(TextDocument document, HighlightedLine highlight, int low, int high)
    {
        if (high <= low) return [];
        // Sections may nest. Apply outer sections before the more specific inner ones.
        var styles = new byte[high - low];
        foreach (var section in highlight.Sections)
        {
            var start = Math.Max(low, section.Offset);
            var end = Math.Min(high, section.Offset + section.Length);
            var style = Array.FindIndex(Palette, entry => entry.Name == section.Color.Name);
            if (start < end && style > 0) styles.AsSpan(start - low, end - start).Fill((byte)style);
        }

        var runs = new List<SourcePublicationRun>();
        for (var index = 0; index < styles.Length;)
        {
            var next = index + 1;
            while (next < styles.Length && styles[next] == styles[index]) next++;
            runs.Add(new(document.GetText(low + index, next - index), styles[index]));
            index = next;
        }
        return [.. runs];
    }

    internal static string HtmlFragment(SourcePublication source, bool numbered = false)
    {
        var html = new StringBuilder("<pre class=\"source\" style=\"font-family:Menlo,Consolas,monospace;white-space:pre-wrap;tab-size:4;color:#243247\"><code>");
        foreach (var line in source.Lines)
        {
            if (numbered)
                html.Append("<span class=\"line\" data-line=\"").Append(line.Number.ToString(CultureInfo.InvariantCulture)).Append("\">");
            foreach (var run in line.Runs)
            {
                var encoded = WebUtility.HtmlEncode(run.Text);
                if (run.Style == 0) html.Append(encoded);
                else
                {
                    var entry = Palette[run.Style];
                    html.Append("<span style=\"color:#").Append(entry.Hex);
                    if (entry.Bold) html.Append(";font-weight:bold");
                    html.Append("\">").Append(encoded).Append("</span>");
                }
            }
            if (numbered) html.Append("</span>");
            if (line.BreakAfter) html.Append('\n');
        }
        return html.Append("</code></pre>").ToString();
    }

    internal static string HtmlDocument(SourcePublication source) => $$"""
        <!DOCTYPE html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'">
        <title>{{WebUtility.HtmlEncode(source.Title)}}</title>
        <style>
        body { margin: 0; padding: 32px; background: #e8eef6; color: #243247; font: 15px sans-serif; }
        main { max-width: 1040px; margin: auto; padding: 32px; background: #fff; }
        header { border-bottom: 1px solid #cdd6e3; padding-bottom: 16px; }
        .eyebrow { font-size: .8em; letter-spacing: .14em; font-weight: 700; color: #35558c; }
        h1 { font-size: 1.55em; overflow-wrap: anywhere; margin: .35em 0; }
        p { margin: .35em 0; }
        .screen-only { color: #546581; }
        .source { margin: 18px 0 0; line-height: 1.52; overflow-wrap: anywhere; }
        .line::before { content: attr(data-line); display: inline-block; width: 5ch; color: #52627c; user-select: none; }
        @media (max-width: 600px) { body, main { padding: 12px; } }
        @media print {
          @page { margin: 15mm; }
          body, main { background: #fff; padding: 0; }
          .screen-only { display: none; }
          .source { font-size: 9pt; }
          header { break-after: avoid; }
        }
        </style>
        </head>
        <body><main>
        <header><div class="eyebrow">POWERSHELL SOURCE</div><h1>{{WebUtility.HtmlEncode(source.Title)}}</h1>
        <p>{{WebUtility.HtmlEncode(source.Scope)}}</p><p class="screen-only">Use your browser's Print command to print or save a PDF.</p></header>
        {{HtmlFragment(source, numbered: true)}}
        </main></body></html>
        """;

    internal static string RichText(SourcePublication source)
    {
        var rtf = new StringBuilder(@"{\rtf1\ansi\uc1\deff0{\fonttbl{\f0\fmodern Courier New;}}{\colortbl;");
        foreach (var entry in Palette)
        {
            var rgb = Convert.ToInt32(entry.Hex, 16);
            rtf.Append(CultureInfo.InvariantCulture, $@"\red{rgb >> 16}\green{rgb >> 8 & 255}\blue{rgb & 255};");
        }
        rtf.Append(@"}\pard\plain\sa0\sb0\f0\fs22 ");
        foreach (var line in source.Lines)
        {
            foreach (var run in line.Runs)
            {
                rtf.Append(CultureInfo.InvariantCulture, $@"\cf{run.Style + 1}");
                rtf.Append(Palette[run.Style].Bold ? @"\b " : @"\b0 ");
                foreach (var ch in run.Text)
                {
                    if (ch is '\\' or '{' or '}') rtf.Append('\\').Append(ch);
                    else if (ch == '\t') rtf.Append(@"\tab ");
                    else if (ch < ' ' || ch > '~') rtf.Append(CultureInfo.InvariantCulture, $@"\u{unchecked((short)ch)}?");
                    else rtf.Append(ch);
                }
            }
            if (line.BreakAfter) rtf.Append(@"\par ");
        }
        return rtf.Append('}').ToString();
    }

    internal static byte[] WindowsClipboardHtml(string fragment)
    {
        const string format = "Version:1.0\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
        const string prefix = "<html><head><meta charset=\"utf-8\"></head><body><!--StartFragment-->";
        const string suffix = "<!--EndFragment--></body></html>";
        var htmlStart = string.Format(CultureInfo.InvariantCulture, format, 0, 0, 0, 0).Length;
        var fragmentStart = htmlStart + prefix.Length;
        var fragmentEnd = fragmentStart + Encoding.UTF8.GetByteCount(fragment);
        var header = string.Format(CultureInfo.InvariantCulture, format, htmlStart, fragmentEnd + suffix.Length, fragmentStart, fragmentEnd);
        return Encoding.UTF8.GetBytes(header + prefix + fragment + suffix + '\0');
    }
}
