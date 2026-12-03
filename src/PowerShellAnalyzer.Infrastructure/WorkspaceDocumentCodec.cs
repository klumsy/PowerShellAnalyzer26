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
        // Replay bytes already read instead of rewinding a possibly buffered handle at EOF.
        // Consume exactly one preamble. A second U+FEFF is part of the document.
        var content = new PrefixedReadStream(signature.AsMemory(preambleLength, read - preambleLength), stream);
        return (new StreamReader(content, EncodingFor(kind, emitPreamble: false), detectEncodingFromByteOrderMarks: false), kind);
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

    // The owner retains the underlying handle for conditional comparison followed by writing.
    private sealed class PrefixedReadStream(ReadOnlyMemory<byte> prefix, Stream rest) : Stream
    {
        private ReadOnlyMemory<byte> _prefix = prefix;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer) => _prefix.IsEmpty ? rest.Read(buffer) : CopyPrefix(buffer);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return _prefix.IsEmpty ? rest.ReadAsync(buffer, cancellationToken) : ValueTask.FromResult(CopyPrefix(buffer.Span));
        }

        private int CopyPrefix(Span<byte> destination)
        {
            var count = Math.Min(_prefix.Length, destination.Length);
            _prefix.Span[..count].CopyTo(destination);
            _prefix = _prefix[count..];
            return count;
        }
    }
}
