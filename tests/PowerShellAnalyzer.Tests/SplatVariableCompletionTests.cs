using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class SplatVariableCompletionTests
{
    [Theory]
    [InlineData("Get-Item @^", true)]
    [InlineData("Get-Item @^ | Out-Null # keep", true)]
    [InlineData("Get-Item -Force\t@^ # keep", true)]
    [InlineData("Write-Output $(Get-Item @^)", true)]
    [InlineData("@^", false)]
    [InlineData("$values = @^", false)]
    [InlineData("Get-Item @^{ Path = 'test' }", false)]
    [InlineData("Get-Item @^(1, 2)", false)]
    [InlineData("Get-Item @^'\ntext\n'@", false)]
    [InlineData("Get-Item @^Existing", false)]
    [InlineData("Get-Item `@^ # keep", false)]
    [InlineData("Get-Item 'some @^ text'", false)]
    [InlineData("Get-Item \"some @^ text\"", false)]
    [InlineData("Get-Item # @^", false)]
    [InlineData("Get-Item <# @^ #> existing", false)]
    [InlineData("#requires -Version 7\nGet-Item @^", false)]
    public void RecognizesOnlyABareSplatInAnActualCommandArgument(string marked, bool expected)
    {
        var (source, caret) = Unmark(marked);
        Assert.Equal(expected, PowerShellScriptParseService.OpensSplatVariableSlot(source, caret));
    }

    [Fact]
    public void ProjectsOnlyValidVariableRowsAtTheExactSpanInNativeOrder()
    {
        var token = TestContext.Current.CancellationToken;
        var (source, caret) = Unmark("Get-Item @^ | Out-Null # keep");
        var options = new CompletionItem("$zOptions", "zOptions", "Native description", caret - 1, 1, CompletionKind.Variable);
        var files = options with { CompletionText = "$aFiles", ListItemText = "aFiles" };
        var rows = SplatVariableCompletion.Complete(source, caret, (probe, offset) =>
        {
            Assert.Equal("Get-Item $ | Out-Null # keep", probe);
            Assert.Equal(caret, offset);
            return [options, options with { Kind = CompletionKind.Text }, options with { ReplacementLength = 2 },
                options with { CompletionText = "${odd-name}" }, options with { CompletionText = "$?" }, files];
        }, token);
        Assert.Equal([options with { CompletionText = "@zOptions" }, files with { CompletionText = "@aFiles" }], rows);
    }

    [Fact]
    public async Task RealPowerShellCompletesLiveAndDraftNamesWithoutCallingTheArgumentCompleterOrExecutingTheDraft()
    {
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("splat-variable-completion");
        var setup = await RunAsync("""
            $aaStationOptions = @{ Path = 'not executed' }
            $global:psaSplatCompleterCalls = 0
            function Invoke-PsaSplatProbe { param($Data) }
            Register-ArgumentCompleter -CommandName Invoke-PsaSplatProbe -ParameterName Data -ScriptBlock { $global:psaSplatCompleterCalls++; 'not a variable' }
            """);
        Assert.Empty(setup.Errors);
        var (source, caret) = Unmark("Invoke-PsaSplatProbe -Data @^ | Out-Null; $global:psaSplatCompleterCalls += 10");
        var rows = await session.CompleteAsync(source, caret, token);
        var item = Assert.Single(rows, row => row is { CompletionText: "@aaStationOptions", Kind: CompletionKind.Variable });
        Assert.Equal((caret - 1, 1), (item.ReplacementIndex, item.ReplacementLength));
        Assert.Equal(rows, await session.CompleteEditorAsync(source, caret, token));
        Assert.Equal(source.Remove(caret - 1, 1).Insert(caret - 1, item.CompletionText),
            new CommandTextEditService().ApplyCompletion(source, item, caret).Text);

        var (draft, at) = Unmark("$aaDraftOptions = @{ Path = 'not executed' }; Get-Item @^ # keep");
        Assert.Contains(await session.CompleteEditorAsync(draft, at, token), row => row.CompletionText == "@aaDraftOptions");
        Assert.Equal(0, Assert.Single((await RunAsync("$global:psaSplatCompleterCalls")).OutputObjects));

        async Task<ExecutionSummary> RunAsync(string text)
        {
            var events = await session.ExecuteAsync(new ExecutionRequest(text), token);
            await foreach (var item in events.ReadAllAsync(token))
            {
                if (item is ExecutionCompletedEvent completed)
                {
                    return completed.Summary;
                }
            }
            throw new InvalidOperationException("PowerShell returned no execution summary.");
        }
    }

    private static (string Text, int Caret) Unmark(string marked)
    {
        var caret = marked.IndexOf('^');
        return (marked.Remove(caret, 1), caret);
    }
}
