using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ParagraphExecutionServiceTests
{
    [Theory]
    [InlineData("$report = @'\r\nfirst\r\n\r\nlast\r\n'@\r\n$report", 3)]
    [InlineData("'first' |\n\n    ForEach-Object { $_.ToUpperInvariant() }", 2)]
    [InlineData("<#!\n\ncomment only separator\n#>\nGet-Date", 3)]
    public async Task KeepsLiteralPipelineAndCommentLineBoundaries(string paragraph, int relativeLine)
    {
        var source = "'outside'\r\n\r\n" + paragraph + "\r\n\r\n'outside'";
        var token = TestContext.Current.CancellationToken;
        var native = await new PowerShellScriptParseService().ParseAsync(source, token);
        Assert.Empty(native.Issues);
        Assert.NotNull(native.ParagraphLayout);
        var service = new ParagraphExecutionService();

        foreach (var layout in new[] { null, native.ParagraphLayout })
        {
            var result = await service.ResolveAsync(source, relativeLine + 2, layout, token);
            Assert.Equal(ParagraphResolutionKind.Ready, result.Kind);
            Assert.Equal(paragraph, result.ScriptText);
        }
    }

    [Fact]
    public async Task UnrelatedParseErrorsDoNotJoinParagraphsOrPermitTheBrokenOne()
    {
        const string source = "'ready'\n\nforeach ($site in @('South')) {\n\n    $site";
        var token = TestContext.Current.CancellationToken;
        var service = new ParagraphExecutionService();
        Assert.Equal(new(ParagraphResolutionKind.Ready, "'ready'"), await service.ResolveAsync(source, 1, null, token));
        Assert.Equal(ParagraphResolutionKind.None, (await service.ResolveAsync(source, 2, null, token)).Kind);
        Assert.Equal(ParagraphResolutionKind.Invalid, (await service.ResolveAsync(source, 5, null, token)).Kind);
    }

    [Fact]
    public async Task DiscoverySensitiveDraftUsesAnExistingParseInsteadOfDiscoveryOnTheShortcut()
    {
        const string source = "#requires -Version 7\n\n'covered'";
        var token = TestContext.Current.CancellationToken;
        var service = new ParagraphExecutionService();
        Assert.Equal(ParagraphResolutionKind.NeedsParse, (await service.ResolveAsync(source, 3, null, token)).Kind);
        var native = await new PowerShellScriptParseService().ParseAsync(source, token);
        Assert.Equal(new(ParagraphResolutionKind.Ready, "'covered'"), await service.ResolveAsync(source, 3, native.ParagraphLayout, token));
    }
}
