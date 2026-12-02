using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceScriptInvocationTests
{
    internal const string Call = "& \"$PSScriptRoot/jobs/Route plan.ps1\"";
    internal const string Definition = """
        # Dispatch a named route.
        [CmdletBinding(DefaultParameterSetName = 'ByRegion')]
        param(
            [Parameter(Mandatory, ParameterSetName = 'ByRegion')]
            [Alias('Zone')]
            [ValidateSet('North Lab', 'North Ridge', 'South Bay')]
            [string] $Region,
            [Parameter(Mandatory, ParameterSetName = 'ById')]
            [int] $RouteId,
            [switch] $IncludeMap
        )
        [IO.File]::WriteAllText([IO.Path]::Combine($PSScriptRoot, 'ran.txt'), 'ran')
        "bound:$($PSCmdlet.ParameterSetName):${Region}:$RouteId"
        """;

    [Fact]
    public async Task ShowsParameterNamesLiteralChoicesAndSignatureWithoutRunningTheTarget()
    {
        using var files = new Files();
        await using var session = new PowerShellSession("workspace-script");
        var token = TestContext.Current.CancellationToken;
        var request = files.Request("$count = 1\n" + Call + " -Reg^Wrong -IncludeMap");
        var region = Assert.Single(await session.CompleteEditorAsync(request, token));
        Assert.Equal("-Region", region.CompletionText);
        Assert.Equal("-RegWrong", request.Caller.Text.Substring(region.ReplacementIndex, region.ReplacementLength));
        Assert.Equal(CompletionKind.ParameterName, region.Kind);
        Assert.True(await Assert.IsAssignableFrom<IDefinitionDiskWitness>(region.SourceDiskWitness).IsCurrentAsync(token));

        var all = await session.CompleteEditorAsync(files.Request(Call + " -^"), token);
        Assert.Equal(new[] { "-Region", "-RouteId", "-IncludeMap" }, all.Take(3).Select(row => row.CompletionText));
        Assert.Contains(all, row => row.CompletionText == "-Verbose");
        var values = await session.CompleteEditorAsync(files.Request(Call + " -Zone 'North^Oops' -IncludeMap"), token);
        Assert.Equal(new[] { "'North Lab'", "'North Ridge'" }, values.Select(row => row.CompletionText));
        Assert.All(values, row => Assert.Equal(CompletionKind.ParameterValue, row.Kind));
        Assert.Equal(3, (await session.CompleteEditorAsync(files.Request(Call + " -Region ^"), token)).Count);

        var signature = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(
            files.Signature(Call + " -Zone 'North ^Lab' -IncludeMap"), token));
        Assert.Equal(CommandSignatureSource.LocalScriptDisk, signature.Source);
        Assert.Equal("jobs/Route plan.ps1", signature.SourceFileName);
        var set = Assert.Single(signature.Signatures);
        Assert.Equal(("ByRegion", "Region"), (set.Name, set.ActiveParameter));
        Assert.True(Assert.Single(set.Parameters, item => item.Name == "Region").IsMandatory);
        Assert.False(File.Exists(files.ExecutionMarker));

        // Invoke the real SDK only after checking the passive projections.
        var caller = Call + " -Zone 'North Lab' -IncludeMap";
        await File.WriteAllTextAsync(files.Caller, caller, token);
        var events = await session.ExecuteAsync(new ExecutionRequest("& '" + files.Caller.Replace("'", "''", StringComparison.Ordinal) + "'"), token);
        ExecutionSummary? summary = null;
        await foreach (var item in events.ReadAllAsync(token))
        {
            if (item is ExecutionCompletedEvent completed) summary = completed.Summary;
        }
        Assert.NotNull(summary);
        Assert.Empty(summary.Errors);
        Assert.Equal("bound:ByRegion:North Lab:0", Assert.Single(summary.OutputObjects));
        Assert.True(File.Exists(files.ExecutionMarker));
    }

    [Fact]
    public async Task AbsoluteCallUsesUnsavedTargetAndNavigationCarriesAnExactWitness()
    {
        using var files = new Files();
        await using var session = new PowerShellSession("workspace-script-draft");
        var token = TestContext.Current.CancellationToken;
        var draft = new WorkspaceScriptSnapshot(files.Target, "# Unsaved revision\nparam([string] $DraftChannel)\n'Do not run'", 7);
        var literal = $"& '{files.Target}'";
        var completion = Assert.Single(await session.CompleteEditorAsync(files.Request(literal + " -D^", draft), token));
        Assert.Equal("-DraftChannel", completion.CompletionText);
        var help = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(
            files.Signature(literal + " -DraftChannel ^", draft), token));
        Assert.Equal(CommandSignatureSource.LocalScriptDraft, help.Source);

        var marked = literal.Insert(literal.Length - 4, "^");
        var target = Assert.IsType<WorkspaceScriptDefinitionLocation>(await session.GetWorkspaceScriptDefinitionAsync(files.Request(marked, draft), token));
        Assert.True(target.FromOpenDraft);
        Assert.Same(draft, target.Target);
        Assert.StartsWith("param(", target.Target.Text[target.Offset..]);
        var disk = Assert.IsType<WorkspaceScriptDefinitionLocation>(await session.GetWorkspaceScriptDefinitionAsync(files.Request(marked), token));
        Assert.False(disk.FromOpenDraft);
        Assert.True(await disk.DiskWitness.IsCurrentAsync(token));
        await File.WriteAllTextAsync(files.Target, "param($Changed)\n", token);
        Assert.False(await disk.DiskWitness.IsCurrentAsync(token));
        Assert.True(await target.DiskWitness.IsCurrentAsync(token));
        File.Delete(files.Target);
        Assert.False(await target.DiskWitness.IsCurrentAsync(token));
    }

    [Theory]
    [InlineData("$PSScriptRoot = 'elsewhere'\n" + Call + " -Reg^")]
    [InlineData("Set-Location '/'\n" + Call + " -Reg^")]
    [InlineData("& './jobs/Route plan.ps1' -Reg^")]
    [InlineData("& \"$PSScriptRoot/../jobs/Route plan.ps1\" -Reg^")]
    [InlineData("& \"$PSScriptRoot/jobs/$name.ps1\" -Reg^")]
    [InlineData(Call + " @splat -Reg^")]
    [InlineData(Call + " # -Reg^")]
    [InlineData(Call + " -Region $(Write-Output -Reg^) ")]
    public async Task DoesNotInferTargetOrBindingThroughUnverifiedSyntax(string text)
    {
        using var files = new Files();
        await using var session = new PowerShellSession("workspace-script-unverified");
        var token = TestContext.Current.CancellationToken;
        var rows = await session.CompleteEditorAsync(files.Request(text), token);
        Assert.DoesNotContain(rows, item => item.SourceDiskWitness is not null);
    }

    [Fact]
    public async Task AliasWithAnAbsolutePathNameSuppressesAllWorkspaceProjections()
    {
        using var files = new Files();
        await using var session = new PowerShellSession("workspace-script-alias");
        var token = TestContext.Current.CancellationToken;
        var path = files.Target.Replace("'", "''", StringComparison.Ordinal);
        var call = $"& '{path}'";
        var alias = $"Set-Alias -Name '{path}' -Value Write-Output";
        var normal = files.Request(call + " -Reg^");
        Assert.Contains(await session.CompleteEditorAsync(normal, token), item => item.SourceDiskWitness is not null);
        Assert.DoesNotContain(await session.CompleteEditorAsync(files.Request(alias + "\n" + call + " -Reg^"), token),
            item => item.SourceDiskWitness is not null);

        var setup = await session.ExecuteAsync(new ExecutionRequest(alias + "\n" + call + " 'alias route'"), token);
        await foreach (var item in setup.ReadAllAsync(token))
        {
            if (item is not ExecutionCompletedEvent completed) continue;
            Assert.Empty(completed.Summary.Errors);
            Assert.Equal("alias route", Assert.Single(completed.Summary.OutputObjects));
        }
        Assert.DoesNotContain(await session.CompleteEditorAsync(normal, token), item => item.SourceDiskWitness is not null);
        Assert.Null(await session.GetEditorCommandSignatureHelpAsync(files.Signature(call + " -Region ^"), token));
        Assert.Null(await session.GetWorkspaceScriptDefinitionAsync(files.Request(call.Insert(call.Length - 4, "^")), token));
        Assert.False(File.Exists(files.ExecutionMarker));
    }

    internal sealed class Files : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateDirectory(Path.Combine(TestPaths.FindRepoRoot(), "Agentworking",
            $"script-intellisense-{Guid.NewGuid():N}"));
        public string Root => _root.FullName;
        public string Caller => Path.Combine(Root, "Dispatch.ps1");
        public string Target => Path.Combine(Root, "jobs", "Route plan.ps1");
        public string ExecutionMarker => Path.Combine(Root, "jobs", "ran.txt");

        public Files()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Target)!);
            File.WriteAllText(Caller, "# Saved caller\n");
            File.WriteAllText(Target, Definition);
        }

        public WorkspaceCompletionRequest Request(string marked, params WorkspaceScriptSnapshot[] drafts) =>
            new(Root, new(Caller, marked.Replace("^", string.Empty, StringComparison.Ordinal), 1), marked.IndexOf('^'), drafts);

        public WorkspaceSignatureHelpRequest Signature(string marked, params WorkspaceScriptSnapshot[] drafts)
        {
            var request = Request(marked, drafts);
            return new(Root, request.Caller, request.CaretOffset, drafts);
        }

        public void Dispose() => _root.Delete(recursive: true);
    }
}
