using System.Xml;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

internal static class XmlOutlineIndexer
{
    private const int MaxCharacters = 2 * 1024 * 1024;
    private const int MaxElements = 4096;
    private const int MaxPath = 384;

    internal static (IReadOnlyList<XmlElementSpan> Elements, bool Limited) Read(string text, ConformanceLevel level)
    {
        if (text.Length > MaxCharacters) return ([], true);
        try
        {
            using var source = new StringReader(text);
            using var reader = XmlReader.Create(source, XmlPresentationService.CreateReaderSettings(level, MaxCharacters));
            var position = (IXmlLineInfo)reader;
            var lines = GetLineOffsets(text);
            var rows = new List<XmlElementSpan>();
            var openings = new Stack<(int Index, int Depth)>();
            var limited = false;
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    if (rows.Count == MaxElements)
                    {
                        limited = true;
                        continue;
                    }
                    var nameOffset = lines[position.LineNumber - 1] + position.LinePosition - 1;
                    var start = nameOffset - 1;
                    if (start < 0 || text[start] != '<') return ([], true);
                    var parent = openings.TryPeek(out var opening) ? rows[opening.Index].Path : string.Empty;
                    var path = $"{parent}/{reader.Name}";
                    if (path.Length > MaxPath) path = "..." + path[^(MaxPath - 3)..];
                    var key = SafeKey(reader.GetAttribute("id") ?? reader.GetAttribute("name"));
                    var empty = reader.IsEmptyElement;
                    if (!empty) openings.Push((rows.Count, reader.Depth));
                    var end = empty ? EndOfEmptyTag(text, nameOffset + reader.Name.Length) : start;
                    rows.Add(new(reader.Name, path, key, position.LineNumber, start, end, false));
                }
                else if (reader.NodeType == XmlNodeType.EndElement && openings.TryPeek(out var opening) && opening.Depth == reader.Depth)
                {
                    openings.Pop();
                    var nameOffset = lines[position.LineNumber - 1] + position.LinePosition - 1;
                    var closing = text.IndexOf('>', nameOffset + reader.Name.Length);
                    if (closing < 0) return ([], true);
                    var previous = rows[opening.Index];
                    rows[opening.Index] = previous with { End = closing + 1, CanFold = previous.Line < position.LineNumber };
                }
            }
            return (rows.AsReadOnly(), limited);
        }
        catch (XmlException)
        {
            // A captured document can legitimately contain a DTD. Show its text without resolving it again.
            return ([], true);
        }
    }

    private static int EndOfEmptyTag(string text, int offset)
    {
        char quote = '\0';
        for (var index = offset; index < text.Length; index++)
        {
            var character = text[index];
            if (quote != '\0')
            {
                if (quote == character) quote = '\0';
            }
            else if (character is '\'' or '"') quote = character;
            else if (character == '>') return index + 1;
        }
        return offset;
    }

    private static string? SafeKey(string? value) => string.IsNullOrEmpty(value) ? null :
        new string(value.Take(96).Select(character => char.IsControl(character) ? ' ' : character).ToArray());

    private static List<int> GetLineOffsets(string text)
    {
        var lines = new List<int> { 0 };
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] is not ('\r' or '\n')) continue;
            if (text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n') index++;
            lines.Add(index + 1);
        }
        return lines;
    }
}
