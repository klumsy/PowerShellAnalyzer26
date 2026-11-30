using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class CommandSignatureInvocationOffsetTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("", "Get-Process ", "")]
    [InlineData("Get-Process;  ", "Get-Process -Name demo", "")]
    [InlineData("Write-Output (Get-Process |  ", "& 'Get-Process' -Name demo", ")")]
    public async Task LoadedSignatureUsesExactInvocationStart(string before, string invocation, string after)
    {
        await using var session = new PowerShellSession("loaded-signature-offset");
        var events = await session.ExecuteAsync(new ExecutionRequest("Import-Module Microsoft.PowerShell.Management"), Token);
        await foreach (var item in events.ReadAllAsync(Token))
        {
            if (item is ExecutionCompletedEvent completed)
            {
                Assert.Empty(completed.Summary.Errors);
            }
        }

        var help = Assert.IsType<CommandSignatureHelp>(await session.GetCommandSignatureHelpAsync(
            before + invocation + after, before.Length + invocation.Length, Token));

        Assert.Equal(CommandSignatureSource.Runspace, help.Source);
        Assert.Equal("Get-Process", help.CommandName);
        Assert.Equal(before.Length, help.InvocationStartOffset);
        var nameSpan = invocation.StartsWith('&') ? "& 'Get-Process'" : "Get-Process";
        Assert.Equal(before.Length + nameSpan.Length, help.InvocationNameEndOffset);
    }

    [Fact]
    public async Task EditorDraftSignatureUsesCallRatherThanDeclarationStart()
    {
        const string before = "function Get-DraftOffset { param($Name) }\r\n  ";
        const string invocation = "Get-DraftOffset -Name demo";
        await using var session = new PowerShellSession("draft-signature-offset");
        var text = before + invocation;
        var help = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(text, text.Length, Token));

        Assert.Equal(CommandSignatureSource.EditorDraft, help.Source);
        Assert.Equal(before.Length, help.InvocationStartOffset);
        Assert.Equal(before.Length + "Get-DraftOffset".Length, help.InvocationNameEndOffset);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DotSourcedSignatureUsesCallerTextRatherThanHelperText(bool open)
    {
        using var files = new DotSourcedDefinitionFiles();
        await using var session = new PowerShellSession("dot-sourced-signature-offset");
        if (!open)
        {
            await File.WriteAllTextAsync(files.Helper, files.DirtyHelper, Token);
        }

        const string before = "# Get-WorkspaceWidget\r\n. \"$PSScriptRoot/Helpers.ps1\"\r\n  ";
        const string invocation = DotSourcedDefinitionFiles.Command + " -Name demo  ";
        var request = new WorkspaceSignatureHelpRequest(files.Workspace, new(files.Main, before + invocation, 3),
            before.Length + invocation.Length, open ? [new(files.Helper, files.DirtyHelper, 7)] : []);
        var help = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(request, Token));

        Assert.Equal(open ? CommandSignatureSource.DotSourcedDraft : CommandSignatureSource.DotSourcedDisk, help.Source);
        Assert.Equal("Helpers.ps1", help.SourceFileName);
        Assert.Equal(before.Length, help.InvocationStartOffset);
        Assert.Equal(before.Length + DotSourcedDefinitionFiles.Command.Length, help.InvocationNameEndOffset);
    }
}
