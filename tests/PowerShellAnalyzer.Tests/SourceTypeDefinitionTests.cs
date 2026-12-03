using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class SourceTypeDefinitionTests
{
    internal const string Definitions = """
        enum PsaNavigationMode { Idle; Verified }

        class PsaNavigationBase {
            [string] $Station
            [ValidateRange(1, 10)]
            [int] $Count
        }

        class PsaNavigationRecord : PsaNavigationBase {
            static [PsaNavigationMode] $Mode = [PsaNavigationMode]::Idle
            PsaNavigationRecord() {}
            PsaNavigationRecord([int] $seed) { throw 'This constructor must not run during navigation' }
            [string] Format([int] $samples) { return [string] $samples }
            [string] Format([string] $label) { return $label }
            [string] ReadStation() { return $this.Station }
        }

        """;

    [Theory]
    [InlineData("[PsaNavigationRec^ord]::new()", "class PsaNavigationRecord", "PsaNavigationRecord")]
    [InlineData("[PsaNavigationM^ode]$mode", "enum PsaNavigationMode", "PsaNavigationMode")]
    [InlineData("[System.Collections.Generic.List[PsaNavigationR^ecord[]]]$records", "class PsaNavigationRecord", "PsaNavigationRecord")]
    [InlineData("[PsaNavigationMode]::Ver^ified", "Verified }", "Verified")]
    [InlineData("[PsaNavigationRecord]::Mo^de", "$Mode =", "$Mode")]
    [InlineData("[PsaNavigationRecord]::n^ew(5)", "PsaNavigationRecord([int]", "PsaNavigationRecord")]
    [InlineData("[PsaNavigationRecord]::new(7).For^mat('survey')", "Format([string]", "Format")]
    [InlineData("[PsaNavigationRecord]::new().For^mat(16)", "Format([int]", "Format")]
    [InlineData("([PsaNavigationRecord]::new()).Stat^ion", "$Station", "$Station")]
    [InlineData("([PsaNavigationRecord]::new()).Cou^nt", "[int] $Count", "$Count")]
    [InlineData("$record = [PsaNavigationRecord]::new(7)\n$record.Stat^ion", "$Station", "$Station")]
    [InlineData("[PsaNavigationRecord]$record = $null\n$record.Stat^ion", "$Station", "$Station")]
    [InlineData("function Get-Relay([PsaNavigationRecord]$record) { $record.Sta^tion }", "$Station", "$Station")]
    public async Task ReadsDefinitionTokensFromTheDraftWithoutExecutingIt(string use, string evidence, string expectedToken)
    {
        var (source, caret) = Unmark(Definitions + use);
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("source-type-definition");
        var result = await session.GetSourceTypeDefinitionAsync(source, caret, cancellationToken: token);
        Assert.True(result.IsTypeReference);
        var target = Assert.IsType<SourceTypeDefinitionLocation>(result.Location);
        var anchor = source.IndexOf(evidence, StringComparison.Ordinal);
        Assert.True(anchor >= 0);
        Assert.Equal(anchor + evidence.IndexOf(expectedToken, StringComparison.Ordinal), target.Offset);
        Assert.Null(target.Target);
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("Get-Relay",
            System.Management.Automation.CommandTypes.Function, false));
    }

    [Fact]
    public async Task ResolvesThisInsideAClassMethodButDoesNotGuessAfterItIsReassigned()
    {
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("type-this");
        var (source, caret) = Unmark(Definitions.Replace("$this.Station", "$this.Stat^ion", StringComparison.Ordinal));
        var result = await session.GetSourceTypeDefinitionAsync(source, caret, cancellationToken: token);
        Assert.Equal(source.IndexOf("$Station", StringComparison.Ordinal), Assert.IsType<SourceTypeDefinitionLocation>(result.Location).Offset);

        (source, caret) = Unmark(Definitions.Replace("return $this.Station", "$this = 'other'; return $this.Stat^ion", StringComparison.Ordinal));
        var rebound = await session.GetSourceTypeDefinitionAsync(source, caret, cancellationToken: token);
        Assert.True(rebound.IsTypeReference);
        Assert.Null(rebound.Location);
    }

    [Theory]
    [InlineData("[PsaNavigationRecord]::new().For^mat($runtime)")]
    [InlineData("[PsaNavigationRecord]::new().For^mat(1, 2, 3)")]
    [InlineData("[PsaNavigationRecord]::new().Stat^ion()")]
    [InlineData("[PsaNavigationRecord]::new().$dyn^amic")]
    [InlineData("[PsaNavigationMode]::Ver^ify")]
    [InlineData("[PsaNavigationRecord]::new().Unknown^Property")]
    [InlineData("[syst^em.string]::Empty")]
    [InlineData("$record = [PsaNavigationRecord]::new(); $record = Get-Thing; $record.Stat^ion")]
    [InlineData("[string]$record = 'typed'; $record = [PsaNavigationRecord]::new(); $record.Stat^ion")]
    [InlineData("function With-Other { class PsaNavigationRecord { [int] $Other }; [PsaNavigationRe^cord]::new() }")]
    public async Task DoesNotInventDefinitionsForAmbiguousOrUnsupportedBindings(string use)
    {
        var (source, caret) = Unmark(Definitions + use);
        await using var session = new PowerShellSession("unproved-type-definition");
        Assert.Null((await session.GetSourceTypeDefinitionAsync(source, caret, cancellationToken: TestContext.Current.CancellationToken)).Location);
    }

    [Fact]
    public async Task AnUntypedDraftReceiverRetiresIfAnExistingRunspaceBindingAppears()
    {
        var (source, caret) = Unmark(Definitions + "$record = [PsaNavigationRecord]::new()\n$record.St^ation");
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("type-receiver-binding");
        var location = Assert.IsType<SourceTypeDefinitionLocation>(
            (await session.GetSourceTypeDefinitionAsync(source, caret, cancellationToken: token)).Location);
        Assert.True(await location.Witness!.IsCurrentAsync(token));
        session.NativeRunspace.SessionStateProxy.SetVariable("record", "Other live value");
        Assert.False(await location.Witness.IsCurrentAsync(token));
        Assert.Null((await session.GetSourceTypeDefinitionAsync(source, caret, cancellationToken: token)).Location);
    }

    internal static (string Text, int Caret) Unmark(string source)
    {
        var caret = source.IndexOf('^');
        return (source.Remove(caret, 1), caret);
    }
}
