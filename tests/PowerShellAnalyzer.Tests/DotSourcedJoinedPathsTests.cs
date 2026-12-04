using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class DotSourcedJoinedPathsTests
{
    private const string Joined = ". (Join-Path $PSScriptRoot 'Helpers.ps1')\n";
    private const string Assigned = "$helperPath = Join-Path $PSScriptRoot 'Helpers.ps1'\n. $helperPath\n";
    private const string Function = "Get-PsaRelayCheckpoint";
    private const string Declaration = """
        function Get-PsaRelayCheckpoint {
            param([ValidateSet('North Pier','South Pier')][string]$Station)
            [pscustomobject]@{ RelayStation = $Station; FieldStatus = 'Ready' }
        }
        """;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(Joined, false)]
    [InlineData(Assigned, false)]
    [InlineData("$helperPath = \"${PSScriptRoot}/Helpers.ps1\"\n. $helperPath\n", false)]
    [InlineData(". (Microsoft.PowerShell.Management\\Join-Path -ChildPath 'Helpers.ps1' -Path ${PSScriptRoot})\n", true)]
    [InlineData("$helperPath = (Join-Path $PSScriptRoot 'Helpers.ps1')\n. $helperPath\n", true)]
    public async Task ProjectsUnexecutedHelpersAndMatchesNativePowerShell(string load, bool nested)
    {
        using var files = new DotSourcedDefinitionFiles();
        var helper = nested ? Path.Combine(Directory.CreateDirectory(Path.Combine(files.Workspace, "Field Notes")).FullName, "Relay.ps1") : files.Helper;
        if (nested) await File.WriteAllTextAsync(files.Helper, ". (Join-Path $PSScriptRoot 'Field Notes/Relay.ps1')", Token);
        await File.WriteAllTextAsync(helper, Declaration, Token);
        await using var session = new PowerShellSession("joined-helpers", null, preloadBundledManagement: true);

        var names = await session.CompleteEditorAsync(Request(files, load + "Get-PsaRelay^Typo # unchanged"), Token);
        var name = Assert.Single(names, entry => entry.CompletionText == Function);
        Assert.Equal((load.Length, "Get-PsaRelayTypo".Length), (name.ReplacementIndex, name.ReplacementLength));
        Assert.True(await name.SourceDiskWitness!.IsCurrentAsync(Token));
        var flag = Assert.Single(await session.CompleteEditorAsync(Request(files, load + Function + " -Sta^"), Token),
            entry => entry.CompletionText == "-Station");
        Assert.True(await flag.SourceDiskWitness!.IsCurrentAsync(Token));
        var choice = Assert.Single(await session.CompleteEditorAsync(Request(files, load + Function + " -Station 'North^'"), Token),
            entry => entry.CompletionText == "'North Pier'");
        Assert.True(await choice.SourceDiskWitness!.IsCurrentAsync(Token));
        var invocation = Request(files, load + Function + " -Station 'North ^Pier'");
        var signature = Assert.IsType<CommandSignatureHelp>(await Signature(session, invocation));
        var relative = nested ? "Field Notes/Relay.ps1" : "Helpers.ps1";
        Assert.Equal(relative, signature.SourceFileName);
        Assert.Equal("Station", Assert.Single(signature.Signatures).ActiveParameter);
        Assert.True(await signature.SourceDiskWitness!.IsCurrentAsync(Token));
        var definition = Assert.IsType<DotSourcedDefinitionLocation>(await Definition(session, files, load));
        Assert.Equal(helper, definition.Target.SourcePath);
        Assert.Equal("function ".Length, definition.NameOffset);
        Assert.True(await definition.DiskWitness!.IsCurrentAsync(Token));

        var caller = new WorkspaceSource(files.Main, "Main.ps1", invocation.Caller.Text, null);
        var actual = new WorkspaceSource(helper, relative, Declaration, null);
        var references = Assert.IsType<WorkspaceReferences>(await session.FindWorkspaceReferencesAsync(new(files.Workspace, caller,
            load.Length + 4, new([caller, actual], 0, false), []), Token));
        Assert.Equal(new[] { actual, caller }, references.Entries.Select(entry => entry.Source));
        var properties = await session.CompleteEditorAsync(Request(files, load + Function + " -Station 'North Pier' | Select-Object -Property Rel^"), Token);
        var property = Assert.Single(properties, item => item.CompletionText == "RelayStation");
        Assert.True(await property.SourceDiskWitness!.IsCurrentAsync(Token));
        var splats = await session.CompleteEditorAsync(Request(files, load + "$options = @{ Sta^ = 'North Pier' }\n" + Function + " @options"), Token);
        Assert.Contains(splats, item => item.CompletionText == "Station" && item.SourceDiskWitness is not null);
        Assert.False(File.Exists(files.ExecutedMarker));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(Function, CommandTypes.Function, false));

        await File.WriteAllTextAsync(files.Main, invocation.Caller.Text, Token);
        var native = Assert.IsType<PSObject>(Assert.Single(await RunAsync(session, $"& '{QuotePath(files.Main)}'")));
        Assert.Equal("North Pier", native.Properties["RelayStation"].Value);
        Assert.Equal("Ready", native.Properties["FieldStatus"].Value);
    }

    [Theory]
    [InlineData("Set-Alias Join-Path Write-Output")]
    [InlineData("$PSDefaultParameterValues['Join-Path:Resolve'] = $true")]
    [InlineData("Set-Location Env:")]
    [InlineData("$helperPath = 'unexpected.ps1'")]
    [InlineData("function Get-PsaRelayCheckpoint { param([string]$LiveOnly) }")]
    [InlineData(null)]
    public async Task CompletionSignatureAndNavigationRetireTheSameStaleProof(string? mutation)
    {
        using var files = new DotSourcedDefinitionFiles();
        await File.WriteAllTextAsync(files.Helper, Declaration, Token);
        await using var session = new PowerShellSession("changed-helper-proof", null, preloadBundledManagement: true);
        var request = Request(files, Assigned + Function + " -Station 'North^'");
        var choice = Assert.Single(await session.CompleteEditorAsync(request, Token), item => item.CompletionText == "'North Pier'");
        var signature = Assert.IsType<CommandSignatureHelp>(await Signature(session, request));
        var definition = Assert.IsType<DotSourcedDefinitionLocation>(await Definition(session, files, Assigned));
        foreach (var witness in new[] { choice.SourceDiskWitness!, signature.SourceDiskWitness!, definition.DiskWitness! })
            Assert.True(await witness.IsCurrentAsync(Token));

        if (mutation is null) await File.WriteAllTextAsync(files.Helper, "function Get-OtherRelay {}", Token);
        else await RunAsync(session, mutation);
        foreach (var witness in new[] { choice.SourceDiskWitness!, signature.SourceDiskWitness!, definition.DiskWitness! })
            Assert.False(await witness.IsCurrentAsync(Token));
        Assert.DoesNotContain(await session.CompleteEditorAsync(request, Token), item => item.CompletionText == "'North Pier'");
        Assert.Null((await Signature(session, request))?.SourceFileName);
        Assert.Null(await Definition(session, files, Assigned));
    }

    [Theory]
    [InlineData(". (Join-Path $PSScriptRoot (Get-Path))\n")]
    [InlineData(". (Join-Path $PSScriptRoot 'Helpers.ps1' -Resolve)\n")]
    [InlineData(". (Join-Path $PSScriptRoot '../Helpers.ps1')\n")]
    [InlineData(". (Join-Path $PSScriptRoot 'Helper*.ps1')\n")]
    [InlineData(". (Join-Path $PSScriptRoot 'Helpers.ps1') &\n")]
    [InlineData("function Join-Path { throw 'untrusted' }\n" + Joined)]
    [InlineData("$helperPath = 'other.ps1'\n" + Assigned)]
    [InlineData("$helperPath = Join-Path $PSScriptRoot 'Helpers.ps1'\n$helperPath += '.other'\n. $helperPath\n")]
    [InlineData("if ($true) { " + Assigned + "}\n")]
    public async Task NeverProjectsComputedOrUnprovenHelpers(string load)
    {
        using var files = new DotSourcedDefinitionFiles();
        await File.WriteAllTextAsync(files.Helper, Declaration, Token);
        await using var session = new PowerShellSession("unproven-helper", null, preloadBundledManagement: true);
        var request = Request(files, load + Function + " -Station 'North^'");
        Assert.DoesNotContain(await session.CompleteEditorAsync(request, Token), item => item.CompletionText == "'North Pier'");
        Assert.Null(await Signature(session, request));
        Assert.Null(await Definition(session, files, load));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(Function, CommandTypes.Function, false));
    }

    private static WorkspaceCompletionRequest Request(DotSourcedDefinitionFiles files, string text) =>
        new(files.Workspace, new(files.Main, text.Replace("^", "", StringComparison.Ordinal), 3), text.IndexOf('^'), []);

    private static Task<CommandSignatureHelp?> Signature(PowerShellSession session, WorkspaceCompletionRequest request) =>
        session.GetEditorCommandSignatureHelpAsync(new(request.WorkspaceRoot, request.Caller, request.CaretOffset, []), Token);

    private static Task<DotSourcedDefinitionLocation?> Definition(PowerShellSession session, DotSourcedDefinitionFiles files, string load)
    {
        var call = Request(files, load + "Get-Psa^RelayCheckpoint -Station 'North Pier'");
        return session.GetDotSourcedDefinitionAsync(new(call.WorkspaceRoot, call.Caller, call.CaretOffset, []), Token);
    }

    private static string QuotePath(string path) => path.Replace("'", "''", StringComparison.Ordinal);

    private static async Task<IReadOnlyList<object?>> RunAsync(PowerShellSession session, string script)
    {
        var events = await session.ExecuteAsync(new(script), Token);
        ExecutionSummary? summary = null;
        await foreach (var item in events.ReadAllAsync(Token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
            if (item is ExecutionCompletedEvent completed) summary = completed.Summary;
        }
        return Assert.IsType<ExecutionSummary>(summary).OutputObjects;
    }
}
