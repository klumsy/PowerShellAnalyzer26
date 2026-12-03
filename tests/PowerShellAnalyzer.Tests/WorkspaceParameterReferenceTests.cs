using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceParameterReferenceTests
{
    private const string Definition = "function Get-RelayReport { param([Alias('Delay')][int] $Timeout, [string] $Station); throw 'Must not run' }";
    private const string DotSource = ". \"$PSScriptRoot/Helper.ps1\"\n";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task FindsNamedAndSplattedCallsToTheExactHelperWithoutLoadingIt()
    {
        var root = WorkspaceReferenceTests.CreateWorkspace();
        try
        {
            var helper = await Write("Helper.ps1", Definition);
            var caller = await Write("Night.ps1", DotSource + "Get-RelayReport -DELAY:12 -Station 'Pier'");
            var splat = await Write("Day.ps1", DotSource + "$params = @{ 'Delay' = 25; Station = 'Pier' }\nGet-RelayReport @params");
            var sameName = await Write("Other.ps1", Definition + "\nGet-RelayReport -Timeout 9");
            var unproven = await Write("Excluded.ps1", DotSource + """
                Get-RelayReport -Tim 5
                & $command -Timeout 6
                # Get-RelayReport -Timeout 7
                $options = @{ Timeout = 8 }
                Get-RelayReport @options
                Get-RelayReport @options
                """);
            await using var session = new PowerShellSession("parameter-sites");
            var request = Create(caller, "-DELAY", [helper, caller, splat, sameName, unproven]);
            var result = Assert.IsType<WorkspaceReferences>(await session.FindWorkspaceParameterReferencesAsync(request, Token));
            Assert.True(result.IsSourceParameter);
            Assert.Equal("-Timeout", result.Name);
            Assert.Equal(["Declaration", "Argument", "Splat key"], result.Entries.Select(row => row.Kind));
            Assert.Equal(["$Timeout", "-DELAY", "'Delay'"], result.Entries.Select(Text));
            Assert.Equal([helper, caller, splat], result.Entries.Select(row => row.Source));
            Assert.StartsWith("...", result.Entries[0].Preview);
            Assert.Contains("$Timeout", result.Entries[0].Preview);
            var fromSplat = Assert.IsType<WorkspaceReferences>(await session.FindWorkspaceParameterReferencesAsync(
                request with { Origin = splat, Caret = splat.Text.IndexOf("'Delay'", StringComparison.Ordinal) + 2 }, Token));
            Assert.Equal(result.Entries.Select(Text), fromSplat.Entries.Select(Text));
            Assert.Null(await session.FindWorkspaceParameterReferencesAsync(request with
            { Origin = unproven, Caret = unproven.Text.IndexOf("-Tim", StringComparison.Ordinal) + 1 }, Token));
            Assert.True(await result.AnchorWitness!.IsCurrentAsync(Token));
            Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("Get-RelayReport",
                System.Management.Automation.CommandTypes.Function, false));
            await File.AppendAllTextAsync(helper.Path!, "\n# Helper changed", Token);
            Assert.False(await result.AnchorWitness.IsCurrentAsync(Token));
            Assert.False(await result.Entries[2].Witness!.IsCurrentAsync(Token));

            async Task<WorkspaceSource> Write(string file, string text)
            {
                var path = Path.Combine(root.FullName, file);
                await File.WriteAllTextAsync(path, text, Token);
                return new(path, file, text, null);
            }

            WorkspaceReferenceRequest Create(WorkspaceSource origin, string spelling, WorkspaceSource[] sources) =>
                new(root.FullName, origin, origin.Text.IndexOf(spelling, StringComparison.Ordinal) + 2, new(sources, 0, false), []);
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MatchesCompanionAndQualifiedModuleCallSitesIncludingAPassiveModuleAlias(bool module)
    {
        var root = WorkspaceReferenceTests.CreateWorkspace();
        try
        {
            var definition = module ? Definition + "\nSet-Alias relay Get-RelayReport\nExport-ModuleMember -Function Get-RelayReport -Alias relay" :
                "param([Alias('Delay')][int] $Timeout, [string] $Station)\nthrow 'Must not run'";
            var path = Path.Combine(root.FullName, module ? "Relay.psm1" : "Relay.ps1");
            await File.WriteAllTextAsync(path, definition, Token);
            var target = new WorkspaceSource(path, Path.GetFileName(path), definition, null);
            var prefix = module ? "Import-Module \"$PSScriptRoot/Relay.psm1\"\n" : "";
            var argument = prefix + (module ? "Relay\\Get-RelayReport" : "& \"$PSScriptRoot/Relay.ps1\"") + " -Timeout 12";
            var key = prefix + "$params = @{ 'Delay' = 25 }\n" + (module ? "relay" : "& \"$PSScriptRoot/Relay.ps1\"") + " @params";
            var caller = new WorkspaceSource(Path.Combine(root.FullName, "Caller.ps1"), "Caller.ps1", argument, null);
            var splat = new WorkspaceSource(Path.Combine(root.FullName, "Splat.ps1"), "Splat.ps1", key, null);
            await File.WriteAllTextAsync(caller.Path!, caller.Text, Token);
            await File.WriteAllTextAsync(splat.Path!, splat.Text, Token);
            await using var session = new PowerShellSession("workspace-parameter-sources");
            var request = new WorkspaceReferenceRequest(root.FullName, caller, argument.IndexOf("-Timeout", StringComparison.Ordinal) + 1,
                new([target, caller, splat], 0, false), []);
            var references = Assert.IsType<WorkspaceReferences>(await session.FindWorkspaceParameterReferencesAsync(request, Token));
            Assert.Equal(["$Timeout", "-Timeout", "'Delay'"], references.Entries.Select(Text));
            Assert.True(await references.Entries[2].Witness!.IsCurrentAsync(Token));
            var fromDeclaration = Assert.IsType<WorkspaceReferences>(await session.FindWorkspaceParameterReferencesAsync(request with
            {
                Origin = target, Caret = definition.IndexOf("$Timeout", StringComparison.Ordinal) + 1
            }, Token));
            Assert.Equal(references.Entries.Select(Text), fromDeclaration.Entries.Select(Text));
            if (module)
            {
                var stream = await session.ExecuteAsync(new ExecutionRequest("Set-Alias -Name relay -Value Write-Output"), Token);
                await foreach (var item in stream.ReadAllAsync(Token))
                    if (item is ExecutionCompletedEvent finished) Assert.Empty(finished.Summary.Errors);
                Assert.True(await references.AnchorWitness!.IsCurrentAsync(Token));
                Assert.False(await references.Entries[2].Witness!.IsCurrentAsync(Token));
            }
        }
        finally { root.Delete(recursive: true); }
    }

    private static string Text(WorkspaceReference row) => row.Source.Text.Substring(row.Offset, row.Length);
}
