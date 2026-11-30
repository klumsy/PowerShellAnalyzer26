using System.Management.Automation;
using System.Security;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class SensitiveTranscriptOutputIntegrationTests
{
    [Fact]
    public async Task DirectCredentialUsesMarkerWithoutReplacingCapturedObject()
    {
        var (transcript, outputs) = await RunAsync("""
            $password = ConvertTo-SecureString 'PSA_synthetic_credential' -AsPlainText -Force
            $credential = [pscredential]::new('audit-user', $password)
            $credential | Add-Member ScriptProperty PlainText { $this.GetNetworkCredential().Password }
            $credential
            """);

        Assert.Contains("<credential>", transcript, StringComparison.Ordinal);
        Assert.DoesNotContain("PSA_synthetic_credential", transcript, StringComparison.Ordinal);
        var captured = Assert.IsType<PSObject>(Assert.Single(outputs));
        Assert.Equal("audit-user", Assert.IsType<PSCredential>(captured.BaseObject).UserName);
        Assert.IsType<PSScriptProperty>(captured.Properties["PlainText"]);
    }

    [Fact]
    public async Task PropertyBagFormatsSafeNotesWithoutChangingTheCapturedNotesOrRunningGetters()
    {
        var (transcript, outputs) = await RunAsync("""
            $secret = ConvertTo-SecureString 'PSA_synthetic_nested' -AsPlainText -Force
            $secret | Add-Member ScriptMethod ToString { ConvertFrom-SecureString -SecureString $this -AsPlainText } -Force
            $row = [pscustomobject]@{ Name = 'ordinary-field'; Secret = $secret }
            $row | Add-Member ScriptProperty Computed { $Host.UI.WriteLine('unexpected-getter-call'); 17 }
            $row
            """);

        Assert.Contains("ordinary-field", transcript, StringComparison.Ordinal);
        Assert.Contains("<secure value>", transcript, StringComparison.Ordinal);
        Assert.DoesNotContain("PSA_synthetic_nested", transcript, StringComparison.Ordinal);
        Assert.DoesNotContain("unexpected-getter-call", transcript, StringComparison.Ordinal);
        var captured = Assert.IsType<PSObject>(Assert.Single(outputs));
        var secret = Assert.IsType<PSObject>(captured.Properties["Secret"].Value);
        Assert.IsType<SecureString>(secret.BaseObject);
        Assert.IsType<PSScriptMethod>(secret.Methods["ToString"]);
        Assert.IsType<PSScriptProperty>(captured.Properties["Computed"]);
    }

    [Fact]
    public async Task NestedPropertyBagRedactsTheSecretButPreservesCapturedNotes()
    {
        var (transcript, outputs) = await RunAsync("""
            $secret = ConvertTo-SecureString 'PSA_synthetic_deep' -AsPlainText -Force
            $secret | Add-Member ScriptMethod ToString { ConvertFrom-SecureString -SecureString $this -AsPlainText } -Force
            $detail = [pscustomobject]@{ Secret = $secret }
            [pscustomobject]@{ Name = 'public-row'; Detail = $detail }
            """);

        Assert.Contains("public-row", transcript, StringComparison.Ordinal);
        Assert.Contains("<secure value>", transcript, StringComparison.Ordinal);
        Assert.DoesNotContain("PSA_synthetic_deep", transcript, StringComparison.Ordinal);
        var captured = Assert.IsType<PSObject>(Assert.Single(outputs));
        var detail = Assert.IsType<PSObject>(captured.Properties["Detail"].Value);
        var secret = Assert.IsType<PSObject>(detail.Properties["Secret"].Value);
        Assert.IsType<SecureString>(secret.BaseObject);
        Assert.IsType<PSScriptMethod>(secret.Methods["ToString"]);
    }

    [Fact]
    public async Task RewrittenPropertyBagDoesNotFormatItsOriginalCycle()
    {
        var (transcript, outputs) = await RunAsync("""
            $secret = ConvertTo-SecureString 'PSA_synthetic_cycle' -AsPlainText -Force
            $secret | Add-Member ScriptMethod ToString { ConvertFrom-SecureString -SecureString $this -AsPlainText } -Force
            $row = [pscustomobject]@{ Secret = $secret; Self = $null }
            $row.Self = $row
            $row
            """);

        Assert.Contains("<secure value>", transcript, StringComparison.Ordinal);
        Assert.Contains("<unscanned bag>", transcript, StringComparison.Ordinal);
        Assert.DoesNotContain("PSA_synthetic_cycle", transcript, StringComparison.Ordinal);
        var captured = Assert.IsType<PSObject>(Assert.Single(outputs));
        Assert.Same(captured, captured.Properties["Self"].Value);
    }

    [Fact]
    public async Task OrdinaryFormattingAndExplicitPlaintextAreUnchanged()
    {
        var (transcript, outputs) = await RunAsync("""
            $detail = [pscustomobject]@{ Code = 'ordinary-nested' }
            $row = [pscustomobject]@{ Name = 'ordinary-row'; Detail = $detail }
            $row | Add-Member ScriptProperty Computed { 'ordinary-computed' }
            $row
            $secret = ConvertTo-SecureString 'PSA_explicit_plaintext' -AsPlainText -Force
            ConvertFrom-SecureString -SecureString $secret -AsPlainText
            'System.Security.SecureString'
            """);

        Assert.Contains("ordinary-row", transcript, StringComparison.Ordinal);
        Assert.Contains("ordinary-nested", transcript, StringComparison.Ordinal);
        Assert.Contains("ordinary-computed", transcript, StringComparison.Ordinal);
        Assert.Contains("PSA_explicit_plaintext", transcript, StringComparison.Ordinal);
        Assert.Contains("System.Security.SecureString", transcript, StringComparison.Ordinal);
        Assert.Collection(outputs,
            value => Assert.IsType<PSObject>(value),
            value => Assert.Equal("PSA_explicit_plaintext", Assert.IsType<string>(value)),
            value => Assert.Equal("System.Security.SecureString", Assert.IsType<string>(value)));
    }

    private static async Task<(string Transcript, IReadOnlyList<object?> Outputs)> RunAsync(string script)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        await using var session = new PowerShellSession("sensitive-transcript");
        var reader = await session.ExecuteAsync(new ExecutionRequest(script), timeout.Token);
        var events = new List<SessionEvent>();
        await foreach (var item in reader.ReadAllAsync(timeout.Token))
        {
            events.Add(item);
        }

        var summary = Assert.Single(events.OfType<ExecutionCompletedEvent>()).Summary;
        Assert.False(summary.WasStopped);
        Assert.Empty(summary.Errors);
        var captured = events.OfType<OutputReceivedEvent>().Select(item => item.Value).ToArray();
        Assert.Equal(summary.OutputObjects.Count, captured.Length);
        for (var i = 0; i < captured.Length; i++)
        {
            Assert.Same(summary.OutputObjects[i], captured[i]);
        }

        return (string.Join('\n', events.OfType<ConsoleTextReceivedEvent>().Select(item => item.Text)), captured);
    }
}
