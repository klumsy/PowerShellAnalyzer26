using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class SourceHelpTests
{
    internal const string Function = """
        function Get-RelaySummary {
            <#
            .SYNOPSIS
            Summarizes relay observations before shipping the report.
            .DESCRIPTION
            Uses an in-memory observation for authoring and review.
            .PARAMETER Region
            Limits the report to a named region.
            .EXAMPLE
            PS> Get-RelaySummary -Region West |
                Select-Object Signal

            Projects the signal for the West region.
            .EXAMPLE
            ps explorer > processes.txt

            Preserves this redirect as part of the example.
            .INPUTS
            System.String
            .OUTPUTS
            System.Management.Automation.PSCustomObject
            .LINK
            https://example.org/relay
            #>
            [CmdletBinding()]
            param([Alias('Area')][string] $Region = 'West')
            throw 'Do not execute the draft during help lookup.'
        }
        """;
    internal const string Call = "Get-RelaySummary -Area West";

    [Fact]
    public async Task ReadsAuthoredHelpAndStaticParametersWithoutExecutingTheDraft()
    {
        var source = Function + "\n" + Call;
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("source-help-buffer");
        var request = new SourceHelpRequest(source, "relay-draft.ps1", "Get-RelaySummary", Function.Length + 1);
        var article = Assert.IsType<HelpContent>(await session.GetSourceHelpAsync(request, token));
        Assert.Equal("relay-draft.ps1", article.SourceHelpFile);
        Assert.Contains("before shipping", article.Synopsis);
        Assert.Contains("in-memory", Assert.Single(article.DescriptionParagraphs));
        Assert.Contains("-Region", Assert.Single(article.SyntaxItems));
        var parameter = Assert.Single(article.Parameters);
        Assert.Equal("Region", parameter.Name);
        Assert.Equal("Area", Assert.Single(parameter.Aliases));
        Assert.Equal("'West'", parameter.DefaultValue);
        Assert.Contains("named region", Assert.Single(parameter.DescriptionParagraphs));
        Assert.Equal("Get-RelaySummary -Region West |\n    Select-Object Signal", article.Examples[0].Code);
        Assert.Contains("Projects the signal", Assert.Single(article.Examples[0].Remarks));
        Assert.Equal("ps explorer > processes.txt", article.Examples[1].Code);
        Assert.Equal("System.String", Assert.Single(article.InputTypes).Trim());
        Assert.Equal("System.Management.Automation.PSCustomObject", Assert.Single(article.OutputTypes).Trim());
        Assert.Equal("https://example.org/relay", article.OnlineHelpUri);
        Assert.Null(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommand("Get-RelaySummary", System.Management.Automation.CommandTypes.Function));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResolvesVerifiedWorkspaceFilesAndPrefersAnOpenDraft(bool module)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        var target = Path.Combine(files.Root, module ? "Relay.psm1" : "Relay.ps1");
        await File.WriteAllTextAsync(target, Function, token);
        var preamble = module ? "Import-Module \"$PSScriptRoot/Relay.psm1\"" : ". \"$PSScriptRoot/Relay.ps1\"";
        var query = module ? "Relay\\Get-RelaySummary" : "Get-RelaySummary";
        var source = preamble + "\n" + query + " -Area West";
        var workspace = new DotSourcedDefinitionRequest(files.Root, new(files.CallerPath, source, 0), preamble.Length + 1, []);
        var request = new SourceHelpRequest(source, "caller.ps1", query, workspace.CaretOffset, workspace);
        await using var session = new PowerShellSession("source-help-workspace");
        var article = Assert.IsType<HelpContent>(await session.GetSourceHelpAsync(request, token));
        Assert.Equal(Path.GetFileName(target), article.SourceHelpFile);
        Assert.Contains("before shipping", article.Synopsis);

        var draft = Function.Replace("before shipping", "in the unsaved draft", StringComparison.Ordinal);
        workspace = workspace with { OpenScripts = [new(target, draft, 1)] };
        article = Assert.IsType<HelpContent>(await session.GetSourceHelpAsync(request with { Workspace = workspace }, token));
        Assert.Contains("in the unsaved draft", article.Synopsis);
        Assert.Equal(Function, await File.ReadAllTextAsync(target, token));
    }

    [Theory]
    [InlineData(".EXTERNALHELP Relay-Help.xml")]
    [InlineData(".FORWARDHELPTARGETNAME Get-Date")]
    [InlineData(".REMOTEHELPRUNSPACE session")]
    public async Task DoesNotResolveExternalOrForwardedHelpFromTheDraft(string directive)
    {
        var source = Function.Replace(".SYNOPSIS", directive + "\n    .SYNOPSIS", StringComparison.Ordinal) + "\n" + Call;
        await using var session = new PowerShellSession("source-help-forwarded");
        Assert.Null(await session.GetSourceHelpAsync(new(source, "relay.ps1", "Get-RelaySummary", source.LastIndexOf(Call, StringComparison.Ordinal)),
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ARunspaceAliasTakesPrecedenceOverTheDraftFunction()
    {
        var source = Function + "\n" + Call;
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("source-help-alias");
        var events = await session.ExecuteAsync(new ExecutionRequest("Set-Alias Get-RelaySummary Get-Date -Scope Global"), token);
        await foreach (var item in events.ReadAllAsync(token)) Assert.IsNotType<ErrorReceivedEvent>(item);
        var request = new SourceHelpRequest(source, "relay.ps1", "Get-RelaySummary", Function.Length + 1);
        Assert.Null(await session.GetSourceHelpAsync(request, token));
        var live = await session.GetHelpAsync(request.Query, token);
        Assert.Equal("Get-Date", live.ResolvedCommandName);
    }
}
