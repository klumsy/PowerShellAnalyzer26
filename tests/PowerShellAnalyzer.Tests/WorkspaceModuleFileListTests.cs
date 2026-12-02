using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceModuleFileListTests
{
    private const string Import = WorkspaceModuleHelpersTests.ManifestImport;
    private const string Command = WorkspaceModuleHelpersTests.Command;
    private const string Public = "$Public = @(Get-ChildItem -LiteralPath \"$PSScriptRoot/Public\" -File -Filter '*.ps1' -Recurse)";
    private const string Private = "$Private = @(Get-ChildItem -Path \"$PSScriptRoot/Private/*.ps1\" -ErrorAction SilentlyContinue)";
    private const string Loop = "foreach ($file in @($Private + $Public)) { . $file.FullName }";
    private const string Export = "Export-ModuleMember -Function $Public.BaseName -Alias psareading";
    private const string Loader = Public + "\n" + Private + "\n" + Loop + "\nSet-Alias psareading Get-PsaObservatoryReading\n" + Export;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BasenameExportsAgreeWithPowerShellAndUseTheActualDeclaration(bool concatenated)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var source = concatenated ? Loader.Replace("Set-Alias", "Microsoft.PowerShell.Utility\\Set-Alias", StringComparison.Ordinal) : Loader.Replace(Loop,
            "foreach ($item in $Private) { . $item.FullName }\nforeach ($item in $Public) { . $item.FullName }", StringComparison.Ordinal);
        var target = await WriteFixtureAsync(files, Token, source);
        await using var session = Session();
        var rows = await session.CompleteEditorAsync(files.Request(Import + "Network\\^"), Token);
        var commands = rows.Where(row => row.ToolTip.StartsWith("Exported by Network", StringComparison.Ordinal))
            .Select(row => row.CompletionText).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal([$"Network\\{Command}", "Network\\psareading"], commands);
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(Command, CommandTypes.Function, false));

        var call = files.Request(Import + $"Network\\{Command} -Station 'North ^Lab'");
        var signature = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(
            new(call.WorkspaceRoot, call.Caller, call.CaretOffset, call.OpenScripts), Token));
        Assert.Equal(WorkspaceModuleHelpersTests.RelativeLeaf, signature.SourceFileName);
        var definition = Assert.IsType<WorkspaceModuleDefinitionLocation>(await session.GetWorkspaceModuleDefinitionAsync(
            files.Request(Import + "Network\\psa^reading"), Token));
        Assert.Equal(target, definition.Target.SourcePath);

        var path = files.ManifestPath.Replace("'", "''", StringComparison.Ordinal);
        var actual = await ExecuteAsync(session,
            $"(Import-Module -Name '{path}' -PassThru -ErrorAction Stop).ExportedCommands.Keys; Network\\psareading");
        Assert.Equal("corrected", actual.Last());
        Assert.Equal(commands, actual.SkipLast(1).Cast<string>().Select(name => "Network\\" + name).Order(StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task MovingAFileWithoutEditingItsFunctionRetiresTheExportAndAllWitnesses()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var target = await WriteFixtureAsync(files, Token);
        await using var session = Session();
        var call = files.Request(Import + $"Network\\{Command} -Station 'North ^Lab'");
        var signature = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(
            new(call.WorkspaceRoot, call.Caller, call.CaretOffset, call.OpenScripts), Token));
        var caller = new WorkspaceSource(files.CallerPath, "Caller.ps1", call.Caller.Text, null);
        var declaration = new WorkspaceSource(target, WorkspaceModuleHelpersTests.RelativeLeaf, WorkspaceModuleHelpersTests.Leaf, null);
        var references = Assert.IsType<WorkspaceReferences>(await session.FindWorkspaceReferencesAsync(new(files.Root, caller,
            caller.Text.IndexOf(Command, StringComparison.Ordinal), new([caller, declaration], 0, false), []), Token));
        Assert.Equal(new[] { declaration, caller }, references.Entries.Select(entry => entry.Source));
        var candidates = await session.CompleteEditorAsync(files.Request(Import + "Network\\Get-PsaObservatoryR^"), Token);
        var row = Assert.Single(candidates, item => item.CompletionText == $"Network\\{Command}");
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));

        File.Move(target, Path.Combine(Path.GetDirectoryName(target)!, "Get-PsaNewFileName.ps1"));
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.False(await signature.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.False(await references.AnchorWitness!.IsCurrentAsync(Token));
        await AssertNoStaticExportAsync(files, session);
        var path = files.ManifestPath.Replace("'", "''", StringComparison.Ordinal);
        var actual = await ExecuteAsync(session, $"(Import-Module -Name '{path}' -PassThru -ErrorAction Stop).ExportedFunctions.Keys");
        Assert.Empty(actual);
    }

    [Theory]
    [InlineData("System.IO.FileInfo", "BaseName")]
    [InlineData("System.Object[]", "BaseName")]
    [InlineData("System.IO.FileSystemInfo", "Name")]
    [InlineData("System.String", "Remove")]
    public async Task AlteredTypeMembersBlockInferenceWithoutReadingThem(string type, string member)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WriteFixtureAsync(files, Token);
        await using var session = Session();
        await ExecuteAsync(session, $"$global:psaListGetter = 0; Update-TypeData -TypeName '{type}' -MemberName '{member}' " +
            "-MemberType ScriptProperty -Value { $global:psaListGetter++; throw 'do not run' } -Force");
        await AssertNoStaticExportAsync(files, session);
        Assert.Equal(0, session.NativeRunspace.SessionStateProxy.PSVariable.GetValue("psaListGetter"));
    }

    [Theory]
    [InlineData("$Public = 'something else'\n")]
    [InlineData("$script:Public = 'something else'\n")]
    [InlineData("foreach ($Public in $Private) { . $Public.FullName }\n")]
    [InlineData("foreach ($item in $Private) { . $item.FullName() }\n")]
    [InlineData("function Export-ModuleMember { throw 'never execute this' }\n")]
    public async Task ReassignedOrShadowedExportsAreNotInferred(string inserted)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WriteFixtureAsync(files, Token, Loader.Replace(Export, inserted + Export, StringComparison.Ordinal));
        await using var session = Session();
        await AssertNoStaticExportAsync(files, session);
    }

    [Fact]
    public async Task ADirectoryMatchingTheWildcardIsNotTreatedAsAScriptFile()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WriteFixtureAsync(files, Token);
        Directory.CreateDirectory(Path.Combine(files.Root, "Private", "Directory.ps1"));
        await using var session = Session();
        await AssertNoStaticExportAsync(files, session);
    }

    [Theory]
    [InlineData("Set-Alias")]
    [InlineData("Export-ModuleMember")]
    public async Task LiveBindingChangesBlockStaticExportsWithoutExecutingTheShadow(string command)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WriteFixtureAsync(files, Token);
        await using var session = Session();
        await ExecuteAsync(session, $"function {command} {{ throw 'do not execute' }}");
        await AssertNoStaticExportAsync(files, session);
    }

    internal static async Task<string> WriteFixtureAsync(WorkspaceModuleCompletionTests.Files files, CancellationToken token,
        string module = Loader)
    {
        var target = await WorkspaceModuleHelpersTests.WriteFixtureAsync(files, token);
        File.Delete(Path.Combine(files.Root, "Public", "Load-Commands.ps1"));
        await File.WriteAllTextAsync(files.ModulePath, module, token);
        var manifest = await File.ReadAllTextAsync(files.ManifestPath, token);
        await File.WriteAllTextAsync(files.ManifestPath, manifest.Replace($"@('{Command}')", "@('*')", StringComparison.Ordinal), token);
        return target;
    }

    private static async Task AssertNoStaticExportAsync(WorkspaceModuleCompletionTests.Files files, PowerShellSession session)
    {
        var rows = await session.CompleteEditorAsync(files.Request(Import + "Network\\^"), Token);
        Assert.DoesNotContain(rows, row => row.ToolTip.StartsWith("Exported by Network", StringComparison.Ordinal));
        Assert.Null(await session.GetWorkspaceModuleDefinitionAsync(files.Request(Import + "Network\\Get-PsaObservatory^Reading"), Token));
        var call = files.Request(Import + $"Network\\{Command} -Station 'North ^Lab'");
        Assert.Null(await session.GetEditorCommandSignatureHelpAsync(new(call.WorkspaceRoot, call.Caller, call.CaretOffset, call.OpenScripts), Token));
    }

    private static PowerShellSession Session() => new("file-list-exports", objectInspection: null, preloadBundledManagement: true);

    private static async Task<IReadOnlyList<object?>> ExecuteAsync(PowerShellSession session, string script)
    {
        var events = await session.ExecuteAsync(new(script), Token);
        ExecutionSummary? summary = null;
        await foreach (var entry in events.ReadAllAsync(Token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(entry);
            if (entry is ExecutionCompletedEvent completed) summary = completed.Summary;
        }
        return Assert.IsType<ExecutionSummary>(summary).OutputObjects;
    }
}
