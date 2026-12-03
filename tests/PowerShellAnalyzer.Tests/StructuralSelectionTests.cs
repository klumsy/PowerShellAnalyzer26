using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class StructuralSelectionTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ParagraphSelectionSharesExecutionBoundariesWithoutRequiringRunnableText()
    {
        const string paragraph = "$report = @'\r\nHarbor\r\n\r\nFinal draft\n'@\r\n$report";
        var source = "'before'\n\n" + paragraph + "\r\n\r\n# Just a note\n\nWrite-Output )";
        var service = new ParagraphExecutionService();
        var select = await service.SelectAsync(source, 5, null, Token);
        var span = Assert.IsType<ScriptSelectionRange>(select);
        Assert.Equal(paragraph, source[span.Start..span.End]);
        Assert.Equal(paragraph, (await service.ResolveAsync(source, 5, null, Token)).ScriptText);
        Assert.Null(await service.SelectAsync(source, 9, null, Token));
        var note = Assert.IsType<ScriptSelectionRange>(await service.SelectAsync(source, 10, null, Token));
        Assert.Equal("# Just a note", source[note.Start..note.End]);
        Assert.Equal(ParagraphResolutionKind.None, (await service.ResolveAsync(source, 10, null, Token)).Kind);
        var broken = Assert.IsType<ScriptSelectionRange>(await service.SelectAsync(source, 12, null, Token));
        Assert.Equal("Write-Output )", source[broken.Start..broken.End]);
        Assert.Equal(ParagraphResolutionKind.Invalid, (await service.ResolveAsync(source, 12, null, Token)).Kind);
    }

    [Fact]
    public async Task ExpansionWalksFromInterpolationThroughPipelineAndRealRegionInExactOffsets()
    {
        const string pipeline = "Write-Output \"$($ship.ToUpper()) at berth\" | Select-Object -First 1";
        var region = "#region @1 Harbor report\r\n" + pipeline + "\r\n#endregion";
        var source = region + "\r\n\r\n'elsewhere'\n";
        var caret = source.IndexOf("$ship", StringComparison.Ordinal) + 3;
        var seed = new ScriptSelectionRange(caret, caret);
        var ranges = await new PowerShellScriptParseService().GetSelectionExpansionAsync(source, seed, Token);
        var pieces = ranges.Select(range => source[range.Start..range.End]).ToArray();
        Assert.Equal("$ship", pieces[0]);
        Assert.Contains("$ship.ToUpper()", pieces);
        Assert.Contains(pipeline, pieces);
        Assert.Contains(region, pieces);
        Assert.Equal(source, pieces[^1]);
        foreach (var span in ranges)
        {
            Assert.True(span.Contains(seed) && span.Length > seed.Length);
            seed = span;
        }

        const string literal = "@'\n#region @9 Not code\n$fake\n#endregion\n'@";
        var literalCaret = literal.IndexOf("$fake", StringComparison.Ordinal) + 2;
        var literalRanges = await new PowerShellScriptParseService().GetSelectionExpansionAsync(literal, new(literalCaret, literalCaret), Token);
        Assert.Equal(new ScriptSelectionRange(0, literal.Length), Assert.Single(literalRanges));
    }

    [Fact]
    public async Task BothSelectionModesReadSourceWithDependenciesWithoutLoadingThem()
    {
        var folder = Directory.CreateTempSubdirectory("psa-editor-selection-");
        try
        {
            var module = Path.Combine(folder.FullName, "SelectionProbe.psm1");
            var marker = Path.Combine(folder.FullName, "module-ran.txt");
            await File.WriteAllTextAsync(module, "Set-Content (Join-Path $PSScriptRoot 'module-ran.txt') 'loaded'", Token);
            var source = "using module '" + module.Replace("'", "''", StringComparison.Ordinal) + "'\r\n\r\nWrite-Output 'sample'";
            var service = new ParagraphExecutionService();
            var declaration = Assert.IsType<ScriptSelectionRange>(await service.SelectAsync(source, 1, null, Token));
            Assert.Equal(source[..source.IndexOf('\r')], source[declaration.Start..declaration.End]);
            var caret = source.IndexOf("sample", StringComparison.Ordinal);
            var parts = await new PowerShellScriptParseService().GetSelectionExpansionAsync(source, new(caret, caret), Token);
            Assert.Equal("'sample'", source[parts[0].Start..parts[0].End]);
            Assert.False(File.Exists(marker));
            Assert.Equal(ParagraphResolutionKind.NeedsParse, (await service.ResolveAsync(source, 3, null, Token)).Kind);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public async Task MalformedSiblingDoesNotBecomeASyntheticStructuralNode()
    {
        const string source = "Write-Output )\n\n$value = 42\n";
        var caret = source.IndexOf("value", StringComparison.Ordinal);
        var parser = new PowerShellScriptParseService();
        var parts = (await parser.GetSelectionExpansionAsync(source, new(caret, caret), Token))
            .Select(span => source[span.Start..span.End]).ToArray();
        Assert.Equal(new[] { "$value", "$value = 42", source }, parts);

        var atEnd = await parser.GetSelectionExpansionAsync(source, new(source.Length, source.Length), Token);
        Assert.Equal(new ScriptSelectionRange(0, source.Length), Assert.Single(atEnd));
    }
}
