using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class AliasExpansionSdkTests
{
    [Fact]
    public async Task ResolvesLiveAliasesAndChainsWithoutExecutingTheDraftOrTarget()
    {
        await using var session = new PowerShellSession("aliases");
        var cancellationToken = TestContext.Current.CancellationToken;
        await RunAsync(session, """
            $global:psaAliasCalls = 0
            function Get-PsaAliasTarget { $global:psaAliasCalls++ }
            Set-Alias psa-chain Get-PsaAliasTarget
            Set-Alias psa-edit psa-chain
            Set-Alias a Write-Output
            function Get-Alias { throw 'Alias discovery must not run this function' }
            """);

        const string before = "# header\r\nWrite-Output 1; Write-Output 2 | ";
        const string alias = "PSA-EDIT";
        const string suffix = " -Name preserved # suffix\r\n";
        var draft = before + alias + suffix;
        Assert.Equal(new AliasExpansion(before.Length, alias.Length, "Get-PsaAliasTarget"),
            await session.GetAliasExpansionAsync(draft, before.Length + 2, cancellationToken));
        Assert.Equal(new AliasExpansion(0, 1, "Where-Object"),
            await session.GetAliasExpansionAsync("? Name", 1, cancellationToken));
        Assert.Equal(new AliasExpansion(0, 1, "ForEach-Object"),
            await session.GetAliasExpansionAsync("% { $_ }", 0, cancellationToken));
        await RunAsync(session, "if ($global:psaAliasCalls -ne 0) { throw 'The alias target ran' }");

        await RunAsync(session, "Import-Module Microsoft.PowerShell.Management; Set-Alias psa-chain Get-Item");
        Assert.Equal(new AliasExpansion(before.Length, alias.Length, "Get-Item"),
            await session.GetAliasExpansionAsync(draft, before.Length + alias.Length, cancellationToken));
        await RunAsync(session, "Remove-Item Alias:psa-chain");
        Assert.Null(await session.GetAliasExpansionAsync(draft, before.Length, cancellationToken));
    }

    [Fact]
    public async Task RejectsUnsupportedContextsAndTargets()
    {
        await using var session = new PowerShellSession("negative-aliases");
        var cancellationToken = TestContext.Current.CancellationToken;
        await RunAsync(session, """
            Set-Alias psa-edit Write-Output
            Set-Alias psa-cycle psa-cycle-other
            Set-Alias psa-cycle-other psa-cycle
            Set-Alias psa-qualified Microsoft.PowerShell.Utility\Write-Output
            Set-Alias psa-implicit Item
            Set-Alias psa-missing Get-PsaNonexistentCommand
            function if { }
            Set-Alias psa-keyword if
            """);

        foreach (var marked in new[]
        {
            "Write-Output psa-ed^it", "Write-Output -InputObject psa-ed^it", "# psa-ed^it",
            "<#\npsa-ed^it\n#>", "'psa-ed^it'", "\"psa-ed^it\"", "'prefix'; @'\npsa-ed^it\n'@",
            "\"$(psa-ed^it)\"", "./psa-ed^it", "Folder\\psa-ed^it", "C:psa-ed^it", "psa-ed^it.ps1",
            "psa-ed^`it", "& 'psa-ed^it'", "& psa-ed^it", ". psa-ed^it", "$command = 'psa-edit'; & $comm^and",
            "function Test-PsaNested { psa-ed^it }", "if ($true) { psa-ed^it }", "$value = (psa-ed^it)",
            "psa-edit  ^", "^  psa-edit", "psa-edit^ 'unclosed", "Write-Output --% psa-ed^it",
            "Write-Out^put", "psa-cy^cle", "psa-quali^fied", "psa-imp^licit", "psa-mi^ssing", "psa-key^word"
        })
        {
            var caret = marked.IndexOf('^');
            Assert.Null(await session.GetAliasExpansionAsync(marked.Remove(caret, 1), caret, cancellationToken));
        }
    }

    [Fact]
    public async Task ReturnsQuicklyWhileARealPipelineIsActive()
    {
        using var barrier = new PipelineTestBarrier();
        await using var session = new PowerShellSession("busy-aliases");
        var cancellationToken = TestContext.Current.CancellationToken;
        var events = await session.ExecuteAsync(new ExecutionRequest(barrier.WaitScript), cancellationToken);
        try
        {
            await barrier.WaitUntilReachedAsync(cancellationToken);
            Assert.Null(await session.GetAliasExpansionAsync("gps", 3, cancellationToken)
                .WaitAsync(TimeSpan.FromSeconds(2), cancellationToken));
            Assert.False(events.Completion.IsCompleted);
        }
        finally
        {
            barrier.Release();
            await foreach (var _ in events.ReadAllAsync(cancellationToken))
            {
            }
        }
    }

    private static async Task RunAsync(PowerShellSession session, string text)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var events = await session.ExecuteAsync(new ExecutionRequest(text), cancellationToken);
        await foreach (var item in events.ReadAllAsync(cancellationToken))
        {
            if (item is ExecutionCompletedEvent completed)
            {
                Assert.Empty(completed.Summary.Errors);
            }
        }
    }
}
