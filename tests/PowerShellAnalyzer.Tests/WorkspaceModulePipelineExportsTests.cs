using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceModulePipelineExportsTests
{
    internal const string Import = WorkspaceModuleHelpersTests.ManifestImport;
    internal const string Command = WorkspaceModuleHelpersTests.Command;
    internal const string Loader = """
        $Public = @(Get-ChildItem -LiteralPath "$PSScriptRoot/Public" -File -Filter '*.ps1' -Recurse)
        $Private = @(Get-ChildItem "$PSScriptRoot/Private/*.ps1")
        @($Private + $Public) | % { . $PSItem.FullName }
        Set-Alias psareading Get-PsaObservatoryReading
        """ + "\n";
    internal const string PipedExport = "$Public | select -ExpandProperty BaseName | Export-ModuleMember -Alias psareading";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("Export-ModuleMember -Function ($Public | Select-Object -ExpandProperty BaseName) -Alias psareading")]
    [InlineData("Export-ModuleMember -Function @($Public | Microsoft.PowerShell.Utility\\Select-Object -ExpandProperty:BaseName) -Alias psareading")]
    [InlineData("Export-ModuleMember -Function @($Public | foreach -MemberName 'BaseName') -Alias psareading")]
    [InlineData("Export-ModuleMember -Function @($Public | ForEach-Object BaseName) -Alias psareading")]
    [InlineData("Export-ModuleMember -Function ($Public | % -Process { $_.BaseName }) -Alias psareading")]
    [InlineData(PipedExport)]
    [InlineData("$Public | foreach { $PSItem.BaseName } | Microsoft.PowerShell.Core\\Export-ModuleMember -Alias psareading")]
    public async Task ExportCandidatesAndSourceAgreeWithNativeImport(string export)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var target = await WorkspaceModuleFileListTests.WriteFixtureAsync(files, Token, Loader + export);
        const string second = "Get-PsaObservatorySchedule";
        await File.WriteAllTextAsync(Path.Combine(files.Root, "Public", second + ".ps1"), $"function {second} {{ 24 }}", Token);
        await using var session = Session();
        var rows = (await session.CompleteEditorAsync(files.Request(Import + "Network\\^"), Token))
            .Where(row => row.ToolTip.StartsWith("Exported by Network", StringComparison.Ordinal))
            .OrderBy(row => row.CompletionText, StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal([$"Network\\{Command}", $"Network\\{second}", "Network\\psareading"], rows.Select(row => row.CompletionText));
        foreach (var row in rows) Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));

        var call = files.Request(Import + $"Network\\{Command} -Station No^pe");
        var value = Assert.Single(await session.CompleteEditorAsync(call, Token), row => row.CompletionText == "'North Lab'");
        Assert.Equal(4, value.ReplacementLength);
        var signature = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(
            new(call.WorkspaceRoot, call.Caller, call.CaretOffset, call.OpenScripts), Token));
        Assert.Equal(WorkspaceModuleHelpersTests.RelativeLeaf, signature.SourceFileName);
        var jump = Assert.IsType<WorkspaceModuleDefinitionLocation>(await session.GetWorkspaceModuleDefinitionAsync(
            files.Request(Import + "Network\\psa^reading"), Token));
        Assert.Equal(target, jump.Target.SourcePath);
        Assert.True(await jump.DiskWitness.IsCurrentAsync(Token));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(Command, CommandTypes.Function, false));

        var path = files.ManifestPath.Replace("'", "''", StringComparison.Ordinal);
        var output = await ExecuteAsync(session,
            $"(Import-Module -Name '{path}' -PassThru -ErrorAction Stop).ExportedCommands.Keys; Network\\psareading");
        Assert.Equal("corrected", output.Last());
        Assert.Equal(rows.Select(row => row.CompletionText),
            output.SkipLast(1).Cast<string>().Select(name => "Network\\" + name).Order(StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task LiteralEnumerationsSupportExplicitImportsFromBracketedFolders()
    {
        using var files = new WorkspaceModuleCompletionTests.Files(" [field workspace]");
        var literalLoader = Loader.Replace(
            "Get-ChildItem \"$PSScriptRoot/Private/*.ps1\"",
            "Get-ChildItem -LiteralPath \"$PSScriptRoot/Private\" -File -Filter '*.ps1'", StringComparison.Ordinal);
        var target = await WorkspaceModuleFileListTests.WriteFixtureAsync(files, Token, literalLoader + PipedExport);
        await using var session = Session();
        const string explicitImport = "Import-Module -Name \"$PSScriptRoot/Network.psd1\"\n";
        var row = Assert.Single(await session.CompleteEditorAsync(files.Request(explicitImport + $"Network\\{Command} -Station No^"), Token),
            candidate => candidate.CompletionText == "'North Lab'");
        var jump = Assert.IsType<WorkspaceModuleDefinitionLocation>(await session.GetWorkspaceModuleDefinitionAsync(
            files.Request(explicitImport + "Network\\psa^reading"), Token));
        Assert.Equal(target, jump.Target.SourcePath);
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));

        var path = files.ManifestPath.Replace("'", "''", StringComparison.Ordinal);
        foreach (var requirement in new[] { Import, $"using module '{path}'\n", $"#requires -Modules '{path}'\n" })
        {
            Assert.DoesNotContain(await session.CompleteEditorAsync(files.Request(requirement + "Network\\^"), Token),
                candidate => candidate.ToolTip.StartsWith("Exported by Network", StringComparison.Ordinal));
            Assert.Null(await session.GetWorkspaceModuleDefinitionAsync(files.Request(requirement + "Network\\psa^reading"), Token));
        }

        await File.WriteAllTextAsync(files.ModulePath, Loader + PipedExport, Token);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.Null(await session.GetWorkspaceModuleDefinitionAsync(files.Request(explicitImport + "Network\\psa^reading"), Token));
        await File.WriteAllTextAsync(files.ModulePath, literalLoader + PipedExport, Token);

        var outputs = await ExecuteAsync(session, $"Import-Module -Name '{path}' -ErrorAction Stop; Network\\psareading");
        Assert.Equal("corrected", Assert.Single(outputs));
    }

    [Theory]
    [InlineData("Set-Alias select Where-Object -Option AllScope -Force")]
    [InlineData("Set-Alias % Where-Object -Option AllScope -Force")]
    [InlineData("function Select-Object { throw 'never execute this selector' }")]
    [InlineData("$PSDefaultParameterValues['Select-Object:First'] = 1")]
    [InlineData("Update-TypeData -TypeName System.IO.FileInfo -MemberName BaseName -MemberType ScriptProperty -Value { throw 'never execute this getter' } -Force")]
    public async Task AChangedLiveBindingRetiresAllReviewedPipelineResults(string change)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WorkspaceModuleFileListTests.WriteFixtureAsync(files, Token, Loader + PipedExport);
        await using var session = Session();
        var command = files.Request(Import + "Network\\Get-PsaObservatoryR^");
        var row = Assert.Single(await session.CompleteEditorAsync(command, Token), row => row.CompletionText == $"Network\\{Command}");
        var call = files.Request(Import + $"Network\\{Command} -Station No^pe");
        var signature = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(
            new(call.WorkspaceRoot, call.Caller, call.CaretOffset, call.OpenScripts), Token));
        var jump = Assert.IsType<WorkspaceModuleDefinitionLocation>(await session.GetWorkspaceModuleDefinitionAsync(
            files.Request(Import + "Network\\psa^reading"), Token));
        Assert.True(await row.SourceDiskWitness!.IsCurrentAsync(Token));

        await ExecuteAsync(session, change);
        Assert.False(await row.SourceDiskWitness.IsCurrentAsync(Token));
        Assert.False(await signature.SourceDiskWitness!.IsCurrentAsync(Token));
        Assert.False(await jump.DiskWitness.IsCurrentAsync(Token));
        await AssertNoInferenceAsync(files, session);
    }

    [Theory]
    [InlineData("$Public | Select-Object -ExpandProperty BaseName -First 1 | Export-ModuleMember")]
    [InlineData("$Public | Select-Object -ExpandProperty 'Base*' | Export-ModuleMember")]
    [InlineData("$Public | Select-Object -ExpandProperty BaseName 2>$null | Export-ModuleMember")]
    [InlineData("$Public | % { ($_.BaseName).Trim() } | Export-ModuleMember")]
    [InlineData("$Public | foreach -MemberName BaseName | Export-ModuleMember -Function Get-PsaObservatoryReading")]
    [InlineData("$Public | select -ExpandProperty BaseName | & 'Export-ModuleMember'")]
    [InlineData("$Public | foreach -Parallel { $_.BaseName } | Export-ModuleMember")]
    [InlineData("@($Public + $Unknown) | Select-Object -ExpandProperty BaseName | Export-ModuleMember")]
    public async Task DoesNotGuessDynamicOrPartiallyRecognizedExports(string export)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WorkspaceModuleFileListTests.WriteFixtureAsync(files, Token, Loader + export);
        await using var session = Session();
        await AssertNoInferenceAsync(files, session);
    }

    [Theory]
    [InlineData("function Select-Object { throw 'not the stock cmdlet' }\n")]
    [InlineData("Set-Alias select Where-Object\n")]
    [InlineData("$Public = @('no longer files')\n")]
    public async Task SourceScopeCannotOverrideTheMeaningOfAProjection(string inserted)
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        await WorkspaceModuleFileListTests.WriteFixtureAsync(files, Token, Loader + inserted + PipedExport);
        await using var session = Session();
        await AssertNoInferenceAsync(files, session);
    }

    [Fact]
    public async Task EmptyScalarListingIsNotTreatedAsAnEmptyPipeline()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var source = Loader.Replace("$Private = @(Get-ChildItem \"$PSScriptRoot/Private/*.ps1\")",
            "$Private = Get-ChildItem \"$PSScriptRoot/Private/*.ps1\"", StringComparison.Ordinal)
            .Replace("@($Private + $Public) | % { . $PSItem.FullName }",
                "$Private | % { . $PSItem.FullName }\n$Public | % { . $PSItem.FullName }", StringComparison.Ordinal);
        await WorkspaceModuleFileListTests.WriteFixtureAsync(files, Token, source + PipedExport);
        File.Delete(Path.Combine(files.Root, "Private", "Get-Calibration.ps1"));
        await using var session = Session();
        await AssertNoInferenceAsync(files, session);
    }

    private static async Task AssertNoInferenceAsync(WorkspaceModuleCompletionTests.Files files, PowerShellSession session)
    {
        var rows = await session.CompleteEditorAsync(files.Request(Import + "Network\\^"), Token);
        Assert.DoesNotContain(rows, row => row.ToolTip.StartsWith("Exported by Network", StringComparison.Ordinal));
        Assert.Null(await session.GetWorkspaceModuleDefinitionAsync(files.Request(Import + "Network\\psa^reading"), Token));
    }

    private static PowerShellSession Session() => new("module-pipeline-exports", objectInspection: null, preloadBundledManagement: true);

    private static async Task<IReadOnlyList<object?>> ExecuteAsync(PowerShellSession session, string script)
    {
        var events = await session.ExecuteAsync(new(script), Token);
        ExecutionSummary? summary = null;
        await foreach (var entry in events.ReadAllAsync(Token))
        {
            Assert.False(entry is ErrorReceivedEvent, (entry as ErrorReceivedEvent)?.Text);
            if (entry is ExecutionCompletedEvent completed) summary = completed.Summary;
        }
        return Assert.IsType<ExecutionSummary>(summary).OutputObjects;
    }
}
