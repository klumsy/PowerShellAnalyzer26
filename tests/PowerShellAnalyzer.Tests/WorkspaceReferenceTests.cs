using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceReferenceTests
{
    private const string CommandName = "Get-PsaSignal";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false, "function")]
    [InlineData(true, "function")]
    [InlineData(false, "filter")]
    public async Task FindsExactLocalCallsFromTheDeclarationOrInvocation(bool fromCall, string declaration)
    {
        var text = $$"""
            Get-PsaSignal
            {{declaration}} Get-PsaSignal { 'sample' }
            GET-PSASIGNAL
            'Get-PsaSignal'
            # Get-PsaSignal
            & 'Get-PsaSignal'
            Get-PsaSignal -Verbose
            """;
        var source = new WorkspaceSource(null, "scratch.ps1", text, null);
        var unrelated = new WorkspaceSource(null, "other.ps1", "function Get-PsaSignal {}\nGet-PsaSignal", null);
        var offset = fromCall ? text.IndexOf("GET-PSASIGNAL", StringComparison.Ordinal)
            : text.IndexOf(declaration + " ", StringComparison.Ordinal) + declaration.Length + 1;
        var request = new WorkspaceReferenceRequest(null, source, offset,
            new([source, unrelated], 0, false), []);

        await using var session = new PowerShellSession("source-references-local");
        var results = Assert.IsType<WorkspaceReferences>(await session.FindWorkspaceReferencesAsync(request, Token));
        Assert.Equal(CommandName, results.Name);
        Assert.Equal([2, 3, 7], results.Entries.Select(row => row.Line));
        Assert.Equal([true, false, false], results.Entries.Select(row => row.IsDeclaration));
        Assert.All(results.Entries, row =>
        {
            Assert.Same(source, row.Source);
            Assert.Equal(CommandName, text.Substring(row.Offset, row.Length), ignoreCase: true);
        });
        Assert.Null(await session.FindWorkspaceReferencesAsync(request with { Caret = 1 }, Token));
        Assert.Null(await session.FindWorkspaceReferencesAsync(
            request with { Caret = text.IndexOf("# Get-", StringComparison.Ordinal) + 3 }, Token));
    }

    [Theory]
    [InlineData("Get-PsaSignal")]
    [InlineData("$result = @(Get-PsaSignal)")]
    public async Task FindsDotSourcedCallsAgainstAnOpenDraftAndDoesNotLoadOrExecuteIt(string invocation)
    {
        var root = CreateWorkspace();
        try
        {
            var helperPath = Path.Combine(root.FullName, "Helpers.ps1");
            var marker = Path.Combine(root.FullName, "executed.txt");
            await File.WriteAllTextAsync(helperPath, "function Get-DiskSignal {}", Token);
            var helper = new WorkspaceSource(helperPath, "Helpers.ps1",
                $"function {CommandName} {{ [IO.File]::WriteAllText('{marker}', 'unexpected') }}", null);
            var caller = new WorkspaceSource(Path.Combine(root.FullName, "Caller.ps1"), "Caller.ps1",
                "$setup = @{ Region = 'Ridge' }\n. \"$PSScriptRoot/Helpers.ps1\"\n$mode = 'Quiet'\n" + invocation, null);
            var shadow = caller with { Path = Path.Combine(root.FullName, "Unrelated.ps1"),
                Text = ". \"$PSScriptRoot/Helpers.ps1\"\nfunction Get-PsaSignal {}\nGet-PsaSignal" };
            await File.WriteAllTextAsync(caller.Path!, caller.Text, Token);
            await File.WriteAllTextAsync(shadow.Path!, shadow.Text, Token);
            var request = new WorkspaceReferenceRequest(root.FullName, caller,
                caller.Text.IndexOf(CommandName, StringComparison.Ordinal), new([helper, caller, shadow], 0, false),
                [new(helperPath, helper.Text, 9)]);

            await using var session = new PowerShellSession("source-references-helper");
            var result = Assert.IsType<WorkspaceReferences>(await session.FindWorkspaceReferencesAsync(request, Token));
            Assert.Collection(result.Entries,
                row => { Assert.Same(helper, row.Source); Assert.True(row.IsDeclaration); },
                row => { Assert.Same(caller, row.Source); Assert.Equal(4, row.Line); });
            Assert.False(File.Exists(marker));
            Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(CommandName, CommandTypes.Function, false));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false, "Network\\Get-PsaRouteStatus")]
    [InlineData(true, "Network\\Get-PsaRouteStatus")]
    [InlineData(false, "$result = @(Network\\Get-PsaRouteStatus)")]
    [InlineData(true, "$result = @(Network\\Get-PsaRouteStatus)")]
    public async Task FindsVerifiedQualifiedModuleCallsAndRetainsTheDiskWitness(bool pipeline, string invocation)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        const string name = "Get-PsaRouteStatus";
        const string moduleText = "function Get-PsaRouteStatus { throw 'Do not execute' }\nExport-ModuleMember -Function Get-PsaRouteStatus";
        await File.WriteAllTextAsync(files.ModulePath, moduleText, Token);
        var module = new WorkspaceSource(files.ModulePath, "Route.psm1", moduleText, null);
        var caller = new WorkspaceSource(Path.Combine(files.Root, "Caller.ps1"), "Caller.ps1",
            pipeline ? "begin { Import-Module \"$PSScriptRoot/Network.psd1\" } process { " + invocation + " }"
                : WorkspaceModuleSourceTests.ManifestImport + invocation, null);
        var request = new WorkspaceReferenceRequest(files.Root, caller, caller.Text.LastIndexOf(name, StringComparison.Ordinal),
            new([caller, module], 0, false), []);
        await using var session = new PowerShellSession("source-references-module");
        var result = Assert.IsType<WorkspaceReferences>(await session.FindWorkspaceReferencesAsync(request, Token));
        Assert.Collection(result.Entries,
            row => { Assert.Same(module, row.Source); Assert.True(row.IsDeclaration); },
            row => { Assert.Same(caller, row.Source); Assert.Equal("Network\\" + name, caller.Text.Substring(row.Offset, row.Length)); });
        Assert.True(await result.AnchorWitness!.IsCurrentAsync(Token));
        await File.AppendAllTextAsync(files.ManifestPath, "\n# Dependency changed", Token);
        Assert.False(await result.AnchorWitness!.IsCurrentAsync(Token));
    }

    internal static DirectoryInfo CreateWorkspace() =>
        Directory.CreateDirectory(Path.Combine(TestPaths.FindRepoRoot(), "Agentworking", $"references-{Guid.NewGuid():N}"));
}
