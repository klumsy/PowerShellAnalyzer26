namespace PowerShellAnalyzer.Application.Services;

internal static class DocumentLineDiff
{
    private const int MatrixLimit = 1_000_000;

    internal sealed class Source
    {
        private readonly string _text;
        private readonly List<int> _offsets = [0];
        internal List<(string Text, string Ending)> Lines { get; } = [];

        internal Source(string text)
        {
            _text = text;
            for (var offset = 0; offset < text.Length;)
            {
                var length = text.AsSpan(offset).IndexOfAny('\r', '\n');
                if (length < 0)
                {
                    Lines.Add((text[offset..], "EOF"));
                    _offsets.Add(text.Length);
                    break;
                }
                var end = offset + length;
                var crlf = text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n';
                Lines.Add((text.Substring(offset, length), crlf ? "CRLF" : text[end] == '\r' ? "CR" : "LF"));
                offset = end + (crlf ? 2 : 1);
                _offsets.Add(offset);
            }
        }

        internal string Slice(int start, int end) => _text[_offsets[start].._offsets[end]];
    }

    internal readonly record struct Change(int Start, int End, int ReplacementStart, int ReplacementEnd);

    internal static List<Change>? Find(Source before, Source after, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var a = before.Lines;
        var b = after.Lines;
        var start = 0;
        while (start < a.Count && start < b.Count && a[start] == b[start]) start++;
        var aEnd = a.Count;
        var bEnd = b.Count;
        while (aEnd > start && bEnd > start && a[aEnd - 1] == b[bEnd - 1])
        {
            aEnd--;
            bEnd--;
        }

        var removals = aEnd - start;
        var additions = bEnd - start;
        if (removals == 0 || additions == 0)
            return removals == additions ? [] : [new(start, aEnd, start, bEnd)];

        var stride = additions + 1;
        if ((long)(removals + 1) * stride > MatrixLimit) return null;
        var lengths = new int[(removals + 1) * stride];
        for (var i = removals - 1; i >= 0; i--)
        {
            token.ThrowIfCancellationRequested();
            for (var j = additions - 1; j >= 0; j--)
            {
                var index = i * stride + j;
                lengths[index] = a[start + i] == b[start + j] ? lengths[index + stride + 1] + 1 :
                    Math.Max(lengths[index + stride], lengths[index + 1]);
            }
        }

        var changes = new List<Change>();
        int left = start, right = start, firstLeft = -1, firstRight = -1;
        while (left < aEnd || right < bEnd)
        {
            token.ThrowIfCancellationRequested();
            if (left < aEnd && right < bEnd && a[left] == b[right])
            {
                Flush();
                left++;
                right++;
            }
            else
            {
                if (firstLeft == -1) (firstLeft, firstRight) = (left, right);
                var index = (left - start) * stride + right - start;
                if (left < aEnd && (right == bEnd || lengths[index + stride] >= lengths[index + 1])) left++;
                else right++;
            }
        }
        Flush();
        return changes;

        void Flush()
        {
            if (firstLeft == -1) return;
            changes.Add(new(firstLeft, left, firstRight, right));
            firstLeft = -1;
        }
    }
}
