using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class NamedArgumentCompletionTests
{
    [Theory]
    [InlineData("Get-PsaArraySpacing -Value Known,^# keep", true)]
    [InlineData("Get-PsaArraySpacing -Value Known, ^# keep", true)]
    [InlineData("Get-PsaArraySpacing -Value:Known,Other, ^<# keep #>", true)]
    [InlineData("Get-PsaArraySpacing Known,^2>&1", true)]
    [InlineData("Get-PsaArraySpacing -Value Known,^# keep\nTail", false)]
    [InlineData("Get-PsaArraySpacing -Value:Known, ^<# keep #> Tail", false)]
    [InlineData("Get-PsaArraySpacing -Value @{Name=},^# keep", false)]
    public async Task ArrayInsertionKeepsSafeNativeRowsAndRejectsOccupiedOrMalformedSlots(string marked, bool empty)
    {
        await using var session = new PowerShellSession("array-insertion-boundary");
        var token = TestContext.Current.CancellationToken;
        await InstallArrayBoundaryTabExpansionAsync(session, token);
        var caret = marked.IndexOf('^');
        var source = marked.Remove(caret, 1);
        var sdk = ReadNativeRows(session, source, caret);
        Assert.Equal(["Bare", "'quoted'", "Open,", "Escape`", "2"], sdk.Select(row => row.CompletionText));
        Assert.All(sdk, row => Assert.Equal((caret, 0), (row.ReplacementIndex, row.ReplacementLength)));
        var rows = await session.CompleteAsync(source, caret, token);
        Assert.Equal(rows, await session.CompleteEditorAsync(source, caret, token));
        Assert.Equal(sdk, rows.Select(row => row with { SeparateFollowingArgument = false, BlocksNamedArgumentInsertion = false }));

        var edit = new CommandTextEditService();
        foreach (var row in rows)
        {
            var blocked = !empty || row.CompletionText is "Open," or "Escape`";
            Assert.Equal(blocked, row.IsBlockedAtCaret(caret));
            if (blocked)
            {
                Assert.False(row.SeparateFollowingArgument);
                continue;
            }

            var padded = row.CompletionText is "Bare" or "2";
            Assert.Equal(padded, row.SeparateFollowingArgument);
            var accepted = edit.ApplyCompletion(source, row, caret);
            Assert.Equal(new(source.Insert(caret, row.CompletionText + (padded ? " " : "")),
                caret + row.CompletionText.Length), accepted);
            Parser.ParseInput(accepted.Text, out var tokens, out var errors);
            Assert.Empty(errors);
            var tail = Assert.Single(tokens, item => item.Kind is TokenKind.Comment or TokenKind.Redirection);
            Assert.StartsWith(tail.Text, source[caret..]);
        }
    }

    [Theory]
    [InlineData("Get-PsaArraySpacing -Value Known,'A^bc'-Name keep", true)]
    [InlineData("Get-PsaArraySpacing -Value: Known, 'A^bc'-Name keep", true)]
    [InlineData("Get-PsaArraySpacing Known,'A^bc'-Name keep", true)]
    [InlineData("Get-PsaArraySpacing -Value Known,Other,'A^bc'<# keep #>-Name keep", true)]
    [InlineData("Get-PsaArraySpacing -Value Known,'A^bc'# keep", true)]
    [InlineData("Get-PsaArraySpacing -Value Known,'A^bc'>outfile", true)]
    [InlineData("Get-PsaArraySpacing -Value:Known,'A^bc'2>&1", true)]
    [InlineData("Get-PsaArraySpacing -Value Known,'A^bc' -Name keep", false)]
    [InlineData("Get-PsaArraySpacing -Value Known,'A^bc'| Out-String", false)]
    [InlineData("Get-PsaArraySpacing -Value Known,'A^bc','Tail'-Name keep", false)]
    public async Task ReplacingTheFinalQuotedArrayValuePreservesTheAdjacentToken(string marked, bool protect)
    {
        await using var session = new PowerShellSession("array-replacement");
        var token = TestContext.Current.CancellationToken;
        await InstallArrayBoundaryTabExpansionAsync(session, token);
        var caret = marked.IndexOf('^');
        var source = marked.Remove(caret, 1);
        var start = source.IndexOf("'Abc'", StringComparison.Ordinal);
        var rows = await session.CompleteAsync(source, caret, token);
        Assert.Equal(rows, await session.CompleteEditorAsync(source, caret, token));

        var sdk = ReadNativeRows(session, source, caret);
        Assert.Equal(["Bare", "'quoted'", "Open,", "Escape`", "2"], sdk.Select(row => row.CompletionText));
        Assert.All(sdk, row =>
        {
            Assert.Equal(start, row.ReplacementIndex);
            Assert.Equal(5, row.ReplacementLength);
        });
        Assert.Equal(sdk,
            rows.Select(row => row with { SeparateFollowingArgument = false, BlocksNamedArgumentInsertion = false }));

        Token? marker = null;
        if (protect)
        {
            Parser.ParseInput(source, out var originalTokens, out var errors);
            Assert.Empty(errors);
            marker = Assert.Single(originalTokens, item => item.Extent.StartOffset == start + 5);
        }

        var edit = new CommandTextEditService();
        foreach (var row in rows)
        {
            var blocks = protect && row.CompletionText is "Open," or "Escape`";
            Assert.Equal(blocks, row.IsBlockedAtCaret(caret));
            var pads = protect && row.CompletionText is "Bare" or "2";
            Assert.Equal(pads, row.SeparateFollowingArgument);
            if (!blocks)
            {
                var text = row.CompletionText + (pads ? " " : "");
                var accepted = edit.ApplyCompletion(source, row, caret);
                Assert.Equal(new(source.Remove(start, 5).Insert(start, text), start + row.CompletionText.Length), accepted);
                if (marker is not null)
                {
                    Parser.ParseInput(accepted.Text, out var tokens, out var errors);
                    Assert.Empty(errors);
                    var preserved = Assert.Single(tokens, item => item.Extent.StartOffset == start + text.Length);
                    Assert.Equal(marker.Kind, preserved.Kind);
                    Assert.Equal(marker.Text, preserved.Text);
                }
            }
        }
    }

    [Fact]
    public async Task StockProviderRowsKeepTheirQuoteAndSpanInTheFinalArrayValue()
    {
        using var fixture = new QualifiedFileSystemCompletionFixture();
        await using var session = new PowerShellSession("array-provider-replacement");
        const string prefix = "Get-Item -LiteralPath:'unchanged',";
        const string suffix = "-ErrorAction Stop";
        var source = prefix + fixture.Token + suffix;
        var caret = prefix.Length + fixture.Token.Length - 1;
        var token = TestContext.Current.CancellationToken;
        var stock = ReadNativeRows(session, source, caret);
        Assert.Equal(2, stock.Length);
        Assert.Contains(stock, row => row.CompletionText == fixture.QualifiedPath(QualifiedFileSystemCompletionFixture.FileName));
        Assert.Contains(stock, row => row.CompletionText == fixture.QualifiedPath(QualifiedFileSystemCompletionFixture.FolderName));
        Assert.Equal(stock, await session.CompleteAsync(source, caret, token));
        Assert.Equal(stock, await session.CompleteEditorAsync(source, caret, token));
        foreach (var row in stock)
        {
            Assert.Equal(prefix.Length, row.ReplacementIndex);
            Assert.Equal(fixture.Token.Length, row.ReplacementLength);
            Assert.Equal(prefix + row.CompletionText + suffix, new CommandTextEditService().ApplyCompletion(source, row, caret).Text);
        }
    }

    private static CompletionItem[] ReadNativeRows(PowerShellSession session, string source, int caret)
    {
        using var engine = System.Management.Automation.PowerShell.Create();
        engine.Runspace = session.NativeRunspace;
        var sdk = System.Management.Automation.CommandCompletion.CompleteInput(source, caret, options: null, engine);
        return sdk.CompletionMatches.Select(row => new CompletionItem(row.CompletionText, row.ListItemText, row.ToolTip,
            sdk.ReplacementIndex, sdk.ReplacementLength, (CompletionKind)row.ResultType)).ToArray();
    }

    internal static async Task InstallArrayBoundaryTabExpansionAsync(IPowerShellSession session, CancellationToken token)
    {
        var setup = await session.ExecuteAsync(new ExecutionRequest("""
            function global:TabExpansion2 {
                param([string]$InputScript, [int]$CursorColumn, [hashtable]$Options)
                $start = $InputScript.IndexOf("'Abc'", [StringComparison]::Ordinal)
                $prefix = $InputScript.Substring(0, $CursorColumn).TrimEnd()
                $arrayInsert = $prefix.EndsWith(',')
                if ($InputScript.StartsWith('Get-PsaArraySpacing ', [StringComparison]::Ordinal) -and
                    ($arrayInsert -or ($start -ge 0 -and $CursorColumn -gt $start -and $CursorColumn -le ($start + 5)))) {
                    $rows = [Collections.ObjectModel.Collection[System.Management.Automation.CompletionResult]]::new()
                    foreach ($value in 'Bare', "'quoted'", 'Open,', 'Escape`', '2') {
                        $rows.Add([System.Management.Automation.CompletionResult]::new($value, $value, 'ParameterValue', $value))
                    }
                    if ($arrayInsert) {
                        return [System.Management.Automation.CommandCompletion]::new($rows, -1, $CursorColumn, 0)
                    }
                    return [System.Management.Automation.CommandCompletion]::new($rows, -1, $start, 5)
                }
                [System.Management.Automation.CommandCompletion]::CompleteInput($InputScript, $CursorColumn, $Options)
            }
            """), token);
        await foreach (var item in setup.ReadAllAsync(token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
            if (item is ExecutionCompletedEvent completed)
            {
                Assert.Empty(completed.Summary.Errors);
            }
        }
    }

    [Theory]
    [InlineData("Get-PsaSpacing -Value 'A^bc'-Name keep", true)]
    [InlineData("Get-PsaSpacing 'A^bc'-Name keep", true)]
    [InlineData("Get-PsaSpacing -Value:'A^bc'-Name keep", true)]
    [InlineData("Get-PsaSpacing -Value 'A^bc'<# keep #> -Name keep", true)]
    [InlineData("Get-PsaSpacing -Value 'A^bc'# keep", true)]
    [InlineData("Get-PsaSpacing -Value 'A^bc'2> outfile", true)]
    [InlineData("Get-PsaSpacing -Value 'A^bc'2>&1", true)]
    [InlineData("Get-PsaSpacing -Value 'A^bc'-- -Name keep", true)]
    [InlineData("Get-PsaSpacing -Value 'A^bc'--% -Name keep", true)]
    [InlineData("Get-PsaSpacing -Value 'A^bc'`\r\n -Name keep", true)]
    [InlineData("Write-Output \"Trace $(Get-PsaSpacing -Value 'A^bc'-Name keep)\"", true)]
    [InlineData("Get-PsaSpacing -Value 'A^bc' -Name keep", false)]
    [InlineData("Get-PsaSpacing -Value 'A^bc'| Out-String", false)]
    public async Task ReplacingAQuotedArgumentOnlySeparatesRowsThatNeedIt(string marked, bool adjacent)
    {
        await using var session = new PowerShellSession("adjacent-replacement");
        var cancellationToken = TestContext.Current.CancellationToken;
        await InstallAdjacentReplacementCompleterAsync(session, cancellationToken);
        var caret = marked.IndexOf('^');
        var source = marked.Remove(caret, 1);
        var start = source.IndexOf("'Abc'", StringComparison.Ordinal);
        var rows = await session.CompleteAsync(source, caret, cancellationToken);
        Assert.Equal(rows, await session.CompleteEditorAsync(source, caret, cancellationToken));
        Assert.Equal(["Bare", "'quoted'", "Open,", "Escape`"], rows.Select(row => row.CompletionText));
        Assert.All(rows, row =>
        {
            Assert.Equal(start, row.ReplacementIndex);
            Assert.Equal(5, row.ReplacementLength);
        });
        var edit = new CommandTextEditService();
        var rawBare = rows[0];
        Assert.False(rawBare.IsBlockedAtCaret(caret));
        Assert.Equal(new(source.Remove(start, 5).Insert(start, adjacent ? "Bare " : "Bare"), start + 4),
            edit.ApplyCompletion(source, rawBare, caret));
        var closedQuote = rows[1];
        Assert.False(closedQuote.IsBlockedAtCaret(caret));
        Assert.Equal(new(source.Remove(start, 5).Insert(start, closedQuote.CompletionText), start + closedQuote.CompletionText.Length),
            edit.ApplyCompletion(source, closedQuote, caret));
        if (adjacent)
        {
            Assert.True(rows[2].IsBlockedAtCaret(caret));
            Assert.True(rows[3].IsBlockedAtCaret(caret));
        }
    }

    [Fact]
    public async Task InertDirectiveTextInAClosedQuotedValueIsNotTreatedAsADirective()
    {
        await using var session = new PowerShellSession("quoted-directive-text");
        var token = TestContext.Current.CancellationToken;
        var setup = await session.ExecuteAsync(new ExecutionRequest("""
            function Get-PsaDirectiveText {
                param([ValidateSet('#requires notes', "#requires student's notes")][string]$Value, $Name)
            }
            """), token);
        await foreach (var item in setup.ReadAllAsync(token))
        {
            if (item is ExecutionCompletedEvent completed)
            {
                Assert.Empty(completed.Summary.Errors);
            }
        }

        const string prefix = "Get-PsaDirectiveText -Value ";
        const string source = prefix + "'#r'-Name keep";
        var caret = prefix.Length + 3;
        var rows = await session.CompleteAsync(source, caret, token);
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, row => row.CompletionText == "'#requires notes'");
        foreach (var row in rows)
        {
            Assert.False(row.IsBlockedAtCaret(caret));
            Assert.False(row.SeparateFollowingArgument);
            Assert.Equal(prefix + row.CompletionText + "-Name keep",
                new CommandTextEditService().ApplyCompletion(source, row, caret).Text);
        }
    }

    internal static async Task InstallAdjacentReplacementCompleterAsync(IPowerShellSession session, CancellationToken cancellationToken)
    {
        var setup = await session.ExecuteAsync(new ExecutionRequest("""
            function Get-PsaSpacing { param($Value, $Name) }
            Register-ArgumentCompleter -CommandName Get-PsaSpacing -ParameterName Value -ScriptBlock {
                foreach ($value in 'Bare', "'quoted'", 'Open,', 'Escape`') {
                    [System.Management.Automation.CompletionResult]::new($value, $value, 'ParameterValue', $value)
                }
            }
            """), cancellationToken);
        await foreach (var item in setup.ReadAllAsync(cancellationToken))
        {
            if (item is ExecutionCompletedEvent completed)
            {
                Assert.Empty(completed.Summary.Errors);
            }
        }
    }

    [Fact]
    public async Task ProviderFileAndDirectoryRowsKeepTheirOriginalTextAndTheNextParameter()
    {
        var directory = Directory.CreateTempSubdirectory("psa-named-argument-");
        try
        {
            directory.CreateSubdirectory("directory");
            var token = TestContext.Current.CancellationToken;
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "File with spaces.txt"), "", token);
            await using var session = new PowerShellSession("named-provider-argument");
            var location = directory.FullName.Replace("'", "''", StringComparison.Ordinal);
            var setup = await session.ExecuteAsync(new ExecutionRequest($"Set-Location -LiteralPath '{location}' -ErrorAction Stop"), token);
            await foreach (var item in setup.ReadAllAsync(token))
            {
                if (item is ExecutionCompletedEvent completed)
                {
                    Assert.Empty(completed.Summary.Errors);
                }
            }

            const string prefix = "Get-Item -LiteralPath ";
            const string source = prefix + "-ErrorAction Ignore";
            var rows = await session.CompleteAsync(source, prefix.Length, token);
            Assert.Equal(rows, await session.CompleteEditorAsync(source, prefix.Length, token));
            var file = Assert.Single(rows, candidate => candidate.Kind == CompletionKind.ProviderItem);
            var folder = Assert.Single(rows, candidate => candidate.Kind == CompletionKind.ProviderContainer);
            Assert.Equal("File with spaces.txt", file.ListItemText);
            Assert.Equal("directory", folder.ListItemText);
            foreach (var row in new[] { file, folder })
            {
                Assert.Equal(prefix.Length, row.ReplacementIndex);
                Assert.Equal(0, row.ReplacementLength);
                var edit = new CommandTextEditService().ApplyCompletion(source, row, prefix.Length);
                Assert.Equal(source.Insert(prefix.Length, row.CompletionText + " "), edit.Text);
                Assert.Equal(prefix.Length + row.CompletionText.Length, edit.CaretIndex);
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("Get-Command -CommandType ^-Name Get-Item", "Cmdlet")]
    [InlineData("Get-Command \u2013CommandType ^-Name Get-Item", "Cmdlet")]
    [InlineData("Get-Command -CommandType ^-ea:Stop", "Cmdlet")]
    [InlineData("Get-Command -CommandType ^# keep this comment", "Cmdlet")]
    [InlineData("Get-Command -CommandType ^<# keep this block comment #>", "Cmdlet")]
    [InlineData("Get-Command -CommandType ^2> outfile", "Cmdlet")]
    [InlineData("Get-Command -CommandType:^2> outfile", "Cmdlet")]
    [InlineData("Get-Command -CommandType: ^2> outfile", "Cmdlet")]
    [InlineData("Get-Command -CommandType ^`\n -Name Get-Item", "Cmdlet")]
    [InlineData("Get-ChildItem | Select-Object -Property ^-First 2", "FullName")]
    public async Task AddsASpaceWithoutReplacingOrAbsorbingTheFollowingToken(string marked, string offered)
    {
        await using var session = new PowerShellSession("named-argument-adjacent-token");
        var caret = marked.IndexOf('^');
        var source = marked.Remove(caret, 1);
        var token = TestContext.Current.CancellationToken;
        var rows = await session.CompleteAsync(source, caret, token);
        var candidate = Assert.Single(rows, row => row.CompletionText == offered);
        Assert.Equal(caret, candidate.ReplacementIndex);
        Assert.Equal(0, candidate.ReplacementLength);
        Assert.False(candidate.IsBlockedAtCaret(caret));
        Assert.Equal(rows, await session.CompleteEditorAsync(source, caret, token));
        var edit = new CommandTextEditService().ApplyCompletion(source, candidate, caret);
        Assert.Equal(source.Insert(caret, offered + " "), edit.Text);
        Assert.Equal(caret + offered.Length, edit.CaretIndex);
    }

    [Theory]
    [InlineData("Get-Command -CommandType ^Function")]
    [InlineData("Get-Command -CommandType ^'Alias'")]
    [InlineData("Get-Command -CommandType ^$input")]
    [InlineData("Get-Command -CommandType ^('Alias')")]
    [InlineData("Get-Command -CommandType ^<# keep #> Function")]
    [InlineData("Get-Command -CommandType ^`\n Function")]
    [InlineData("Get-Command -CommandType ^2> outfile Function")]
    [InlineData("Get-Command -CommandType:^Alias")]
    [InlineData("Get-Command -CommandType:^-Name Get-Item")]
    public async Task KeepsSdkRowsButDoesNotOfferInsertionInFrontOfAnExistingValue(string marked)
    {
        await using var session = new PowerShellSession("named-argument-occupied");
        var caret = marked.IndexOf('^');
        var source = marked.Remove(caret, 1);
        var token = TestContext.Current.CancellationToken;
        var rows = await session.CompleteAsync(source, caret, token);
        var candidate = Assert.Single(rows, row => row.CompletionText == "Cmdlet");
        Assert.Equal(caret, candidate.ReplacementIndex);
        Assert.Equal(0, candidate.ReplacementLength);
        Assert.True(candidate.IsBlockedAtCaret(caret));
        Assert.Equal(rows, await session.CompleteEditorAsync(source, caret, token));
    }

    [Theory]
    [InlineData("Get-Command -CommandType ^ -Name Get-Item", "Cmdlet", 0)]
    [InlineData("Get-Command -CommandType ^| Out-String", "Cmdlet", 0)]
    [InlineData("Get-Command -CommandType ^; Get-Item", "Cmdlet", 0)]
    [InlineData("Get-Command -CommandType ^\nGet-Item", "Cmdlet", 0)]
    [InlineData("Get-Command -CommandType Fu^nction", "Function", 8)]
    [InlineData("Get-Command -CommandType:Fu^nction", "Function", 8)]
    public async Task LeavesExistingSeparatorsAndReplacementSpansAlone(string marked, string offered, int length)
    {
        await using var session = new PowerShellSession("named-argument-unaffected-span");
        var caret = marked.IndexOf('^');
        var source = marked.Remove(caret, 1);
        var rows = await session.CompleteAsync(source, caret, TestContext.Current.CancellationToken);
        var candidate = Assert.Single(rows, row => row.CompletionText == offered);
        var start = length == 0 ? caret : caret - 2;
        Assert.Equal(start, candidate.ReplacementIndex);
        Assert.Equal(length, candidate.ReplacementLength);
        Assert.False(candidate.IsBlockedAtCaret(caret));
        var edit = new CommandTextEditService().ApplyCompletion(source, candidate, caret);
        Assert.Equal(source.Remove(start, length).Insert(start, offered), edit.Text);
        Assert.Equal(start + offered.Length, edit.CaretIndex);
    }

    [Theory]
    [InlineData("word", "word ", 4)]
    [InlineData("'with spaces'", "'with spaces' ", 13)]
    [InlineData("word ", "word ", 5)]
    [InlineData("word\t", "word\t", 5)]
    [InlineData("word` ", "word`  ", 6)]
    [InlineData("word`` ", "word`` ", 7)]
    public void SharedInsertionDoesNotDoubleAnExistingUnescapedSeparator(string candidate, string expected, int caret)
    {
        var row = new CompletionItem(candidate, candidate, "", 6, 0, CompletionKind.ParameterValue)
            { SeparateFollowingArgument = true };
        Assert.Equal(new CompletionInsertion(expected, 6 + caret), CompletionInsertion.Plan(row, 6, 0, '-'));
        Assert.Equal(new CompletionInsertion(candidate, 6 + candidate.Length), CompletionInsertion.Plan(row, 6, 0, ' '));
        Assert.Equal(new CompletionInsertion(candidate, 7 + candidate.Length), CompletionInsertion.Plan(row, 7, 0, '-'));
    }

    [Fact]
    public async Task CustomCompleterRowsOnlyAcceptWhenTheEffectiveValueTerminatesBeforeTheNextParameter()
    {
        await using var session = new PowerShellSession("named-custom-completion");
        var token = TestContext.Current.CancellationToken;
        var setup = await session.ExecuteAsync(new ExecutionRequest("""
            function Get-PsaChoice { param($Value, $Name) }
            Register-ArgumentCompleter -CommandName Get-PsaChoice -ParameterName Value -ScriptBlock {
                foreach ($value in 'Bare', "'Closed quote'", 'SafeTrailing ', 'Escaped` ', 'Two,Values', 'Dangling,', 'Dangling`', "'unfinished") {
                    [System.Management.Automation.CompletionResult]::new($value, $value, 'ParameterValue', $value)
                }
            }
            """), token);
        await foreach (var item in setup.ReadAllAsync(token))
        {
            if (item is ExecutionCompletedEvent completed)
            {
                Assert.Empty(completed.Summary.Errors);
            }
        }

        const string prefix = "Get-PsaChoice -Value ";
        const string source = prefix + "-Name keep";
        var rows = await session.CompleteAsync(source, prefix.Length, token);
        Assert.Equal(rows, await session.CompleteEditorAsync(source, prefix.Length, token));
        Assert.Equal(["Bare", "'Closed quote'", "SafeTrailing ", "Escaped` ", "Two,Values",
            "Dangling,", "Dangling`", "'unfinished"], rows.Select(row => row.CompletionText));
        Assert.All(rows, row =>
        {
            Assert.Equal(prefix.Length, row.ReplacementIndex);
            Assert.Equal(0, row.ReplacementLength);
        });
        Assert.Equal(["Dangling,", "Dangling`", "'unfinished"],
            rows.Where(row => row.IsBlockedAtCaret(prefix.Length)).Select(row => row.CompletionText));
        foreach (var row in rows.Where(row => !row.IsBlockedAtCaret(prefix.Length)))
        {
            var edit = new CommandTextEditService().ApplyCompletion(source, row, prefix.Length);
            Assert.EndsWith(" -Name keep", edit.Text);
        }
    }
}
