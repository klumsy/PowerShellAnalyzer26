using System.Text;

namespace PowerShellAnalyzer.Application.Models;

public sealed class TracepointMessageTemplate
{
    public const int MaxLength = 512;
    private readonly Segment[] _segments;

    private TracepointMessageTemplate(Segment[] segments) => _segments = segments;

    public static bool TryCreate(string message, int captureCount, out TracepointMessageTemplate? template, out string? error)
    {
        template = null;
        error = null;
        if (message.Length > MaxLength)
        {
            error = $"The tracepoint message cannot exceed {MaxLength} characters.";
            return false;
        }

        var segments = new List<Segment>();
        var literal = new StringBuilder();
        for (var position = 0; position < message.Length;)
        {
            var character = message[position++];
            if (character is not ('{' or '}'))
            {
                literal.Append(character);
                continue;
            }
            if (position < message.Length && message[position] == character)
            {
                literal.Append(character);
                position++;
                continue;
            }
            if (character == '}' || position >= message.Length || !char.IsAsciiDigit(message[position]))
            {
                error = "Use {0}, {1}, and so on for captures. Double braces to log literal braces.";
                return false;
            }
            var index = message[position++] - '0';
            if (index != 0 && position < message.Length && char.IsAsciiDigit(message[position]))
                index = 10 * index + message[position++] - '0';
            if (position >= message.Length || message[position++] != '}')
            {
                error = "A capture placeholder must be a plain index such as {0}, without alignment or format specifiers.";
                return false;
            }
            if (index >= captureCount)
            {
                error = $"Placeholder {{{index}}} has no matching capture. The first capture is {{0}}.";
                return false;
            }
            FlushLiteral();
            segments.Add(new(null, index));
        }
        FlushLiteral();
        template = new(segments.ToArray());
        return true;

        void FlushLiteral()
        {
            if (literal.Length == 0) return;
            segments.Add(new(literal.ToString(), -1));
            literal.Clear();
        }
    }

    public string Render(IReadOnlyList<TracepointValue> captures)
    {
        var builder = new StringBuilder();
        foreach (var segment in _segments)
        {
            var text = segment.Text ?? (segment.Index < captures.Count ? captures[segment.Index].DisplayValue : "<unavailable>");
            var room = MaxLength - builder.Length;
            var length = Math.Min(room, text.Length);
            if (length > 0 && length < text.Length && char.IsSurrogatePair(text, length - 1)) length--;
            builder.Append(text.AsSpan(0, length));
            if (length < text.Length || builder.Length == MaxLength) break;
        }
        return builder.ToString();
    }

    private readonly record struct Segment(string? Text, int Index);
}
