using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class LiteralArgumentHintsTests
{
    internal const string Declaration = """
        function Get-PsaRelayHint {
            [CmdletBinding()]
            param([Alias('Site')][ArgumentCompletions('North Pier', 'Fisher''s Point', 'Price $tier', 'Semi; value')][string[]]$Station)
            $Station
        }
        """;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("Get-PsaRelayHint -Site Nor^Typo -Verbose", "NorTypo", "'North Pier'")]
    [InlineData("Get-PsaRelayHint -Si:No^Typo -ea Stop", "NoTypo", "'North Pier'")]
    [InlineData("Get-PsaRelayHint -Station \"Pri^Typo\" | Write-Output", "\"PriTypo\"", "\"Price `$tier\"")]
    [InlineData("Get-PsaRelayHint -Station 'Outside the list','Fi^Typo' # keep both", "'FiTypo'", "'Fisher''s Point'")]
    [InlineData("Get-PsaRelayHint Nor^Typo", "NorTypo", "'North Pier'")]
    [InlineData("Get-PsaRelayHint -Station ^ | Write-Output", "", "'Semi; value'")]
    [InlineData("Get-PsaRelayHint -Station:^", "", "'Semi; value'")]
    public async Task BothSurfacesRepairTheExactDraftValueAndKeepUntestedCodeIdle(string marked, string old, string expected)
    {
        await using var session = new PowerShellSession("draft-argument-hints");
        var draft = Declaration + "\n" + marked;
        var caret = draft.IndexOf('^');
        var source = draft.Remove(caret, 1);
        foreach (var items in new[] { await session.CompleteAsync(source, caret, Token), await session.CompleteEditorAsync(source, caret, Token) })
        {
            var item = Assert.Single(items, value => value.CompletionText == expected);
            Assert.Equal(CompletionKind.ParameterValue, item.Kind);
            Assert.StartsWith("Suggested value of -Station in draft", item.ToolTip);
            Assert.Equal(old, source.Substring(item.ReplacementIndex, item.ReplacementLength));
            if (old.Length == 0) Assert.Equal(caret, item.ReplacementIndex);
            Assert.True(await item.SourceDiskWitness!.IsCurrentAsync(Token));
        }
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("Get-PsaRelayHint", CommandTypes.Function, false));
    }

    [Theory]
    [InlineData("-Site ")]
    [InlineData("-Sta ")]
    [InlineData("-Si:")]
    public async Task LoadedNativeRowsRemainInOrderButAreAcceptedAsOneLiteral(string argument)
    {
        await using var session = new PowerShellSession("live-argument-hints");
        await RunAsync(session, Declaration + "\nSet-Alias Get-PsaRelayAlias Get-PsaRelayHint");
        var call = "Get-PsaRelayAlias " + argument;
        var rows = await session.CompleteAsync(call, call.Length, Token);
        Assert.Equal(new[] { "North Pier", "Fisher's Point", "Price $tier", "Semi; value" }, rows.Select(row => row.ListItemText));
        foreach (var row in rows)
        {
            Assert.Equal(row.ListItemText, row.CompletionText);
            Assert.NotNull(row.VerifiedParameterValueInsertion);
            Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));
            var plan = CompletionInsertion.Plan(row, row.ReplacementIndex, row.ReplacementLength, followingCharacter: null);
            Assert.Equal(row.ListItemText, Assert.Single(await RunAsync(session, call + plan.Text)));
        }
        Assert.Equal("An unlisted site", Assert.Single(await RunAsync(session, call + "'An unlisted site'")));
        await RunAsync(session, argument == "-Site " ? "function Get-PsaRelayHint { 'redefined' }" :
            "function Get-PsaOtherHint { 'different' }; Set-Alias Get-PsaRelayAlias Get-PsaOtherHint");
        Assert.False(await rows[0].SourceDiskWitness!.IsCurrentAsync(Token));
    }

    [Theory]
    [InlineData("module")]
    [InlineData("splat")]
    [InlineData("helper")]
    [InlineData("companion")]
    public async Task WorkspaceSourceProvidesLiteralHintsWithoutImportingOrRunning(string route)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await using var session = new PowerShellSession("workspace-argument-hints");
        var companion = Path.Combine(files.Root, "Relay.ps1");
        var marker = Path.Combine(files.Root, "ran").Replace("'", "''", StringComparison.Ordinal);
        var body = $"param([ArgumentCompletions('North Pier')][string]$Region)\n[IO.File]::WriteAllText('{marker}', 'ran')\n";
        await File.WriteAllTextAsync(files.ModulePath, "function Get-PsaRouteStatus { " + body + "}\nExport-ModuleMember -Function Get-PsaRouteStatus", Token);
        await File.WriteAllTextAsync(companion, route == "helper" ? "function Get-PsaRouteHint { " + body + "}" : body, Token);
        var source = route switch
        {
            "module" => "using module './Network.psd1'\nNetwork\\Get-PsaRouteStatus -Region No^Old",
            "splat" => "using module './Network.psd1'\n$route = @{ Region = 'No^Old' }\nNetwork\\Get-PsaRouteStatus @route",
            "helper" => ". \"$PSScriptRoot/Relay.ps1\"\nGet-PsaRouteHint -Region No^Old",
            _ => "& \"$PSScriptRoot/Relay.ps1\" -Region No^Old"
        };
        var request = files.Request(source);
        var item = Assert.Single(await session.CompleteEditorAsync(request, Token), row => row.CompletionText == "'North Pier'");
        Assert.Equal(route == "splat" ? "'NoOld'" : "NoOld", request.Caller.Text.Substring(item.ReplacementIndex, item.ReplacementLength));
        Assert.False(File.Exists(Path.Combine(files.Root, "ran")));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("Get-PsaRouteStatus", CommandTypes.Function, false));
        Assert.True(await item.SourceDiskWitness!.IsCurrentAsync(Token));
        await File.AppendAllTextAsync(route is "module" or "splat" ? files.ModulePath : companion, "\n# changed after capture", Token);
        Assert.False(await item.SourceDiskWitness!.IsCurrentAsync(Token));
    }

    [Fact]
    public async Task RegisteredCompleterResultsDoNotBecomeLiteralEdits()
    {
        await using var session = new PowerShellSession("argument-hints-registered-precedence");
        await RunAsync(session, Declaration + "\nRegister-ArgumentCompleter -CommandName Get-PsaRelayHint -ParameterName Station -ScriptBlock { 'Custom choice' }");
        const string source = "Get-PsaRelayHint -Station ";
        var item = Assert.Single(await session.CompleteAsync(source, source.Length, Token));
        Assert.Equal("Custom choice", item.CompletionText);
        Assert.Null(item.VerifiedParameterValueInsertion);
        Assert.Null(item.SourceDiskWitness);
    }

    private static async Task<IReadOnlyList<object?>> RunAsync(PowerShellSession session, string source)
    {
        var stream = await session.ExecuteAsync(new ExecutionRequest(source), Token);
        IReadOnlyList<object?> output = [];
        await foreach (var item in stream.ReadAllAsync(Token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
            if (item is ExecutionCompletedEvent completed) output = completed.Summary.OutputObjects;
        }
        return output.Select(value => value is PSObject wrapper ? wrapper.BaseObject : value).ToArray();
    }
}
