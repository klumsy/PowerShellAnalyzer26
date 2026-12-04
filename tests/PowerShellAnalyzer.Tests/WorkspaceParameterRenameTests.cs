using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceParameterRenameTests
{
    internal const string Old = "Timeout";
    internal const string New = "WindowSeconds";
    internal const string Function = """
        function Get-RelayStatus {
            [CmdletBinding()]
            param([Alias('Delay')][int] $Timeout, [string] $Station)
            if ($PSBoundParameters.ContainsKey('Timeout')) {
                "${Timeout}:${Station}:$($PSBoundParameters['Timeout'])"
            }
        }
        """;
    internal const string Direct = "Get-RelayStatus -TIMEOUT:12 -Station Pier\nGet-RelayStatus -Delay 17 -Station Wharf\n";
    internal const string Splat = "$options = @{ 'Timeout' = 25; Station = 'Yard' }\nGet-RelayStatus @options\n";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("declaration")]
    [InlineData("argument")]
    [InlineData("alias")]
    [InlineData("splat")]
    public async Task RenamesTheSameParameterAndKeepsUnrelatedSpellings(string originKind)
    {
        var root = WorkspaceReferenceTests.CreateWorkspace();
        try
        {
            var helper = await Write("Relay.ps1", Function);
            const string load = ". \"$PSScriptRoot/Relay.ps1\"\n";
            var report = await Write("Report.ps1", load + Direct + "# -Timeout is a comment, not a call\n");
            var splat = await Write("Night.ps1", load + Splat);
            var alias = await Write("Alias.ps1", load + "Get-RelayStatus -Delay 6 -Station Wharf");
            var other = await Write("Unrelated.ps1", "function Get-RelayStatus { param($Timeout) $Timeout }; Get-RelayStatus -Timeout 30");
            var (origin, spelling) = originKind switch
            {
                "declaration" => (helper, "$Timeout"),
                "argument" => (report, "-TIMEOUT"),
                "alias" => (alias, "-Delay"),
                _ => (splat, "'Timeout'")
            };
            await using var session = new PowerShellSession("rename-parameter");
            var request = new WorkspaceReferenceRequest(root.FullName, origin, origin.Text.IndexOf(spelling, StringComparison.Ordinal) + 2,
                new([helper, report, splat, alias, other], 0, false), []);
            var analysis = await session.AnalyzeWorkspaceRenameAsync(request, New, Token);
            Assert.True(analysis.References is not null, analysis.Message);
            var references = analysis.References;
            Assert.True(references.IsSourceParameter);
            Assert.Equal(["Argument", "Bound parameter key", "Bound parameter key", "Parameter", "Splat key", "Variable use"],
                references.Entries.Select(entry => entry.Kind).Order(StringComparer.Ordinal));
            var changes = references.Entries.GroupBy(entry => entry.Source).ToDictionary(group => group.Key,
                group => WorkspaceReplacement.ComposeRename(group.Key, group.ToArray(), Old, New, Token)!.Updated);
            Assert.Equal(3, changes.Count);
            Assert.Equal(Function.Replace(Old, New, StringComparison.Ordinal), changes[helper]);
            Assert.Equal(report.Text.Replace("-TIMEOUT:12", "-WindowSeconds:12", StringComparison.Ordinal), changes[report]);
            Assert.Equal(splat.Text.Replace("'Timeout'", "'WindowSeconds'", StringComparison.Ordinal), changes[splat]);
            Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("Get-RelayStatus", CommandTypes.Function, false));
            foreach (var source in new[] { helper, report, splat, alias, other })
                Assert.Equal(source.Text, await File.ReadAllTextAsync(source.Path!, Token));

            // Execute the reviewed pair only after proving that review did not run either draft.
            using (var pipeline = System.Management.Automation.PowerShell.Create())
            {
                pipeline.AddScript(changes[helper] + "\n" + changes[report][load.Length..] + changes[splat][load.Length..]);
                Assert.Equal(["12:Pier:12", "17:Wharf:17", "25:Yard:25"], pipeline.Invoke().Select(item => item.ToString()));
                Assert.Empty(pipeline.Streams.Error);
            }

            var witness = references.Entries.Single(row => row.Kind == "Splat key").Witness!;
            Assert.True(await witness.IsCurrentAsync(Token));
            await File.AppendAllTextAsync(helper.Path!, "\n# changed after review", Token);
            Assert.False(await witness.IsCurrentAsync(Token));

            async Task<WorkspaceSource> Write(string name, string text)
            {
                var path = Path.Combine(root.FullName, name);
                await File.WriteAllTextAsync(path, text, Token);
                return new(path, name, text, null);
            }
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("script")]
    [InlineData("module")]
    public async Task ResolvesCompanionScriptsAndQualifiedModuleExports(string ownerKind)
    {
        using var files = WorkspaceModuleRenameTests.Files.Create();
        var owner = await files.WriteAsync(ownerKind == "module" ? "Relay.psm1" : "Relay.ps1",
            ownerKind == "module" ? Function + "\nExport-ModuleMember -Function Get-RelayStatus" : "param([int] $Timeout)\n$Timeout");
        var caller = await files.WriteAsync("Report.ps1", ownerKind == "module"
            ? "Import-Module \"$PSScriptRoot/Relay.psm1\"\nRelay\\Get-RelayStatus -Timeout 12"
            : "& \"$PSScriptRoot/Relay.ps1\" -Timeout 12");
        await using var session = new PowerShellSession("rename-parameter-import");
        var request = new WorkspaceReferenceRequest(files.Root, caller, caller.Text.IndexOf("-Timeout", StringComparison.Ordinal) + 2,
            new([owner, caller], 0, false), []);
        var result = await session.AnalyzeWorkspaceRenameAsync(request, New, Token);
        Assert.True(result.References is not null, result.Message);
        Assert.Equal(2, result.References.Entries.Select(entry => entry.Source).Distinct().Count());
        Assert.Equal("Argument", Assert.Single(result.References.Entries.Where(entry => entry.Source == caller)).Kind);
    }

    [Theory]
    [InlineData("Get-RelayStatus -Tim 9", "abbreviated")]
    [InlineData("Get-RelayStatus -WindowSeconds 9", "conflicting")]
    [InlineData("$params = @{ Timeout = 9 }; Get-RelayStatus @params; Get-RelayStatus @params", "splat")]
    [InlineData("& $command -Timeout 9", "dynamic invocation")]
    [InlineData("& \"$command\" -Timeout 9", "dynamic invocation")]
    [InlineData(". Get-RelayStatus -Timeout 9", "dot-invoked")]
    [InlineData(". Get-RelayStatus 9", "dot-invoked")]
    [InlineData("$PSDefaultParameterValues['Get-RelayStatus:Timeout'] = 12", "default parameter values")]
    [InlineData("function Get-Peer { $Timeout }", "caller's parameter scope")]
    public async Task AmbiguousCallersBlockTheEntirePreview(string tail, string failure)
    {
        using var files = WorkspaceModuleRenameTests.Files.Create();
        var source = await files.WriteAsync("Relay.ps1", Function + "\n" + tail);
        await using var session = new PowerShellSession("rename-parameter-refusal");
        var request = new WorkspaceReferenceRequest(files.Root, source, source.Text.IndexOf("$Timeout", StringComparison.Ordinal) + 2,
            new([source], 0, false), []);
        var result = await session.AnalyzeWorkspaceRenameAsync(request, New, Token);
        Assert.Null(result.References);
        Assert.Contains(failure, result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("$WindowSeconds = 12", "conflicting variable")]
    [InlineData("$PSBoundParameters[$key]", "PSBoundParameters")]
    [InlineData("ForEach-Object { $Timeout }", "nested scope")]
    [InlineData("Get-Variable Timeout", "indirect variable")]
    public async Task UnverifiedVariableUsesBlockTheEntirePreview(string body, string failure)
    {
        using var files = WorkspaceModuleRenameTests.Files.Create();
        var source = await files.WriteAsync("Relay.ps1", $"function Get-RelayStatus {{ param($Timeout) {body} }}");
        await using var session = new PowerShellSession("rename-parameter-scope");
        var request = new WorkspaceReferenceRequest(files.Root, source, source.Text.IndexOf("$Timeout", StringComparison.Ordinal) + 2,
            new([source], 0, false), []);
        var result = await session.AnalyzeWorkspaceRenameAsync(request, New, Token);
        Assert.Null(result.References);
        Assert.Contains(failure, result.Message, StringComparison.OrdinalIgnoreCase);
    }
}
