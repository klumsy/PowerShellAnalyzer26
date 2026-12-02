using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceRelativeInvocationTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("& './jobs/Route plan.ps1'", false)]
    [InlineData(". '../jobs/Route plan.ps1'", true)]
    [InlineData("& '.\\jobs\\Route plan.ps1'", false)]
    public async Task CompanionScriptCompletionSignatureAndNavigationFollowTheRunspaceLocation(string invocation, bool subdirectory)
    {
        using var files = new WorkspaceScriptInvocationTests.Files();
        await using var session = new PowerShellSession("relative-script");
        var elsewhere = Directory.CreateDirectory(Path.Combine(files.Root, "Elsewhere")).FullName;
        var location = subdirectory ? elsewhere : files.Root;
        await WorkspaceScriptModuleRequirementsTests.SetLocationAsync(session, location);
        var req = files.Request(invocation + " -Reg^ionTypo # keep this");
        var candidate = Assert.Single(await session.CompleteEditorAsync(req, Token), row => row.CompletionText == "-Region");
        Assert.Equal("-RegionTypo", req.Caller.Text.Substring(candidate.ReplacementIndex, candidate.ReplacementLength));
        var witness = Assert.IsAssignableFrom<IDefinitionDiskWitness>(candidate.SourceDiskWitness);
        Assert.True(await witness.IsCurrentAsync(Token));
        var choices = await session.CompleteEditorAsync(files.Request(invocation + " -Zone 'North^Ty'"), Token);
        Assert.Equal(new[] { "'North Lab'", "'North Ridge'" }, choices.Select(row => row.CompletionText));
        var signature = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(
            files.Signature(invocation + " -Zone 'North ^Lab'"), Token));
        Assert.Equal(("jobs/Route plan.ps1", "Region"), (signature.SourceFileName, Assert.Single(signature.Signatures).ActiveParameter));
        var target = Assert.IsType<WorkspaceScriptDefinitionLocation>(await session.GetWorkspaceScriptDefinitionAsync(
            files.Request(invocation.Insert(invocation.IndexOf("Route plan", StringComparison.Ordinal) + 2, "^")), Token));
        Assert.Equal(files.Target, target.Target.SourcePath);
        Assert.False(File.Exists(files.ExecutionMarker));

        await WorkspaceScriptModuleRequirementsTests.SetLocationAsync(session, subdirectory ? files.Root : elsewhere);
        Assert.False(await witness.IsCurrentAsync(Token));
        Assert.False(await signature.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.False(await target.DiskWitness.IsCurrentAsync(Token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(req, Token), row => row.SourceDiskWitness is not null);

        await WorkspaceScriptModuleRequirementsTests.SetLocationAsync(session, location);
        var actual = await RunAsync(session, invocation + " -Zone 'North Lab'");
        Assert.Equal("bound:ByRegion:North Lab:0", Assert.Single(actual));
        Assert.True(File.Exists(files.ExecutionMarker));
    }

    [Fact]
    public async Task DifferentSameNamedScriptAndProviderChangesCannotReuseVerifiedRows()
    {
        using var files = new WorkspaceScriptInvocationTests.Files();
        await using var session = new PowerShellSession("relative-script-twins");
        var elsewhere = Directory.CreateDirectory(Path.Combine(files.Root, "Alternate")).FullName;
        Directory.CreateDirectory(Path.Combine(elsewhere, "jobs"));
        var otherScript = Path.Combine(elsewhere, "jobs", "Route plan.ps1");
        await File.WriteAllTextAsync(otherScript, "param([string] $Dock)\n'Do not run'", Token);
        const string call = "& './jobs/Route plan.ps1'";
        await WorkspaceScriptModuleRequirementsTests.SetLocationAsync(session, files.Root);
        var first = Assert.Single(await session.CompleteEditorAsync(files.Request(call + " -Reg^"), Token));
        Assert.NotNull(first.SourceDiskWitness);
        await WorkspaceScriptModuleRequirementsTests.SetLocationAsync(session, elsewhere);
        Assert.False(await first.SourceDiskWitness!.IsCurrentAsync(Token));
        var second = Assert.Single(await session.CompleteEditorAsync(files.Request(call + " -Do^"), Token));
        Assert.Equal("-Dock", second.CompletionText);
        await WorkspaceScriptModuleRequirementsTests.SetLocationAsync(session, "Env:");
        Assert.False(await second.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(files.Request(call + " -D^"), Token), row => row.SourceDiskWitness is not null);
        Assert.False(File.Exists(files.ExecutionMarker));
    }

    [Fact]
    public async Task LateAliasAndPathsLeavingTheWorkspaceCannotAuthorizeAPassiveScriptProjection()
    {
        using var files = new WorkspaceScriptInvocationTests.Files();
        await using var session = new PowerShellSession("relative-script-alias");
        await WorkspaceScriptModuleRequirementsTests.SetLocationAsync(session, files.Root);
        const string call = "& './jobs/Route plan.ps1'";
        var request = files.Request(call + " -Reg^");
        var completion = Assert.Single(await session.CompleteEditorAsync(request, Token));
        Assert.True(await completion.SourceDiskWitness!.IsCurrentAsync(Token));
        await RunAsync(session, "Set-Alias -Name './jobs/Route plan.ps1' -Value Write-Output");
        Assert.False(await completion.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(request, Token), row => row.SourceDiskWitness is not null);
        var rootBounce = "& '../" + Path.GetFileName(files.Root) + "/jobs/Route plan.ps1' -Reg^";
        Assert.DoesNotContain(await session.CompleteEditorAsync(files.Request(rootBounce), Token), row => row.SourceDiskWitness is not null);
        Assert.DoesNotContain(await session.CompleteEditorAsync(files.Request("& './jobs/../jobs/Route plan.ps1' -Reg^"), Token),
            row => row.SourceDiskWitness is not null);
    }

    [Fact]
    public async Task RelativeImportUsesExportMetadataBeforeImportAndChecksLocationAndNativeDefaultsAgain()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await using var session = new PowerShellSession("relative-module");
        var other = Directory.CreateDirectory(Path.Combine(files.Root, "Elsewhere")).FullName;
        const string import = "Import-Module -Name './Network.psd1' -Force\n";
        const string call = "Network\\Get-PsaRouteStatus";
        await WorkspaceScriptModuleRequirementsTests.SetLocationAsync(session, files.Root);
        var completion = files.Request(import + call + " -Region Ea^Typo");
        var row = Assert.Single(await session.CompleteEditorAsync(completion, Token), item => item.CompletionText == "'East Lab'");
        Assert.Equal("EaTypo", completion.Caller.Text.Substring(row.ReplacementIndex, row.ReplacementLength));
        var request = files.Request(import + call + " -Region ^");
        var help = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(
            new(request.WorkspaceRoot, request.Caller, request.CaretOffset, request.OpenScripts), Token));
        Assert.Equal("Region", Assert.Single(help.Signatures).ActiveParameter);
        var location = Assert.IsType<WorkspaceModuleDefinitionLocation>(await session.GetWorkspaceModuleDefinitionAsync(files.Request(import + call + "^"), Token));
        Assert.EndsWith("Route.psm1", location.Target.SourcePath);
        var checkedCall = new WorkspaceSource(request.Caller.SourcePath, "Caller.ps1", request.Caller.Text, null);
        var declaration = new WorkspaceSource(location.Target.SourcePath, "Route.psm1", location.Target.Text, null);
        var references = Assert.IsType<WorkspaceReferences>(await session.FindWorkspaceReferencesAsync(new(files.Root, checkedCall,
            checkedCall.Text.IndexOf(call, StringComparison.Ordinal), new([checkedCall, declaration], 0, false), []), Token));
        Assert.Equal(new[] { declaration, checkedCall }, references.Entries.Select(entry => entry.Source));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("Get-PsaRouteStatus", CommandTypes.Function, nameIsPattern: false));

        await WorkspaceScriptModuleRequirementsTests.SetLocationAsync(session, other);
        Assert.False(await row.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.False(await help.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.False(await location.DiskWitness!.IsCurrentAsync(Token));
        Assert.False(await references.Entries[1].Witness!.IsCurrentAsync(Token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(completion, Token), item => item.SourceDiskWitness is not null);
        await WorkspaceScriptModuleRequirementsTests.SetLocationAsync(session, files.Root);
        await RunAsync(session, "$PSDefaultParameterValues = @{'Import-Module:Prefix'='Shadowed'}");
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(completion, Token), item => item.SourceDiskWitness is not null);
        var actual = await RunAsync(session, "$PSDefaultParameterValues = @{}\n" + import +
            "(Get-Command 'Network\\Get-PsaRouteStatus').Parameters.ContainsKey('Region')");
        Assert.True(Assert.IsType<bool>(Assert.Single(actual)));
    }

    private static async Task<IReadOnlyList<object?>> RunAsync(PowerShellSession session, string source)
    {
        var events = await session.ExecuteAsync(new(source), Token);
        ExecutionSummary? summary = null;
        await foreach (var item in events.ReadAllAsync(Token))
            if (item is ExecutionCompletedEvent completed) summary = completed.Summary;
        var result = Assert.IsType<ExecutionSummary>(summary);
        Assert.Empty(result.Errors);
        return result.OutputObjects;
    }
}
