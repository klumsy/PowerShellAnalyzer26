using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ScriptParseServiceIntegrationTests
{
    [Fact]
    public async Task ReportsDistinctPowerShellExtentsOnTheSameLineAfterCrLf()
    {
        var parser = new PowerShellScriptParseService();
        const string prefix = "# diagnostics\r\n";
        var issues = await parser.ParseAsync(prefix + "Write-Output @; Write-Output @", TestContext.Current.CancellationToken);

        Assert.Collection(issues.OrderBy(issue => issue.Column),
            issue =>
            {
                Assert.Equal((2, 14, prefix.Length + 13, prefix.Length + 14),
                    (issue.Line, issue.Column, issue.StartOffset, issue.EndOffset));
                Assert.Equal("@", issue.ExtentText);
            },
            issue =>
            {
                Assert.Equal((2, 30, prefix.Length + 29, prefix.Length + 30),
                    (issue.Line, issue.Column, issue.StartOffset, issue.EndOffset));
                Assert.Equal("@", issue.ExtentText);
            });
    }

    [Fact]
    public async Task ValidatesWithoutInvokingTheScriptAndHonorsCancellation()
    {
        var parser = new PowerShellScriptParseService();
        const string script = "throw 'This script must not be executed by the parser'";
        Assert.Empty(await parser.ParseAsync(script, TestContext.Current.CancellationToken));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => parser.ParseAsync(script, new CancellationToken(canceled: true)));
    }
}
