using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceCallHierarchyTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GroupsExactCallsByLexicalOwnerAndDoesNotGuessDynamicCallsOrNestedOwnership()
    {
        const string text = """
            function Get-PsaReading { 17 }
            function Test-PsaRelay { Get-PsaReading }
            function Invoke-PsaRelay {
                function Invoke-PsaDiagnostics { Get-PsaReading }
                Test-PsaRelay
                Test-PsaRelay
                Get-Date
                & $operator
            }
            Invoke-PsaRelay
            """;
        var source = new WorkspaceSource(null, "scratch.ps1", text, null);
        var other = new WorkspaceSource(null, "unrelated.ps1", "function Test-PsaRelay {}\nTest-PsaRelay", null);
        var request = new WorkspaceReferenceRequest(null, source, text.LastIndexOf("Invoke-PsaRelay", StringComparison.Ordinal),
            new([source, other], 0, false), []);
        await using var session = new PowerShellSession("call-hierarchy");
        var hierarchy = Assert.IsType<WorkspaceCallHierarchy>(await session.GetWorkspaceCallHierarchyAsync(request, Token));
        Assert.Equal("Invoke-PsaRelay", hierarchy.Name);
        Assert.Equal(3, hierarchy.Declaration.Line);
        var topLevel = Assert.Single(hierarchy.Callers);
        Assert.Equal("Script body", topLevel.Name);
        Assert.Null(topLevel.Declaration);
        Assert.Equal(10, Assert.Single(topLevel.Sites).Line);
        var callee = Assert.Single(hierarchy.Callees);
        Assert.Equal("Test-PsaRelay", callee.Name);
        Assert.Equal(2, callee.Declaration!.Line);
        Assert.Equal([5, 6], callee.Sites.Select(site => site.Line));
        Assert.All(callee.Sites, site => Assert.True(site.IsSourceCandidate));
        Assert.Equal(1, hierarchy.UnboundOutgoing);
        Assert.False(hierarchy.LimitReached);

        var leaf = Assert.IsType<WorkspaceCallHierarchy>(await session.GetWorkspaceCallHierarchyAsync(
            request with { Caret = text.IndexOf("Get-PsaReading", StringComparison.Ordinal) }, Token));
        Assert.Equal(["Invoke-PsaDiagnostics", "Test-PsaRelay"], leaf.Callers.Select(group => group.Name));
        Assert.Equal([4, 2], leaf.Callers.Select(group => Assert.Single(group.Sites).Line));
        Assert.Empty(leaf.Callees);
        Assert.Null(await session.GetWorkspaceCallHierarchyAsync(
            request with { Caret = text.IndexOf("Get-Date", StringComparison.Ordinal) }, Token));

        var candidate = Assert.IsType<WorkspaceCallHierarchy>(await session.GetWorkspaceCallHierarchyAsync(
            request with { Caret = text.LastIndexOf("Test-PsaRelay", StringComparison.Ordinal) }, Token));
        Assert.True(candidate.IsCandidateAnchor);
        Assert.Equal(2, candidate.Declaration.Line);
        Assert.Equal(2, Assert.Single(candidate.Callers).Sites.Count);
    }

    [Theory]
    [InlineData("function Get-PsaReading { 19 }")]
    [InlineData("Set-Alias Get-PsaReading Get-Date")]
    [InlineData(". './Unverified.ps1'")]
    public async Task OmitsSameFileCandidatesWhenTheSourceCanChangeBindings(string uncertainty)
    {
        var text = $"function Get-PsaReading {{ 17 }}\n{uncertainty}\nfunction Invoke-PsaAudit {{ Get-PsaReading }}";
        var source = new WorkspaceSource(null, "audit.ps1", text, null);
        var sources = new WorkspaceSources([source], 0, false);
        var request = new WorkspaceReferenceRequest(null, source,
            text.IndexOf("Invoke-PsaAudit", StringComparison.Ordinal), sources, []);
        await using var session = new PowerShellSession("ambiguous-call-hierarchy");
        var graph = Assert.IsType<WorkspaceCallHierarchy>(await session.GetWorkspaceCallHierarchyAsync(request, Token));
        Assert.Empty(graph.Callees);
        Assert.Equal(1, graph.UnboundOutgoing);
        Assert.Null(await session.GetWorkspaceCallHierarchyAsync(
            request with { Caret = text.LastIndexOf("Get-PsaReading", StringComparison.Ordinal) }, Token));
    }

    [Theory]
    [InlineData("Network\\Get-PsaRouteStatus")]
    [InlineData("$report = @(Network\\Get-PsaRouteStatus)")]
    public async Task ResolvesAcrossAQualifiedModuleWithoutExecutingItAndRetainsTheWitness(string invocation)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        const string name = "Get-PsaRouteStatus";
        var marker = Path.Combine(files.Root, "module-ran.txt");
        var moduleText = $"# Route fixture\nfunction {name} {{ [IO.File]::WriteAllText('{marker}', 'unexpected') }}\nExport-ModuleMember -Function {name}";
        await File.WriteAllTextAsync(files.ModulePath, moduleText, Token);
        var module = new WorkspaceSource(files.ModulePath, "Route.psm1", moduleText, null);
        var caller = new WorkspaceSource(Path.Combine(files.Root, "Caller.ps1"), "Caller.ps1",
            $"function Invoke-PsaAudit {{\n    Import-Module \"$PSScriptRoot/Network.psd1\"\n    {invocation}\n}}\nInvoke-PsaAudit", null);
        await File.WriteAllTextAsync(caller.Path!, caller.Text, Token);
        var request = new WorkspaceReferenceRequest(files.Root, caller, caller.Text.LastIndexOf("Invoke-PsaAudit", StringComparison.Ordinal),
            new([caller, module], 0, false), []);

        await using var session = new PowerShellSession("module-call-hierarchy");
        var graph = Assert.IsType<WorkspaceCallHierarchy>(await session.GetWorkspaceCallHierarchyAsync(request, Token));
        var outgoing = Assert.Single(graph.Callees);
        Assert.Equal(name, outgoing.Name);
        Assert.Same(module, outgoing.Declaration!.Source);
        Assert.Equal(2, outgoing.Declaration.Line);
        var site = Assert.Single(outgoing.Sites);
        Assert.False(site.IsSourceCandidate);
        Assert.Equal("Network\\" + name, caller.Text.Substring(site.Offset, site.Length));
        Assert.NotNull(site.Witness);
        Assert.True(await site.Witness.IsCurrentAsync(Token));
        Assert.False(File.Exists(marker));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(name, CommandTypes.Function, false));
        await File.AppendAllTextAsync(files.ManifestPath, "\n# Changed dependency", Token);
        Assert.False(await site.Witness.IsCurrentAsync(Token));
    }
}
