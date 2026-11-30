using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class NamedArgumentCompletionTests
{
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
