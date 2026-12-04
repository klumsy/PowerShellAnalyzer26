using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ScriptHelpScaffoldSdkTests
{
    private readonly PowerShellCommentHelpScaffoldService _service = new();
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("function Get-Widget { param($Nested) }\nthrow 'The script ran'\n", false)]
    [InlineData("#!/usr/bin/env pwsh\r\n#requires -Version 7.0\r\n[CmdletBinding()]\r\nparam([Alias('n')][string]$Name, [switch]$Force)\r\nthrow 'The script ran'\r\n", true)]
    public async Task NativeGetHelpReadsTheScriptBlockWithoutRunningItsBody(string source, bool hasParameters)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var edit = Assert.IsType<CommentHelpScaffold>(await _service.CreateScriptAsync(source, Token));
        var edited = source.Insert(edit.Offset, edit.Text);
        Assert.Equal(source, edited.Remove(edit.Offset, edit.Text.Length));
        Assert.Equal("Describe what this script does.", edit.Text.Substring(edit.SynopsisOffset, edit.SynopsisLength));
        Assert.DoesNotContain(".PARAMETER Nested", edit.Text);
        if (hasParameters)
        {
            Assert.Equal("#!/usr/bin/env pwsh\r\n".Length, edit.Offset);
            Assert.StartsWith("#!/usr/bin/env pwsh\r\n\r\n<#", edited);
            Assert.DoesNotContain('\n', edit.Text.Replace("\r\n", "", StringComparison.Ordinal));
            Assert.DoesNotContain(".PARAMETER Verbose", edit.Text);
            Assert.True(edit.Text.IndexOf(".PARAMETER Name", StringComparison.Ordinal) <
                edit.Text.IndexOf(".PARAMETER Force", StringComparison.Ordinal));
        }
        else
        {
            var script = Parser.ParseInput(edited, out var tokens, out var errors);
            Assert.Empty(errors);
            var function = Assert.IsType<FunctionDefinitionAst>(script.EndBlock!.Statements[0]);
            Assert.Null(function.GetHelpContent(new Dictionary<Ast, Token[]> { [script] = tokens }));
        }

        await File.WriteAllTextAsync(files.CallerPath, edited, Token);
        await using var session = new PowerShellSession("script-help-scaffold");
        var escaped = files.CallerPath.Replace("'", "''", StringComparison.Ordinal);
        var events = await session.ExecuteAsync(new($"Get-Help -Name '{escaped}' -Full | Out-String"), Token);
        var output = Assert.Single((await ReadSummaryAsync(events)).OutputObjects);
        var help = Assert.IsType<string>(output);
        Assert.Contains("Describe what this script does.", help);
        if (hasParameters)
        {
            Assert.Contains("Describe Name.", help);
            Assert.Contains("Describe Force.", help);
        }
        Assert.Null(await _service.CreateScriptAsync(edited, Token));
    }

    [Fact]
    public async Task LeadingFunctionHelpIsNotReplacedOrMistakenForScriptHelp()
    {
        const string source = "# .SYNOPSIS\n# Original function help\nfunction Get-Widget {}\n";
        var edit = Assert.IsType<CommentHelpScaffold>(await _service.CreateScriptAsync(source, Token));
        var parsed = Parser.ParseInput(source.Insert(edit.Offset, edit.Text), out var tokens, out var errors);
        Assert.Empty(errors);
        var function = Assert.IsType<FunctionDefinitionAst>(parsed.EndBlock!.Statements[0]);
        Assert.Equal("Original function help", function.GetHelpContent(new Dictionary<Ast, Token[]> { [parsed] = tokens })?.Synopsis.Trim());
    }

    [Theory]
    [InlineData("<#\n.SYNOPSIS\nExisting help\n#>\nWrite-Output 'content'")]
    [InlineData("Write-Output 'content'\n<#\n.SYNOPSIS\nExisting help\n#>")]
    [InlineData("# .EXTERNALHELP Existing-help.xml\nWrite-Output 'content'")]
    [InlineData("param(\n# Existing parameter help\n[string]$Name\n)\nWrite-Output $Name")]
    [InlineData("param(${Unusual#>Name})\nWrite-Output 1")]
    [InlineData("Write-Output 'content'\n# SIG # Begin signature block\n# stub\n# SIG # End signature block")]
    [InlineData("param([string]$Name\n")]
    [InlineData("configuration Sample { }")]
    [InlineData("#requires -Modules (Write-Output Bad)\nWrite-Output 1")]
    public async Task ScriptHelpDoesNotOverwriteExistingHelpOrAcceptUnsafeSyntax(string source) =>
        Assert.Null(await _service.CreateScriptAsync(source, Token));

    [Fact]
    public async Task LiteralDependencyAndExecutableParameterDefaultStayInert()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var marker = Path.Combine(files.Root, "loaded");
        await File.WriteAllTextAsync(files.ModulePath, "Set-Content (Join-Path $PSScriptRoot loaded) 'loaded'", Token);
        var path = files.ModulePath.Replace("'", "''", StringComparison.Ordinal);
        var source = $"using module '{path}'\nparam($Name = $(throw 'default ran'))\nthrow 'body ran'";
        var edit = Assert.IsType<CommentHelpScaffold>(await _service.CreateScriptAsync(source, Token));
        Assert.Contains(".PARAMETER Name", edit.Text);
        Assert.False(File.Exists(marker));
    }

    private static async Task<ExecutionSummary> ReadSummaryAsync(System.Threading.Channels.ChannelReader<SessionEvent> events)
    {
        ExecutionSummary? summary = null;
        await foreach (var item in events.ReadAllAsync(Token))
        {
            if (item is ErrorReceivedEvent error) Assert.Fail(error.Text);
            if (item is ExecutionCompletedEvent completed) summary = completed.Summary;
        }
        return Assert.IsType<ExecutionSummary>(summary);
    }
}
