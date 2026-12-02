using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace PowerShellAnalyzer.App.ViewModels;

internal readonly record struct SourceTextEdit(int Offset, string Removed, string Inserted)
{
    public int OldEnd => Offset + Removed.Length;
    public int Delta => Inserted.Length - Removed.Length;

    public static SourceTextEdit Between(string oldText, string newText)
    {
        var start = 0;
        while (start < oldText.Length && start < newText.Length && oldText[start] == newText[start])
        {
            start++;
        }

        var oldEnd = oldText.Length;
        var newEnd = newText.Length;
        while (oldEnd > start && newEnd > start && oldText[oldEnd - 1] == newText[newEnd - 1])
        {
            oldEnd--;
            newEnd--;
        }

        return new(start, oldText[start..oldEnd], newText[start..newEnd]);
    }
}

internal sealed class TrackedSourceBreakpoint(DocumentTabViewModel document, SourceBreakpointAnchor anchor,
    SavedSourceBreakpointWitness? witness = null)
{
    public DocumentTabViewModel Document { get; set; } = document;
    public SourceBreakpointAnchor Anchor { get; set; } = anchor;
    // Moving an editor anchor does not approve a different disk version for a private launch.
    public SavedSourceBreakpointWitness? Witness { get; } = witness;
    public string? TargetPath => Document.SourcePath ?? Document.WorkingCopyPath;
}

internal sealed record SavedSourceBreakpointWitness(string Path, string TextHash, int Line)
{
    public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(text.AsSpan())));
}

internal sealed class SourceBreakpointAnchor
{
    private int _offset;
    private string _statement;
    private bool _requiresExplicitRebind;
    private string? _exactSource;
    private int _exactLine;

    private SourceBreakpointAnchor(int offset, int line, string statement)
    {
        _offset = offset;
        _statement = statement;
        Line = line;
    }

    public int? Line { get; private set; }
    public int Column { get; private init; }
    public int MarkerLength { get; private init; }
    public bool IsExactStatement => Column > 0;

    public static SourceBreakpointAnchor UnboundAfterReload()
    {
        var anchor = new SourceBreakpointAnchor(0, 0, string.Empty);
        anchor.SuppressAfterReload();
        return anchor;
    }

    public static SourceBreakpointAnchor? Create(string text, int line, int column = 0, int markerLength = 0)
    {
        foreach (var candidate in EnumerateLines(text))
        {
            if (candidate.Number != line)
            {
                continue;
            }

            var content = text.AsSpan(candidate.Start, candidate.End - candidate.Start);
            if (column > 0)
            {
                if (column > content.Length || char.IsWhiteSpace(content[column - 1])) return null;
                var remaining = content[(column - 1)..];
                if (markerLength == 0)
                {
                    markerLength = remaining.IndexOfAny(" \t;|(){}".AsSpan());
                    if (markerLength < 0) markerLength = remaining.Length;
                }
                return new(candidate.Start + column - 1, line, string.Empty)
                {
                    _exactSource = text, _exactLine = line, Column = column,
                    MarkerLength = Math.Clamp(markerLength, 1, Math.Min(32, remaining.Length))
                };
            }
            var statement = content.Trim();
            return statement.IsEmpty ? null : new(candidate.Start + content.Length - content.TrimStart().Length,
                line, statement.ToString());
        }
        return null;
    }

    public void Apply(string oldText, string newText, SourceTextEdit edit)
    {
        if (IsExactStatement)
        {
            // Only the reviewed buffer can arm this exact native position. Undo can restore it.
            Line = !_requiresExplicitRebind && newText == _exactSource ? _exactLine : null;
            return;
        }
        if (_requiresExplicitRebind)
        {
            return;
        }
        if (Line is null)
        {
            // Undo (or replacing a whole buffer) can restore the original statement, but
            // don't jump to a coincidentally identical line elsewhere in the document.
            if (edit.Offset <= _offset && edit.OldEnd >= _offset && TryRestore(newText, edit))
            {
                return;
            }

            _offset = Math.Clamp(MapOffset(edit, _offset), 0, newText.Length);
            return;
        }

        var original = FindLine(oldText, _offset);
        var originalEnd = original.Start + oldText.AsSpan(original.Start, original.End - original.Start).TrimEnd().Length;
        if (edit.Removed.Length > 0 && edit.Offset <= _offset && edit.OldEnd >= originalEnd)
        {
            _offset = edit.Offset;
            if (!TryRestore(newText, edit))
            {
                Line = null;
            }
            return;
        }

        _offset = Math.Clamp(MapOffset(edit, _offset), 0, newText.Length);
        var mapped = FindLine(newText, _offset);
        var current = newText.AsSpan(mapped.Start, mapped.End - mapped.Start);
        var trimmed = current.Trim();
        if (!trimmed.IsEmpty)
        {
            _offset = mapped.Start + current.Length - current.TrimStart().Length;
            Line = mapped.Number;
            _statement = trimmed.ToString();
        }
        else
        {
            Line = null;
        }
    }

    public void SuppressAfterReload()
    {
        _requiresExplicitRebind = true;
        Line = null;
    }

    private bool TryRestore(string text, SourceTextEdit edit)
    {
        if (edit.Inserted.Length == 0)
        {
            return false;
        }

        SourceLine? match = null;
        foreach (var line in EnumerateLines(text))
        {
            if (line.End <= edit.Offset)
            {
                continue;
            }
            if (line.Start >= edit.Offset + edit.Inserted.Length)
            {
                break;
            }

            if (text.AsSpan(line.Start, line.End - line.Start).Trim().Equals(_statement, StringComparison.Ordinal))
            {
                if (match is not null)
                {
                    return false;
                }
                match = line;
            }
        }

        if (match is not { } restored)
        {
            return false;
        }

        var content = text.AsSpan(restored.Start, restored.End - restored.Start);
        _offset = restored.Start + content.Length - content.TrimStart().Length;
        Line = restored.Number;
        return true;
    }

    private static int MapOffset(SourceTextEdit edit, int offset) => edit.OldEnd <= offset
        ? offset + edit.Delta
        : edit.Offset <= offset ? edit.Offset + edit.Inserted.Length : offset;

    private static SourceLine FindLine(string text, int offset) =>
        EnumerateLines(text).First(line => offset < line.Next || line.End == text.Length);

    private static IEnumerable<SourceLine> EnumerateLines(string text)
    {
        var start = 0;
        for (var number = 1; ; number++)
        {
            var end = start;
            while (end < text.Length && text[end] is not ('\r' or '\n'))
            {
                end++;
            }
            var next = end == text.Length ? end : end + (text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n' ? 2 : 1);
            yield return new(number, start, end, next);
            if (end == text.Length)
            {
                yield break;
            }
            start = next;
        }
    }

    private readonly record struct SourceLine(int Number, int Start, int End, int Next);
}
