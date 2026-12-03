using System.Text;

namespace PowerShellAnalyzer.App.ViewModels;

internal sealed class StockXmlOutputStream(int characterLimit = 8 * 1024 * 1024)
{
    private const string Declaration = """<?xml version="1.0" encoding="utf-8"?>""";
    private const string RootStart = "<Objects>";
    private const string RootEnd = "</Objects>";
    private State _state;
    private StringBuilder? _parts;

    internal bool IsActive => _state != State.Waiting;
    internal bool HasOpenRoot => _state == State.Objects;

    internal static bool IsDeclaration(string text) => text.Length <= 256 && text.AsSpan().Trim().SequenceEqual(Declaration);

    internal bool TryAppend(string? text, out Capture? completed)
    {
        completed = null;
        if (text is null)
        {
            Reset();
            return false;
        }

        var line = text.AsSpan().Trim();
        if (line.SequenceEqual(Declaration))
        {
            _state = State.Declaration;
            _parts = new();
        }
        else if (_state == State.Declaration && line.SequenceEqual(RootStart))
        {
            _state = State.Objects;
        }
        else if (_state != State.Objects || !line.SequenceEqual(RootEnd) && !IsObjectRecord(line))
        {
            Reset();
            return false;
        }

        if (_parts is { } parts)
        {
            if (text.Length > characterLimit - parts.Length - Environment.NewLine.Length)
                _parts = null;
            else
                parts.AppendLine(text);
        }

        if (line.SequenceEqual(RootEnd))
        {
            completed = new(_parts);
            Reset();
        }
        return true;
    }

    internal void Reset()
    {
        _state = State.Waiting;
        _parts = null;
    }

    private static bool IsObjectRecord(ReadOnlySpan<char> text) =>
        text.Length > 7 && text.StartsWith("<Object", StringComparison.Ordinal) &&
        text[7] is '>' or '/' or ' ' or '\t' or '\r' or '\n' &&
        (text.EndsWith("</Object>", StringComparison.Ordinal) ||
            text.EndsWith("/>", StringComparison.Ordinal) && text.IndexOf('>') == text.Length - 1);

    // Take ownership of the completed buffer without materializing the string on the dispatcher.
    internal sealed record Capture(StringBuilder? Buffer);
    private enum State { Waiting, Declaration, Objects }
}
