using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Headless.XUnit;
using PowerShellAnalyzer.App.Editor;

namespace PowerShellAnalyzer.Tests;

public sealed class SourcePublicationTests
{
    [AvaloniaFact]
    public async Task SelectionKeepsTheExactTextAndOriginalSyntaxContextWithoutPublishingAdjacentSource()
    {
        const string full = "# Private prefix\r\n@'\r\n  <script>alert('inert')</script>\r\n  $literal & brace { \r\n'@\r\n# Private suffix";
        var start = full.IndexOf('<');
        var end = full.IndexOf("'@", StringComparison.Ordinal);
        var token = TestContext.Current.CancellationToken;
        var publication = await Task.Run(() => SourcePublisher.Prepare(new("<tag>.ps1", full, true, start, end - start), token), token);
        Assert.Equal(full[start..end], publication.Text);
        Assert.Equal(new[] { 3, 4 }, publication.Lines.Select(line => line.Number));
        Assert.All(publication.Lines.SelectMany(line => line.Runs), run => Assert.Equal("String", SourcePublisher.Palette[run.Style].Name));
        var html = SourcePublisher.HtmlDocument(publication);
        Assert.Contains("<title>&lt;tag&gt;.ps1</title>", html);
        Assert.Contains("Selection, lines 3 to 4 / Includes unsaved edits", html);
        Assert.Contains("data-line=\"3\"", html);
        Assert.Contains("Content-Security-Policy", html);
        Assert.Contains("default-src 'none'", html);
        Assert.Contains("@media print", html);
        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("Private", html);
        var fragment = SourcePublisher.HtmlFragment(publication);
        Assert.Equal(publication.Text.ReplaceLineEndings("\n"), WebUtility.HtmlDecode(Regex.Replace(fragment, "<[^>]+>", "")));
        Assert.DoesNotContain("data-line", fragment);
    }

    [AvaloniaFact]
    public async Task CancellationAndOversizedSnapshotsAreRejectedInsteadOfTruncated()
    {
        var token = TestContext.Current.CancellationToken;
        var request = new SourcePublicationRequest("limit.ps1", new string('a', SourcePublisher.PublicationLimit + 1), false);
        Assert.Throws<InvalidDataException>(() => SourcePublisher.Prepare(request, token));
        var selected = await Task.Run(() => SourcePublisher.Prepare(request with { Start = 1, Length = 3 }, token), token);
        Assert.Equal("aaa", selected.Text);
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        Assert.Throws<OperationCanceledException>(() => SourcePublisher.Prepare(new("canceled.ps1", "", false), canceled.Token));
    }

    [Fact]
    public void RichTextEscapesControlSyntaxAndUsesSignedUtf16Units()
    {
        const string literal = "`t\t{c:\\path} \u0153\U0001F9ED";
        var source = new SourcePublication("test", "Document", literal, [new(1, [new(literal, 2)], true)]);
        var rtf = SourcePublisher.RichText(source);
        Assert.StartsWith(@"{\rtf1\ansi\uc1", rtf);
        Assert.Contains(@"\cf3\b `t\tab \{c:\\path\} \u339?\u-10178?\u-8723?", rtf);
        Assert.EndsWith(@"\par }", rtf);
        Assert.All(rtf, ch => Assert.InRange(ch, ' ', '~'));
    }

    [Fact]
    public void WindowsClipboardOffsetsAreUtf8BytesIncludingUnicodeAndExcludeTerminatingNul()
    {
        const string fragment = "<pre>North \u0153 \U0001F9ED</pre>";
        var bytes = SourcePublisher.WindowsClipboardHtml(fragment);
        var payload = Encoding.UTF8.GetString(bytes);
        Assert.Equal(fragment, Encoding.UTF8.GetString(bytes[Offset("StartFragment")..Offset("EndFragment")]));
        Assert.Equal(bytes.Length - 1, Offset("EndHTML"));
        Assert.Equal(0, bytes[^1]);
        var document = Encoding.UTF8.GetString(bytes[Offset("StartHTML")..Offset("EndHTML")]);
        Assert.StartsWith("<html>", document);
        Assert.Contains("<!--StartFragment-->" + fragment + "<!--EndFragment-->", document);

        int Offset(string name) => int.Parse(Regex.Match(payload, $"(?m)^{name}:([0-9]+)").Groups[1].Value);
    }

    [Fact]
    public async Task BrowserPreviewIsPrivateAndExclusiveAndRemovedWithItsOwner()
    {
        var token = TestContext.Current.CancellationToken;
        string path;
        using (var files = new SourcePublicationFiles())
        {
            path = await files.WritePrintPreviewAsync("first text", token);
            Assert.EndsWith(".html", path);
            await Assert.ThrowsAsync<IOException>(() => SourcePublicationFiles.WriteNewAsync(path, "wrong text", token));
            Assert.Equal("first text", await File.ReadAllTextAsync(path, token));
            if (!OperatingSystem.IsWindows())
            {
                var outsideOwner = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
                Assert.Equal(0, (int)(File.GetUnixFileMode(path) & outsideOwner));
                Assert.Equal(0, (int)(File.GetUnixFileMode(Path.GetDirectoryName(path)!) & outsideOwner));
            }
        }
        Assert.False(File.Exists(path));
        Assert.False(Directory.Exists(Path.GetDirectoryName(path)));
    }

    [Fact]
    public async Task RetiredHtmlWriteDoesNotLeaveANewFileAfterFlushing()
    {
        var folder = Directory.CreateTempSubdirectory("psa-canceled-export-");
        var path = Path.Combine(folder.FullName, "retired.html");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SourcePublicationFiles.WriteNewAsync(path, async (writer, token) =>
            {
                await writer.WriteAsync("<p>captured HTML</p>".AsMemory(), token);
                lifetime.Cancel();
            }, lifetime.Token, emitUtf8Bom: true));
            Assert.False(File.Exists(path));
        }
        finally { folder.Delete(recursive: true); }
    }
}
