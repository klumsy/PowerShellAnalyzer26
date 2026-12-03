using System.Buffers;
using System.Text;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Infrastructure;

internal static class WorkspaceDocumentCodec
{
    internal static async Task<(StreamReader Reader, WorkspaceTextEncoding Encoding)> OpenReaderAsync(Stream stream, CancellationToken token)
    {
        var signature = new byte[4];
        var read = await stream.ReadAtLeastAsync(signature.AsMemory(), signature.Length, false, token).ConfigureAwait(false);
        var (kind, preambleLength) = Detect(signature.AsSpan(0, read));
        stream.Position = preambleLength;
        // Consume exactly one preamble. A second U+FEFF is part of the document.
        return (new StreamReader(stream, EncodingFor(kind, emitPreamble: false), detectEncodingFromByteOrderMarks: false, leaveOpen: true), kind);
    }

    private static (WorkspaceTextEncoding Encoding, int Bytes) Detect(ReadOnlySpan<byte> bytes) => bytes switch
    {
        [0xFF, 0xFE, 0, 0, ..] => (WorkspaceTextEncoding.Utf32LittleEndian, 4),
        [0, 0, 0xFE, 0xFF, ..] => (WorkspaceTextEncoding.Utf32BigEndian, 4),
        [0xEF, 0xBB, 0xBF, ..] => (WorkspaceTextEncoding.Utf8Bom, 3),
        [0xFF, 0xFE, ..] => (WorkspaceTextEncoding.Utf16LittleEndian, 2),
        [0xFE, 0xFF, ..] => (WorkspaceTextEncoding.Utf16BigEndian, 2),
        _ => (WorkspaceTextEncoding.Utf8, 0)
    };

    internal static WorkspaceDocumentText Decode(ReadOnlySpan<byte> bytes)
    {
        var (kind, preambleLength) = Detect(bytes);
        return new(EncodingFor(kind, emitPreamble: false).GetString(bytes[preambleLength..]), kind);
    }

    internal static Encoding EncodingFor(WorkspaceTextEncoding kind, bool emitPreamble) => kind switch
    {
        WorkspaceTextEncoding.Utf8 => new UTF8Encoding(false, true),
        WorkspaceTextEncoding.Utf8Bom => new UTF8Encoding(emitPreamble, true),
        WorkspaceTextEncoding.Utf16LittleEndian => new UnicodeEncoding(false, emitPreamble, true),
        WorkspaceTextEncoding.Utf16BigEndian => new UnicodeEncoding(true, emitPreamble, true),
        WorkspaceTextEncoding.Utf32LittleEndian => new UTF32Encoding(false, emitPreamble, true),
        WorkspaceTextEncoding.Utf32BigEndian => new UTF32Encoding(true, emitPreamble, true),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    internal static Encoding ValidateForWrite(WorkspaceDocumentText document)
    {
        // UTF-16 LE followed by NUL is indistinguishable from the longer UTF-32 LE preamble.
        if (document.EncodingForWrite == WorkspaceTextEncoding.Utf16LittleEndian && document.Text.StartsWith('\0'))
            throw new ArgumentException("This UTF-16 LE document begins with NUL and cannot be saved unambiguously.");

        var encoding = EncodingFor(document.EncodingForWrite, emitPreamble: true);
        encoding.GetByteCount(document.Text); // Detect invalid UTF-16 before opening a destination for writing.
        return encoding;
    }

    internal static async Task<WorkspaceTextEncoding?> MatchAsync(Stream stream, WorkspaceDocumentText expected, CancellationToken token)
    {
        var (reader, encoding) = await OpenReaderAsync(stream, token).ConfigureAwait(false);
        using (reader)
        {
            if (expected.Encoding is { } baseline && baseline != encoding) return null;
            const int bufferSize = 4096;
            var buffer = ArrayPool<char>.Shared.Rent(bufferSize);
            try
            {
                var offset = 0;
                while (offset < expected.Text.Length)
                {
                    var count = await reader.ReadAsync(buffer.AsMemory(0, Math.Min(bufferSize, expected.Text.Length - offset)), token)
                        .ConfigureAwait(false);
                    if (count == 0 || !buffer.AsSpan(0, count).SequenceEqual(expected.Text.AsSpan(offset, count))) return null;
                    offset += count;
                }
                return await reader.ReadAsync(buffer.AsMemory(0, 1), token).ConfigureAwait(false) == 0 ? encoding : null;
            }
            finally
            {
                ArrayPool<char>.Shared.Return(buffer, clearArray: true);
            }
        }
    }
}
