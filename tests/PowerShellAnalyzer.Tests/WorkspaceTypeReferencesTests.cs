using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceTypeReferencesTests
{
    private const string UsingModule = "using module './Readings.psm1'\n";
    private const string Definitions = SourceTypeDefinitionTests.Definitions;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FindsTheVerifiedTypeInConstraintsGenericArgumentsAndConstructorReceivers(bool fromDeclaration)
    {
        using var files = WorkspaceModuleRenameTests.Files.Create();
        var module = await files.WriteAsync("Readings.psm1", Definitions);
        var caller = await files.WriteAsync("Report.ps1", UsingModule + """
            [PsaNavigationRecord] $record = [PsaNavigationRecord]::new()
            [System.Collections.Generic.List[PsaNavigationRecord[]]] $history = $null
            class PsaLocalInspection : PsaNavigationRecord {}
            'PsaNavigationRecord' # Not a type use.
            """);
        await files.WriteAsync("Unrelated.ps1", "class PsaNavigationRecord {}\n[PsaNavigationRecord]::new()");
        await files.WriteAsync("NoTypeImport.ps1", "Import-Module './Readings.psm1'\n[PsaNavigationRecord]::new()");
        await files.WriteAsync("UnknownModule.ps1", "using module './Missing.psm1'\n[PsaNavigationRecord]::new()");
        var request = fromDeclaration ? files.Request(module, "PsaNavigationRecord") : files.Request(caller, "PsaNavigationRecord");
        await using var session = new PowerShellSession("workspace-type-references");
        var result = Assert.IsType<WorkspaceReferences>(await session.FindWorkspaceTypeReferencesAsync(request, Token));
        Assert.True(result.IsSourceType);
        Assert.Equal("PsaNavigationRecord", result.Name);
        Assert.Equal(module, result.Entries[0].Source);
        Assert.Equal("Type declaration", result.Entries[0].Kind);
        Assert.Equal(module.Text.IndexOf("PsaNavigationRecord", StringComparison.Ordinal), result.Entries[0].Offset);
        var uses = result.Entries.Skip(1).ToArray();
        Assert.Equal(4, uses.Length);
        Assert.All(uses, site =>
        {
            Assert.Same(caller, site.Source);
            Assert.Equal("PsaNavigationRecord", caller.Text.Substring(site.Offset, site.Length));
            Assert.Equal("Type reference", site.Kind);
            Assert.NotNull(site.Witness);
        });
        Assert.Equal(1, result.SkippedSources);
        using var native = System.Management.Automation.PowerShell.Create();
        native.Runspace = session.NativeRunspace;
        Assert.Empty(native.AddCommand("Get-Module").AddParameter("Name", "Readings").Invoke());
    }

    [Theory]
    [InlineData("Format([int]", "PsaNavigationRecord.Format", "Format", "Format(42)")]
    [InlineData("$Station", "PsaNavigationBase.Station", "$Station", "Station")]
    [InlineData("Verified }", "PsaNavigationMode.Verified", "Verified", "Verified")]
    [InlineData("PsaNavigationRecord([int]", "PsaNavigationRecord.new", "PsaNavigationRecord", "new(5)")]
    public async Task MatchesTheExactMemberAndOverloadAcrossFiles(string declaration, string label, string token, string expectedUse)
    {
        using var files = WorkspaceModuleRenameTests.Files.Create();
        var module = await files.WriteAsync("Readings.psm1", Definitions);
        var caller = await files.WriteAsync("Report.ps1", UsingModule + """
            [PsaNavigationRecord]::new().Format(42)
            [PsaNavigationRecord]::new().Format('local label')
            [PsaNavigationRecord]::new().Format($dynamic)
            [PsaNavigationRecord]::new().Station
            [PsaNavigationMode]::Verified
            [PsaNavigationRecord]::new(5)
            """);
        await files.WriteAsync("Unrelated.ps1", "class PsaNavigationRecord { [string] Format([int] $value) { return 'other' } }\n" +
            "[PsaNavigationRecord]::new().Format(42)");
        var request = files.Request(module, declaration);
        await using var session = new PowerShellSession("workspace-member-references");
        var result = Assert.IsType<WorkspaceReferences>(await session.FindWorkspaceTypeReferencesAsync(request, Token));
        Assert.Equal(label, result.Name);
        Assert.Equal("Member declaration", result.Entries[0].Kind);
        Assert.Equal(token, module.Text.Substring(result.Entries[0].Offset, result.Entries[0].Length));
        var site = Assert.Single(result.Entries, entry => entry.Source == caller);
        Assert.Equal(caller.Text.IndexOf(expectedUse, StringComparison.Ordinal), site.Offset);
        Assert.Equal("Member reference", site.Kind);
        Assert.Equal(label.EndsWith(".Station", StringComparison.Ordinal) ? 3 : 2, result.Entries.Count);
        if (label.EndsWith(".Format", StringComparison.Ordinal)) Assert.Equal(1, result.UnresolvedTypeSites);
    }

    [Fact]
    public async Task RetainsTheQueriedUseAfterTheReferenceBudgetIsReached()
    {
        using var files = WorkspaceModuleRenameTests.Files.Create();
        await files.WriteAsync("Readings.psm1", Definitions);
        const string line = "[PsaNavigationRecord]::new()\n";
        var caller = await files.WriteAsync("Report.ps1", UsingModule + string.Concat(Enumerable.Repeat(line, 300)));
        var selected = caller.Text.LastIndexOf("PsaNavigationRecord", StringComparison.Ordinal);
        var request = files.Request(caller, "PsaNavigationRecord") with { Caret = selected + 1 };
        await using var session = new PowerShellSession("workspace-type-reference-limit");
        var result = Assert.IsType<WorkspaceReferences>(await session.FindWorkspaceTypeReferencesAsync(request, Token));
        Assert.True(result.LimitReached);
        Assert.Equal(258, result.Entries.Count);
        Assert.Equal(selected, result.Entries[1].Offset);
        Assert.Single(result.Entries, site => site.Source == caller && site.Offset == selected);
    }

    [Fact]
    public async Task AnImportAndAnInferredReceiverBothInvalidateAnExistingReference()
    {
        using var files = WorkspaceModuleRenameTests.Files.Create();
        var module = await files.WriteAsync("Readings.psm1", Definitions);
        var caller = await files.WriteAsync("Report.ps1", UsingModule + """
            $reading = [PsaNavigationRecord]::new()
            $reading.Station
            """);
        var request = files.Request(caller, "Station");
        await using var session = new PowerShellSession("workspace-type-reference-witness");
        var result = Assert.IsType<WorkspaceReferences>(await session.FindWorkspaceTypeReferencesAsync(request, Token));
        Assert.True(await result.AnchorWitness!.IsCurrentAsync(Token));
        var site = Assert.Single(result.Entries, entry => entry.Source == caller);
        Assert.True(await site.Witness!.IsCurrentAsync(Token));
        session.NativeRunspace.SessionStateProxy.SetVariable("reading", "live");
        Assert.False(await site.Witness.IsCurrentAsync(Token));
        Assert.Null(await session.FindWorkspaceTypeReferencesAsync(request, Token));
        session.NativeRunspace.SessionStateProxy.PSVariable.Remove("reading");
        Assert.True(await site.Witness.IsCurrentAsync(Token));
        await File.AppendAllTextAsync(module.Path!, "\n# Another version of the module", Token);
        Assert.False(await site.Witness.IsCurrentAsync(Token));
    }
}
