using System.Management.Automation;
using System.Text;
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
    [InlineData(Import + "$items = @(Get-WorkspaceWidget -Id 10^)", "ById", "Id")]
    [InlineData("function Invoke-Inventory {\nparam([string]$Group = 'default')\n" + Import + "Get-WorkspaceWidget -Id ^ # keep\n}", "ById", "Id")]
    [InlineData("function Invoke-Outer {\nfunction Invoke-Inventory {\n" + BracedImport + "Get-WorkspaceWidget -Tit ^ # keep\n}\n}", "ByName", "Name")]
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
    public async Task LiteralValidateSetDoesNotHideAnImportedSignature()
    {
        using var files = new DotSourcedDefinitionFiles();
        await using var session = new PowerShellSession("dot-sourced-validate-set-signature");
        var request = Request(files, Import + "Get-WorkspaceWidget -Name ^", Definition.Replace(
            "[Alias('Title')]", "[Alias('Title')][ValidateSet('Relay Lab','Relay Ready')]", StringComparison.Ordinal));
        var help = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(request, Token));
        Assert.Equal(CommandSignatureSource.DotSourcedDraft, help.Source);
        Assert.Equal("Name", Assert.Single(help.Signatures).ActiveParameter);
    }

    [Fact]
    public async Task UnopenedSiblingProvidesStaticSetsWithoutRunningOrLoadingEitherScript()
    {
        using var files = new DotSourcedDefinitionFiles();
        var marker = files.ExecutedMarker.Replace("'", "''", StringComparison.Ordinal);
        var declaration = Definition.Replace("throw 'Do not run the helper'", $"[IO.File]::WriteAllText('{marker}', 'ran')",
            StringComparison.Ordinal);
        await File.WriteAllTextAsync(files.Helper, declaration, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), Token);
        await using var session = new PowerShellSession("disk-sibling-signature");
        var request = Request(files, BracedImport + "Get-WorkspaceWidget -Id ^ # keep") with { OpenScripts = [] };
        Assert.Null(await session.GetCommandSignatureHelpAsync(request.Caller.Text, request.CaretOffset, Token));
        Assert.Null(await session.GetEditorCommandSignatureHelpAsync(request.Caller.Text, request.CaretOffset, Token));

        var help = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(request, Token));
        Assert.Equal(CommandSignatureSource.DotSourcedDisk, help.Source);
        Assert.Equal("Helpers.ps1", help.SourceFileName);
        Assert.Null(help.ModuleName);
        var set = Assert.Single(help.Signatures);
        Assert.Equal("ById", set.Name);
        Assert.Equal("Id", set.ActiveParameter);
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
            var declaration = $"function {name} {{ param($SiblingOnly) }}";
            await File.WriteAllTextAsync(files.Helper, declaration, Token);
            var request = Request(files, Import + name + " -" + parameter + " ^", declaration);
            await AssertLiveHelpAsync(request, parameter);
            await AssertLiveHelpAsync(request with { OpenScripts = [] }, parameter);
        }
        const string missing = "function Get-WorkspaceMissing { param($SiblingOnly) }";
        await File.WriteAllTextAsync(files.Helper, missing, Token);
        var unresolved = Request(files, Import + "Get-WorkspaceMissing ^", missing);
        Assert.Null(await session.GetEditorCommandSignatureHelpAsync(unresolved, Token));
        Assert.Null(await session.GetEditorCommandSignatureHelpAsync(unresolved with { OpenScripts = [] }, Token));
        await File.WriteAllTextAsync(files.Helper, Definition, Token);
        var callerDraft = Request(files, Import + "function Get-WorkspaceWidget { param($LocalOnly) }\nGet-WorkspaceWidget -LocalOnly ^");
        var local = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(callerDraft, Token));
        Assert.Equal(CommandSignatureSource.EditorDraft, local.Source);
        Assert.Equal("LocalOnly", Assert.Single(local.Signatures).ActiveParameter);
        var unsupportedLocal = Request(files, Import +
            "function Get-WorkspaceWidget { param($LocalOnly) dynamicparam {} }\nGet-WorkspaceWidget ^");
        Assert.Null(await session.GetEditorCommandSignatureHelpAsync(unsupportedLocal, Token));
        Assert.Null(await session.GetEditorCommandSignatureHelpAsync(unsupportedLocal with { OpenScripts = [] }, Token));
        Assert.Equal(0, calls);

        async Task AssertLiveHelpAsync(WorkspaceSignatureHelpRequest request, string parameter)
        {
            var help = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(request, Token));
            Assert.Equal(CommandSignatureSource.Runspace, help.Source);
            Assert.Equal(parameter, help.Signatures[help.SelectedIndex].ActiveParameter);
            Assert.Null(help.SourceFileName);
        }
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
    [InlineData(Import + "function Invoke-Inventory { Get-WorkspaceWidget ^ }")]
    [InlineData("function Invoke-Inventory {\nparam($PSScriptRoot)\n" + Import + "Get-WorkspaceWidget ^\n}")]
    [InlineData("function Invoke-Inventory {\n" + Import + "function Get-WorkspaceWidget { param($Own) }\nGet-WorkspaceWidget ^\n}")]
    public async Task OnlyTheVerifiedDirectCallAndSupportedArgumentsCanUseTheSibling(string marked)
    {
        using var files = new DotSourcedDefinitionFiles();
        await File.WriteAllTextAsync(files.Helper, Definition, Token);
        await using var session = new PowerShellSession("dot-sourced-signature-boundaries");
        var request = Request(files, marked);
        var actual = await session.GetEditorCommandSignatureHelpAsync(request, Token);
        Assert.NotEqual(CommandSignatureSource.DotSourcedDraft, actual?.Source);
        var disk = await session.GetEditorCommandSignatureHelpAsync(request with { OpenScripts = [] }, Token);
        Assert.NotEqual(CommandSignatureSource.DotSourcedDisk, disk?.Source);
    }

    [Fact]
    public async Task OnlyTheExactOpenSiblingCanOverrideOrVetoTheSavedFile()
    {
        using var files = new DotSourcedDefinitionFiles();
        await File.WriteAllTextAsync(files.Helper, Definition, Token);
        await using var session = new PowerShellSession("dot-sourced-signature-open-veto");
        var request = Request(files, Import + "Get-WorkspaceWidget ^");
        var sibling = Assert.Single(request.OpenScripts);
        var dirty = sibling with { Text = "function Get-WorkspaceWidget { param($DirtyName) }" };
        var fromBuffer = Assert.IsType<CommandSignatureHelp>(
            await session.GetEditorCommandSignatureHelpAsync(request with { OpenScripts = [dirty] }, Token));
        Assert.Equal(CommandSignatureSource.DotSourcedDraft, fromBuffer.Source);
        Assert.Equal("DirtyName", Assert.Single(fromBuffer.Signatures).ActiveParameter);
        var unrelated = dirty with { SourcePath = Path.Combine(files.Workspace, "Other.ps1") };
        var foreign = dirty with { SourcePath = Path.Combine(files.Root, "Helpers.ps1") };
        var fromDisk = Assert.IsType<CommandSignatureHelp>(
            await session.GetEditorCommandSignatureHelpAsync(request with { OpenScripts = [unrelated, foreign] }, Token));
        Assert.Equal(CommandSignatureSource.DotSourcedDisk, fromDisk.Source);
        WorkspaceScriptSnapshot[][] vetoes =
        [
            [sibling with { Text = "" }],
            [sibling with { Text = "function Get-WorkspaceOther {}" }],
            [sibling with { Text = "function Get-WorkspaceWidget {" }],
            [sibling, sibling],
            [sibling with { Text = Definition + "\nfunction GET-WORKSPACEWIDGET {}" }],
            [sibling with { Text = "if ($true) { " + Definition + " }" }],
            [sibling with { Text = Import }],
            [sibling with { Text = "function Get-WorkspaceWidget { param($Name) dynamicparam { throw 'not run' } }" }]
        ];
        foreach (var snapshots in vetoes)
        {
            Assert.Null(await session.GetEditorCommandSignatureHelpAsync(request with { OpenScripts = snapshots }, Token));
        }
    }

    [Fact]
    public async Task DiscoverySyntaxInSiblingTextDoesNotLoadAModule()
    {
        using var files = new DotSourcedDefinitionFiles();
        var module = Path.Combine(files.Root, "SignatureDiscovery.psm1");
        static string Escape(string path) => path.Replace("'", "''", StringComparison.Ordinal);
        await File.WriteAllTextAsync(module, $"[IO.File]::WriteAllText('{Escape(files.ExecutedMarker)}', 'loaded')", Token);
        await using var session = new PowerShellSession("dot-sourced-signature-no-import");
        var declaration = $"using <# separator #> module '{Escape(module)}'\n" + Definition;
        await File.WriteAllTextAsync(files.Helper, declaration, Token);
        var request = Request(files, Import + "Get-WorkspaceWidget ^", declaration);
        Assert.Null(await session.GetEditorCommandSignatureHelpAsync(request, Token));
        Assert.Null(await session.GetEditorCommandSignatureHelpAsync(request with { OpenScripts = [] }, Token));
        Assert.False(File.Exists(files.ExecutedMarker));
    }

    [Fact]
    public async Task DiskSignatureRequiresBoundedUtf8AndDoesNotFollowLinks()
    {
        using var files = new DotSourcedDefinitionFiles();
        await using var session = new PowerShellSession("disk-signature-file-boundary");
        var request = Request(files, Import + "Get-WorkspaceWidget ^") with { OpenScripts = [] };
        var atLimit = Definition + "\n#" + new string('a', DiskSiblingSource.MaximumBytes - Definition.Length - 2);
        await File.WriteAllTextAsync(files.Helper, atLimit, Token);
        var help = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(request, Token));
        Assert.Equal(CommandSignatureSource.DotSourcedDisk, help.Source);
        await File.AppendAllTextAsync(files.Helper, "a", Token);
        Assert.Null(await session.GetEditorCommandSignatureHelpAsync(request, Token));
        await File.WriteAllBytesAsync(files.Helper, [.. Encoding.UTF8.GetBytes(Definition + "\n# "), 0xc3, 0x28], Token);
        Assert.Null(await session.GetEditorCommandSignatureHelpAsync(request, Token));

        var outside = Path.Combine(files.Root, "Other.ps1");
        await File.WriteAllTextAsync(outside, Definition, Token);
        File.Delete(files.Helper);
        Assert.Null(await session.GetEditorCommandSignatureHelpAsync(request, Token));
        try
        {
            File.CreateSymbolicLink(files.Helper, outside);
        }
        catch (Exception error) when (OperatingSystem.IsWindows() && error is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("Creating test symlinks requires Windows Developer Mode or link privileges.");
        }
        Assert.Null(await session.GetEditorCommandSignatureHelpAsync(request, Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DiskProjectionIsRecheckedAfterASameLengthRewriteOrReplacement(bool replace)
    {
        using var files = new DotSourcedDefinitionFiles();
        const string original = "function Get-WorkspaceWidget { param($Before) }";
        File.WriteAllText(files.Helper, original);
        var originalTime = File.GetLastWriteTimeUtc(files.Helper);
        var request = Request(files, Import + "Get-WorkspaceWidget ^") with { OpenScripts = [] };
        var context = Assert.IsType<CommandSignatureContext>(CommandSignatureContext.Find(request.Caller.Text,
            request.CaretOffset, includeDraft: true));
        var projection = Assert.IsType<DotSourcedSignatureHelp.Projection>(DotSourcedSignatureHelp.Project(request, context, Token));
        Assert.Equal("Before", Assert.Single(projection.GetCurrentHelp(Token)!.Signatures).ActiveParameter);
        Assert.Throws<OperationCanceledException>(() => projection.GetCurrentHelp(new CancellationToken(canceled: true)));

        var path = replace ? files.Helper + ".replacement" : files.Helper;
        File.WriteAllText(path, original.Replace("Before", "Newest", StringComparison.Ordinal));
        File.SetLastWriteTimeUtc(path, originalTime);
        if (replace)
        {
            File.Move(path, files.Helper, overwrite: true);
        }
        Assert.Null(projection.GetCurrentHelp(Token));
        var refreshed = DotSourcedSignatureHelp.Project(request, context, Token)?.GetCurrentHelp(Token);
        Assert.Equal("Newest", Assert.Single(refreshed!.Signatures).ActiveParameter);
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
