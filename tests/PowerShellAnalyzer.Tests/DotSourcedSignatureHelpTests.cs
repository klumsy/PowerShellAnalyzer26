using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class DotSourcedSignatureHelpTests
{
    private const string Import = ". \"$PSScriptRoot/Helpers.ps1\"\n";
    private const string BracedImport = ". \"${PSScriptRoot}/Helpers.ps1\"\n";
    private const string Definition = """
        function Get-WorkspaceWidget {
            [CmdletBinding(DefaultParameterSetName = 'ByName')]
            param(
                [Parameter(ParameterSetName = 'ByName', Position = 0)][Alias('Title')][string]$Name,
                [Parameter(ParameterSetName = 'ById', Position = 0)][int]$Id
            )
            throw 'Do not run the helper'
        }
        """;

    [Theory]
    [InlineData(Import + "Get-WorkspaceWidget ^", "ByName", "Name")]
    [InlineData(BracedImport + "get-workspacewidget -Tit ^ # keep", "ByName", "Name")]
    [InlineData(Import + "Get-WorkspaceWidget -Id 10^", "ById", "Id")]
    public async Task OpenSnapshotProvidesStaticSetsAndActiveParameter(string marked, string setName, string parameter)
    {
        using var files = new DotSourcedDefinitionFiles();
        await using var session = new PowerShellSession("dot-sourced-signature");
        var request = Request(files, marked);
        Assert.Null(await session.GetCommandSignatureHelpAsync(request.Caller.Text, request.CaretOffset, Token));
        Assert.Null(await session.GetEditorCommandSignatureHelpAsync(request.Caller.Text, request.CaretOffset, Token));

        var help = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(request, Token));
        Assert.Equal(CommandSignatureSource.DotSourcedDraft, help.Source);
        Assert.Equal("Helpers.ps1", help.SourceFileName);
        Assert.Null(help.ModuleName);
        Assert.Equal("Get-WorkspaceWidget", help.CommandName);
        var set = help.Signatures[help.SelectedIndex];
        Assert.Equal(setName, set.Name);
        Assert.Equal(parameter, set.ActiveParameter);
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(help.CommandName, CommandTypes.Function,
            nameIsPattern: false));
        Assert.False(File.Exists(files.ExecutedMarker));
    }

    [Fact]
    public async Task CurrentDraftAndLiveCommandsMaskTheSiblingWithoutDiscoveryHooks()
    {
        using var files = new DotSourcedDefinitionFiles();
        await using var session = new PowerShellSession("dot-sourced-signature-precedence");
        await RunAsync(session, """
            Import-Module Microsoft.PowerShell.Management
            function Get-WorkspaceLive { param([string]$LiveName) }
            Set-Alias Get-WorkspaceAlias Get-WorkspaceLive
            Set-Alias Get-WorkspaceMissing Get-WorkspaceDoesNotExist
            """);
        var commands = session.NativeRunspace.SessionStateProxy.InvokeCommand;
        var calls = 0;
        commands.PreCommandLookupAction = (_, _) => calls++;
        commands.PostCommandLookupAction = (_, _) => calls++;
        commands.CommandNotFoundAction = (_, _) => calls++;

        foreach (var (name, parameter) in new[]
        {
            ("Get-Item", "Path"), ("Get-WorkspaceLive", "LiveName"), ("Get-WorkspaceAlias", "LiveName")
        })
        {
            var request = Request(files, Import + name + " -" + parameter + " ^", $"function {name} {{ param($SiblingOnly) }}");
            var help = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(request, Token));
            Assert.Equal(CommandSignatureSource.Runspace, help.Source);
            Assert.Equal(parameter, help.Signatures[help.SelectedIndex].ActiveParameter);
            Assert.Null(help.SourceFileName);
        }
        var unresolved = Request(files, Import + "Get-WorkspaceMissing ^", "function Get-WorkspaceMissing { param($SiblingOnly) }");
        Assert.Null(await session.GetEditorCommandSignatureHelpAsync(unresolved, Token));
        var callerDraft = Request(files, Import + "function Get-WorkspaceWidget { param($LocalOnly) }\nGet-WorkspaceWidget -LocalOnly ^");
        var local = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(callerDraft, Token));
        Assert.Equal(CommandSignatureSource.EditorDraft, local.Source);
        Assert.Equal("LocalOnly", Assert.Single(local.Signatures).ActiveParameter);
        var unsupportedLocal = Request(files, Import +
            "function Get-WorkspaceWidget { param($LocalOnly) dynamicparam {} }\nGet-WorkspaceWidget ^");
        Assert.Null(await session.GetEditorCommandSignatureHelpAsync(unsupportedLocal, Token));
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData("& \"$PSScriptRoot/Helpers.ps1\"\nGet-WorkspaceWidget ^")]
    [InlineData(". './Helpers.ps1'\nGet-WorkspaceWidget ^")]
    [InlineData(". \"$PSScriptRoot/../Helpers.ps1\"\nGet-WorkspaceWidget ^")]
    [InlineData(". \"$PSScriptRoot/sub/Helpers.ps1\"\nGet-WorkspaceWidget ^")]
    [InlineData(". \"$(Get-Location)/Helpers.ps1\"\nGet-WorkspaceWidget ^")]
    [InlineData("if ($true) { " + Import + "}\nGet-WorkspaceWidget ^")]
    [InlineData(Import + "if ($true) { Get-WorkspaceWidget ^ }")]
    [InlineData(Import + "Write-Output $(Get-WorkspaceWidget ^)")]
    [InlineData(Import + "Set-Alias other Get-Item\nGet-WorkspaceWidget ^")]
    [InlineData(Import + "Get-WorkspaceWidget -Name $(Get-Item ^)")]
    [InlineData(Import + "Get-WorkspaceWidget @args ^")]
    [InlineData(Import + "Get-WorkspaceWidget -- ^")]
    [InlineData(Import + "Get-WorkspaceWidget # ^")]
    [InlineData(Import + "Get-WorkspaceWidget\n^")]
    public async Task OnlyTheVerifiedDirectCallAndSupportedArgumentsCanUseTheSibling(string marked)
    {
        using var files = new DotSourcedDefinitionFiles();
        await using var session = new PowerShellSession("dot-sourced-signature-boundaries");
        var request = Request(files, marked);
        var actual = await session.GetEditorCommandSignatureHelpAsync(request, Token);
        Assert.NotEqual(CommandSignatureSource.DotSourcedDraft, actual?.Source);
    }

    [Fact]
    public async Task OnlyTheExactOpenSiblingSuppliesMetadataEvenWhenTheSavedFileWouldMatch()
    {
        using var files = new DotSourcedDefinitionFiles();
        await File.WriteAllTextAsync(files.Helper, Definition, Token);
        await using var session = new PowerShellSession("dot-sourced-signature-open-only");
        var request = Request(files, Import + "Get-WorkspaceWidget ^");
        var sibling = Assert.Single(request.OpenScripts);
        foreach (WorkspaceScriptSnapshot[] snapshots in new[]
        {
            Array.Empty<WorkspaceScriptSnapshot>(),
            [sibling with { Text = "" }],
            [sibling with { SourcePath = Path.Combine(files.Workspace, "Other.ps1") }],
            [sibling with { SourcePath = Path.Combine(files.Root, "Helpers.ps1") }],
            [sibling, sibling],
            [sibling with { Text = Definition + "\nfunction GET-WORKSPACEWIDGET {}" }],
            [sibling with { Text = "if ($true) { " + Definition + " }" }],
            [sibling with { Text = Import }],
            [sibling with { Text = "function Get-WorkspaceWidget { param($Name) dynamicparam { throw 'not run' } }" }]
        })
        {
            Assert.Null(await session.GetEditorCommandSignatureHelpAsync(request with { OpenScripts = snapshots }, Token));
        }
    }

    [Fact]
    public async Task DiscoverySyntaxInTheOpenSnapshotDoesNotLoadAModule()
    {
        using var files = new DotSourcedDefinitionFiles();
        var module = Path.Combine(files.Root, "SignatureDiscovery.psm1");
        static string Escape(string path) => path.Replace("'", "''", StringComparison.Ordinal);
        await File.WriteAllTextAsync(module, $"[IO.File]::WriteAllText('{Escape(files.ExecutedMarker)}', 'loaded')", Token);
        await using var session = new PowerShellSession("dot-sourced-signature-no-import");
        var request = Request(files, Import + "Get-WorkspaceWidget ^",
            $"using <# separator #> module '{Escape(module)}'\n" + Definition);
        Assert.Null(await session.GetEditorCommandSignatureHelpAsync(request, Token));
        Assert.False(File.Exists(files.ExecutedMarker));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static WorkspaceSignatureHelpRequest Request(DotSourcedDefinitionFiles files, string marked, string helper = Definition)
    {
        var caret = marked.IndexOf('^');
        return new(files.Workspace, new(files.Main, marked.Remove(caret, 1), 3), caret, [new(files.Helper, helper, 7)]);
    }

    private static async Task RunAsync(PowerShellSession session, string script)
    {
        var reader = await session.ExecuteAsync(new ExecutionRequest(script), Token);
        await foreach (var item in reader.ReadAllAsync(Token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
        }
    }
}
