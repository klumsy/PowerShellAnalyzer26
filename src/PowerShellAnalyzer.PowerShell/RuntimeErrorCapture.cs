using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal sealed class RuntimeErrorCapture(string? wrapperText, int bodyStart, string? userText, string? editorPath)
{
    private const int LineLimit = 512;
    private int _count;

    internal RuntimeErrorSnapshot? Capture(ErrorRecord? error, string message)
    {
        if (error is null || Interlocked.Increment(ref _count) > RuntimeErrorSnapshot.CaptureLimit) return null;
        var invocation = error.InvocationInfo;
        return new(Bound(message, 2048), Bound(error.FullyQualifiedErrorId, 512),
            error.CategoryInfo.Category.ToString(), Bound(error.Exception.GetType().FullName, 512),
            Bound(invocation?.InvocationName, 512), Bound(error.ScriptStackTrace, 4096), ReadSource(invocation));
    }

    private RuntimeErrorSource? ReadSource(InvocationInfo? invocation)
    {
        if (invocation is not { ScriptLineNumber: > 0, OffsetInLine: > 0, Line.Length: > 0 }) return null;
        var native = OwnedDebuggerNativeContext.GetSequencePoint(invocation);
        var source = native?.StartScriptPosition.GetFullScript();
        if (wrapperText is not null && string.Equals(wrapperText, source, StringComparison.Ordinal))
        {
            // Generated invocation scaffolding is not the script. Only map offsets in the exact embedded user body.
            var offset = native!.StartOffset - bodyStart;
            return userText is not null && (uint)offset < (uint)userText.Length
                ? ReadEmbeddedLine(userText, offset, LocalPath(editorPath)) : null;
        }

        var line = invocation.Line.AsSpan().TrimEnd("\r\n".AsSpan());
        var path = LocalPath(invocation.ScriptName);
        var fingerprint = path is not null && native is not null && native.File == path &&
            native.StartLineNumber == invocation.ScriptLineNumber && native.StartColumnNumber == invocation.OffsetInLine
            ? RuntimeErrorSource.Fingerprint(source) : null;
        // A position without native provenance in a generated wrapper must not show a host line.
        if (native is null && path is null && wrapperText is not null) return null;
        return BoundLine(path, invocation.ScriptLineNumber, invocation.OffsetInLine, line, fingerprint);
    }

    private static RuntimeErrorSource? ReadEmbeddedLine(string text, int offset, string? path)
    {
        var start = 0;
        var lineNumber = 1;
        var content = text.AsSpan();
        for (var end = content.IndexOfAny('\r', '\n'); end >= 0 && start + end < offset;
            end = content.IndexOfAny('\r', '\n'))
        {
            var next = content[end..].StartsWith("\r\n") ? end + 2 : end + 1;
            start += next;
            lineNumber++;
            content = content[next..];
        }
        var lineEnd = content.IndexOfAny('\r', '\n');
        if (lineEnd >= 0) content = content[..lineEnd];
        return BoundLine(path, lineNumber, offset - start + 1, content, path is null ? null : RuntimeErrorSource.Fingerprint(text));
    }

    private static RuntimeErrorSource? BoundLine(string? path, int number, int column, ReadOnlySpan<char> line, string? fingerprint)
    {
        var offset = column - 1;
        if (offset < 0) return null;
        if (line.IsEmpty || offset > line.Length || line.IndexOfAny('\r', '\n') >= 0) return null;

        var start = Math.Clamp(offset - LineLimit / 3, 0, Math.Max(0, line.Length - LineLimit));
        var end = Math.Min(line.Length, start + LineLimit);
        if (start > 0 && char.IsLowSurrogate(line[start])) start++;
        if (end < line.Length && char.IsLowSurrogate(line[end])) end--;
        if (offset < start || offset > end) return null;

        return new(path, number, column, line[start..end].ToString(),
            start + 1, start > 0 || end < line.Length, fingerprint);
    }

    private static string? LocalPath(string? path) =>
        path is { Length: > 0 and <= 4096 } && Path.IsPathFullyQualified(path) ? path : null;

    private static string Bound(string? text, int length)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        if (text.Length <= length) return text;
        var end = length - 3;
        if (char.IsHighSurrogate(text[end - 1])) end--;
        return string.Concat(text.AsSpan(0, end), "...");
    }
}
