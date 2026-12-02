using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ScriptWhitespaceFormatterTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal const string Unformatted = """
        #region @1 Station survey
        function Get-RelayReport{
         param([int]$Limit=2)
        $row=@{Station='North Pier';Signal=($Limit+3)}
          if($Limit -gt 0){[pscustomobject]$row}else{'Not sampled'}
        }
        Get-RelayReport|Select-Object Station,Signal
        #endregion
        """;

    internal const string Formatted = """
        #region @1 Station survey
        function Get-RelayReport {
            param([int]$Limit = 2)
            $row = @{ Station = 'North Pier'; Signal = ($Limit + 3) }
            if ($Limit -gt 0) { [pscustomobject]$row } else { 'Not sampled' }
        }
        Get-RelayReport | Select-Object Station, Signal
        #endregion
        """;

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void FormatsBlocksAssignmentsPipelinesAndListsWithoutChangingDelimiters(string newline)
    {
        var input = Unformatted.Replace("\n", newline, StringComparison.Ordinal);
        var expected = Formatted.Replace("\n", newline, StringComparison.Ordinal);
        var result = ScriptWhitespaceFormatter.Format(input, null, Token);
        Assert.Equal(ScriptFormatStatus.Formatted, result.Status);
        Assert.Equal(expected, Apply(input, result));
        Assert.Equal(ScriptFormatStatus.AlreadyFormatted, ScriptWhitespaceFormatter.Format(expected, null, Token).Status);
    }

    [Fact]
    public void SelectionUsesTheWholeScriptForIndentationButOnlyEditsTouchedLines()
    {
        var start = Unformatted.IndexOf("$row", StringComparison.Ordinal) + 1;
        var next = Unformatted.IndexOf("  if", StringComparison.Ordinal);
        var result = ScriptWhitespaceFormatter.Format(Unformatted, new(start, next - start), Token);
        Assert.Equal(ScriptFormatStatus.Formatted, result.Status);
        Assert.Equal(Unformatted.Replace("$row=@{Station='North Pier';Signal=($Limit+3)}",
            "    $row = @{ Station = 'North Pier'; Signal = ($Limit + 3) }", StringComparison.Ordinal), Apply(Unformatted, result));
        Assert.All(result.Edits, edit => Assert.InRange(edit.Offset + edit.Length, start - 2, next - 1));
    }

    [Fact]
    public void KeepsHereStringsBlockCommentsDirectiveLinesAndBackticksByteForByte()
    {
        const string directives = "  #Requires -Version 7.0   \r\nusing module './not-installed.psm1'   \r\n";
        const string message = "@'\r\n literal  $a  \r\n \r\n'@";
        const string comment = "<# record\r\n  keep \t \r\n#>";
        const string backtick = "Write-Output `\r\n";
        var source = directives + "function Report{\r\n$message=" + message + "\r\n" + comment + "\r\n" + backtick + " $message \r\n}";
        var result = ScriptWhitespaceFormatter.Format(source, null, Token);
        Assert.Equal(ScriptFormatStatus.Formatted, result.Status);
        var formatted = Apply(source, result);
        Assert.StartsWith(directives, formatted, StringComparison.Ordinal);
        Assert.Contains("    $message = " + message, formatted, StringComparison.Ordinal);
        Assert.Contains(comment, formatted, StringComparison.Ordinal);
        Assert.Contains("    " + backtick + "        $message\r\n}", formatted, StringComparison.Ordinal);
        Assert.Equal(ScriptFormatStatus.AlreadyFormatted, ScriptWhitespaceFormatter.Format(formatted, null, Token).Status);
    }

    [Theory]
    [InlineData("function Test {", ScriptFormatStatus.InvalidSyntax)]
    [InlineData("#Requires -Modules $notLiteral\n$x=2", ScriptFormatStatus.UnsupportedSource)]
    [InlineData("using module $notLiteral\n$x=2", ScriptFormatStatus.UnsupportedSource)]
    public void DeclinesInsteadOfRepairingSyntaxOrDiscoveringDependencies(string input, ScriptFormatStatus status)
    {
        var result = ScriptWhitespaceFormatter.Format(input, null, Token);
        Assert.Equal(status, result.Status);
        Assert.Empty(result.Edits);
    }

    [Fact]
    public void BoundsRequestsAndHonorsCancellation()
    {
        Assert.Equal(ScriptFormatStatus.TooLarge,
            ScriptWhitespaceFormatter.Format(new string(' ', ScriptWhitespaceFormatter.CharacterLimit + 1), null, Token).Status);
        Assert.Equal(ScriptFormatStatus.InvalidSelection, ScriptWhitespaceFormatter.Format("$a=1", new(0, 5), Token).Status);
        Assert.Throws<OperationCanceledException>(() => ScriptWhitespaceFormatter.Format("$a=1", null, new(true)));
    }

    [Fact]
    public async Task FormattedAndOriginalCodeHaveTheSamePipelineOutput()
    {
        var formatted = Apply(Unformatted, ScriptWhitespaceFormatter.Format(Unformatted, null, Token));
        await using var session = new PowerShellSession("format-round-trip", objectInspection: null, preloadBundledManagement: true);
        var original = await RunAsync(Unformatted);
        var revised = await RunAsync(formatted);
        Assert.NotEqual(Unformatted, formatted);
        Assert.Equal("North Pier|5", original);
        Assert.Equal(original, revised);

        async Task<string> RunAsync(string input)
        {
            var events = await session.ExecuteAsync(new ExecutionRequest(input), Token);
            string? output = null;
            await foreach (var entry in events.ReadAllAsync(Token))
            {
                Assert.IsNotType<ErrorReceivedEvent>(entry);
                if (entry is ExecutionCompletedEvent completed)
                {
                    var row = System.Management.Automation.PSObject.AsPSObject(Assert.Single(completed.Summary.OutputObjects));
                    output = $"{row.Properties["Station"].Value}|{row.Properties["Signal"].Value}";
                }
            }
            return Assert.IsType<string>(output);
        }
    }

    internal static string Apply(string source, ScriptFormatResult result)
    {
        foreach (var edit in result.Edits.Reverse())
        {
            Assert.All(source.AsSpan(edit.Offset, edit.Length).ToArray(), ch => Assert.True(ch is ' ' or '\t'));
            Assert.All(edit.Text, ch => Assert.True(ch is ' ' or '\t'));
            source = source.Remove(edit.Offset, edit.Length).Insert(edit.Offset, edit.Text);
        }
        return source;
    }
}
