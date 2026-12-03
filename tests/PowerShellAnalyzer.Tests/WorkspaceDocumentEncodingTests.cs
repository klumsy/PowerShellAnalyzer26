using System.Text;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceDocumentEncodingTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("psa-source-encoding-");
    private readonly WorkspaceFileService _files = new();
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(WorkspaceTextEncoding.Utf8)]
    [InlineData(WorkspaceTextEncoding.Utf8Bom)]
    [InlineData(WorkspaceTextEncoding.Utf16LittleEndian)]
    [InlineData(WorkspaceTextEncoding.Utf16BigEndian)]
    [InlineData(WorkspaceTextEncoding.Utf32LittleEndian)]
    [InlineData(WorkspaceTextEncoding.Utf32BigEndian)]
    public async Task OpenSaveAndSaveAsPreserveExactBytesAndLineEndings(WorkspaceTextEncoding kind)
    {
        var encoding = MakeEncoding(kind);
        var path = Path.Combine(_root.FullName, "original.ps1");
        const string original = "# d\u00e9part\r\n'station'\n# \U0001f642\r";
        await File.WriteAllBytesAsync(path, Bytes(encoding, original), Token);
        var baseline = await _files.ReadDocumentTextAsync(path, Token);
        Assert.Equal(new WorkspaceDocumentText(original, kind), baseline);
        Assert.Equal(baseline, await _files.ReadDocumentTextWithinLimitAsync(path, original.Length, Token));
        Assert.Null(await _files.ReadDocumentTextWithinLimitAsync(path, original.Length - 1, Token));

        const string changed = "# pass\u00e9\r\n'\U0001f642'\n";
        var saved = await _files.WriteExistingDocumentIfUnchangedAsync(path, baseline, changed, Token);
        Assert.Equal(new WorkspaceDocumentWriteResult(WorkspaceFileWriteResult.Saved, kind), saved);
        Assert.Equal(Bytes(encoding, changed), await File.ReadAllBytesAsync(path, Token));

        var copy = Path.Combine(_root.FullName, "copy.ps1");
        await _files.WriteDocumentTextAsync(copy, new(changed, kind), createNew: true, Token);
        Assert.Equal(Bytes(encoding, changed), await File.ReadAllBytesAsync(copy, Token));
        Assert.Equal(new WorkspaceDocumentText(changed, kind), await _files.ReadDocumentTextAsync(copy, Token));
        Assert.Equal(saved, await _files.WriteExistingDocumentIfUnchangedAsync(path, new(changed, kind), string.Empty, Token));
        Assert.Equal(encoding.GetPreamble(), await File.ReadAllBytesAsync(path, Token));
    }

    [Fact]
    public async Task ReencodingOnDiskIsAConflictEvenWhenEveryCharacterMatches()
    {
        var path = Path.Combine(_root.FullName, "conflict.ps1");
        const string text = "# station\r\n";
        await File.WriteAllBytesAsync(path, Bytes(Encoding.Unicode, text), Token);
        var baseline = await _files.ReadDocumentTextAsync(path, Token);
        var changedBytes = Bytes(new UTF8Encoding(true), text);
        await File.WriteAllBytesAsync(path, changedBytes, Token);
        Assert.Equal(OpenDocumentDiskState.Changed, await _files.ReadOpenDocumentDiskStateAsync(path, baseline, Token));
        Assert.Equal(WorkspaceFileWriteResult.Changed,
            (await _files.WriteExistingDocumentIfUnchangedAsync(path, baseline, "# local", Token)).Result);
        Assert.Equal(changedBytes, await File.ReadAllBytesAsync(path, Token));
    }

    [Theory]
    [InlineData("", WorkspaceTextEncoding.Utf8)]
    [InlineData("1", WorkspaceTextEncoding.Utf8)]
    [InlineData("42", WorkspaceTextEncoding.Utf8)]
    [InlineData("# x", WorkspaceTextEncoding.Utf8)]
    [InlineData("#\U0001f642", WorkspaceTextEncoding.Utf8)]
    [InlineData("\u0001\u0000\u0002", WorkspaceTextEncoding.Utf8)]
    [InlineData("", WorkspaceTextEncoding.Utf8Bom)]
    [InlineData("1", WorkspaceTextEncoding.Utf8Bom)]
    [InlineData("\u00e9", WorkspaceTextEncoding.Utf8Bom)]
    [InlineData("", WorkspaceTextEncoding.Utf16LittleEndian)]
    [InlineData("", WorkspaceTextEncoding.Utf16BigEndian)]
    [InlineData("1", WorkspaceTextEncoding.Utf16LittleEndian)]
    [InlineData("1", WorkspaceTextEncoding.Utf16BigEndian)]
    [InlineData("", WorkspaceTextEncoding.Utf32LittleEndian)]
    [InlineData("", WorkspaceTextEncoding.Utf32BigEndian)]
    public async Task SignatureProbeDoesNotLoseShortDocumentsAtEof(string text, WorkspaceTextEncoding kind)
    {
        var path = Path.Combine(_root.FullName, "short.ps1");
        var encoding = MakeEncoding(kind);
        var baseline = new WorkspaceDocumentText(text, kind);
        await File.WriteAllBytesAsync(path, Bytes(encoding, text), Token);
        Assert.Equal(baseline, await _files.ReadDocumentTextAsync(path, Token));
        Assert.Equal(baseline, await _files.ReadDocumentTextWithinLimitAsync(path, text.Length, Token));
        if (text.Length > 0) Assert.Null(await _files.ReadDocumentTextWithinLimitAsync(path, text.Length - 1, Token));
        Assert.Equal(OpenDocumentDiskState.Matches, await _files.ReadOpenDocumentDiskStateAsync(path, baseline, Token));
        var save = await _files.WriteExistingDocumentIfUnchangedAsync(path, baseline, "# saved\r\n", Token);
        Assert.Equal(WorkspaceFileWriteResult.Saved, save.Result);
        Assert.Equal(Bytes(encoding, "# saved\r\n"), await File.ReadAllBytesAsync(path, Token));
    }

    [Fact]
    public async Task EmptyBaselineDoesNotAuthorizeOverwritingAShortExternalEdit()
    {
        var path = Path.Combine(_root.FullName, "empty.ps1");
        await File.WriteAllTextAsync(path, string.Empty, Token);
        var baseline = await _files.ReadDocumentTextAsync(path, Token);
        await File.WriteAllTextAsync(path, "42", Token);
        Assert.Equal(OpenDocumentDiskState.Changed, await _files.ReadOpenDocumentDiskStateAsync(path, baseline, Token));
        var result = await _files.WriteExistingDocumentIfUnchangedAsync(path, baseline, "# do not overwrite", Token);
        Assert.Equal(WorkspaceFileWriteResult.Changed, result.Result);
        Assert.Equal("42", await File.ReadAllTextAsync(path, Token));
    }

    [Fact]
    public async Task InvalidTextIsNeverSilentlyDecodedOrWrittenOver()
    {
        var path = Path.Combine(_root.FullName, "invalid.ps1");
        var badUtf8 = new byte[] { 0xef, 0xbb, 0xbf, 0xc3, 0x28 };
        await File.WriteAllBytesAsync(path, badUtf8, Token);
        await Assert.ThrowsAsync<DecoderFallbackException>(() => _files.ReadDocumentTextAsync(path, Token));
        Assert.Equal(WorkspaceFileWriteResult.Changed,
            (await _files.WriteExistingDocumentIfUnchangedAsync(path, new("\ufffd("), "# local", Token)).Result);
        Assert.Equal(badUtf8, await File.ReadAllBytesAsync(path, Token));
        await Assert.ThrowsAsync<EncoderFallbackException>(() =>
            _files.WriteDocumentTextAsync(path, new("bad\ud800", WorkspaceTextEncoding.Utf16LittleEndian), createNew: false, Token));
        Assert.Equal(badUtf8, await File.ReadAllBytesAsync(path, Token));
    }

    [Fact]
    public async Task LiteralLeadingBomRoundTripsSeparatelyFromThePreamble()
    {
        var path = Path.Combine(_root.FullName, "literal.ps1");
        await File.WriteAllTextAsync(path, "# plain", Token);
        var baseline = await _files.ReadDocumentTextAsync(path, Token);
        const string edited = "\ufeff# literal";
        var saved = await _files.WriteExistingDocumentIfUnchangedAsync(path, baseline, edited, Token);
        Assert.Equal(new WorkspaceDocumentWriteResult(WorkspaceFileWriteResult.Saved, WorkspaceTextEncoding.Utf8Bom), saved);
        Assert.Equal(Bytes(new UTF8Encoding(true), edited), await File.ReadAllBytesAsync(path, Token));
        Assert.Equal(edited, (await _files.ReadDocumentTextAsync(path, Token)).Text);
    }

    private static byte[] Bytes(Encoding encoding, string text) => [.. encoding.GetPreamble(), .. encoding.GetBytes(text)];

    private static Encoding MakeEncoding(WorkspaceTextEncoding kind) => kind switch
    {
        WorkspaceTextEncoding.Utf8 => new UTF8Encoding(false),
        WorkspaceTextEncoding.Utf8Bom => new UTF8Encoding(true),
        WorkspaceTextEncoding.Utf16LittleEndian => Encoding.Unicode,
        WorkspaceTextEncoding.Utf16BigEndian => Encoding.BigEndianUnicode,
        WorkspaceTextEncoding.Utf32LittleEndian => Encoding.UTF32,
        WorkspaceTextEncoding.Utf32BigEndian => new UTF32Encoding(true, true),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    public void Dispose() => _root.Delete(recursive: true);
}
