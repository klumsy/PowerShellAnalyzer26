using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class PipelineWorkspaceIntelliSenseTests
{
    private const string Import = ". \"$PSScriptRoot/Helpers.ps1\"";
    private const string Name = DotSourcedDefinitionFiles.Command;
    private const string Helper = "function " + Name + " { param([ValidateSet('Relay Lab','Relay Ready')][string]$Mode) throw 'Do not run the helper' }";

    [Theory]
    [InlineData("[CmdletBinding()] param([int]$Limit = 8)\nbegin { $IMPORT; $cache = @{} } process { $CALL | Out-Null }", false)]
    [InlineData("function Invoke-Inventory { process { $CALL } begin { $IMPORT } }", true)]
    [InlineData("function Invoke-Outer { function Invoke-Inventory { begin { $IMPORT } process { $null = $_ } end { $CALL } } }", false)]
    [InlineData("function Invoke-Inventory { begin { $IMPORT; $CALL } }", true)]
    public async Task WorkspaceHelpersProvideAllFourEditorActionsAcrossPipelinePhases(string source, bool useDirtyBuffer)
    {
        using var files = new DotSourcedDefinitionFiles();
        var ct = TestContext.Current.CancellationToken;
        WorkspaceScriptSnapshot[] helpers = useDirtyBuffer ? [new(files.Helper, Helper, 7)] : [];
        if (!useDirtyBuffer)
        {
            await File.WriteAllTextAsync(files.Helper, Helper, ct);
        }
        await using var session = new PowerShellSession("pipeline-workspace-helper");
        var name = await GetCompletions("Get-WorkspaceW^Typo", files, session, source, helpers, ct);
        Assert.Contains(name, row => row is { CompletionText: Name, ReplacementLength: 18, Kind: CompletionKind.Command });
        var option = await GetCompletions(Name + " -Mo^Typo", files, session, source, helpers, ct);
        Assert.Contains(option, row => row is { CompletionText: "-Mode", ReplacementLength: 7, Kind: CompletionKind.ParameterName });
        var value = await GetCompletions(Name + " -Mode 'Relay^Typo'", files, session, source, helpers, ct);
        Assert.Equal(["'Relay Lab'", "'Relay Ready'"], value.Where(row => row.Kind == CompletionKind.ParameterValue).Select(row => row.CompletionText));

        var caller = new WorkspaceScriptSnapshot(files.Main, Render(source, Name + " -Mode 'Relay Lab'"), 4);
        var use = caller.Text.IndexOf(Name, StringComparison.Ordinal);
        var signature = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(
            new WorkspaceSignatureHelpRequest(files.Workspace, caller, use + (Name + " -Mode 'Relay Lab'").Length, helpers), ct));
        Assert.Equal(useDirtyBuffer ? CommandSignatureSource.DotSourcedDraft : CommandSignatureSource.DotSourcedDisk, signature.Source);
        Assert.Equal("Helpers.ps1", signature.SourceFileName);
        Assert.Equal("Mode", Assert.Single(Assert.Single(signature.Signatures).Parameters).Name);
        var definition = Assert.IsType<DotSourcedDefinitionLocation>(await session.GetDotSourcedDefinitionAsync(
            new(files.Workspace, caller, use + 4, helpers), ct));
        Assert.Equal(files.Helper, definition.Target.SourcePath);
        Assert.Equal("function ".Length, definition.NameOffset);
        Assert.Equal(Helper, definition.Target.Text);
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(Name, CommandTypes.Function, nameIsPattern: false));
        Assert.False(File.Exists(files.ExecutedMarker));
    }

    [Theory]
    [InlineData("begin { return; $IMPORT } process { $CALL }")]
    [InlineData("begin { $IMPORT; Set-Alias " + Name + " Get-Date } process { $CALL }")]
    [InlineData("process { $CALL; . $other } begin { $IMPORT }")]
    [InlineData("process { $CALL | ForEach-Object { Set-Alias " + Name + " Get-Date } } begin { $IMPORT }")]
    [InlineData("end { $CALL } process { function " + Name + " {} } begin { $IMPORT }")]
    [InlineData("begin { $IMPORT } process { $CALL; function " + Name + " {} }")]
    [InlineData("begin { $IMPORT } process { function " + Name + " {}; $CALL }")]
    [InlineData("begin { $IMPORT } process { & { $CALL } }")]
    [InlineData("begin { $IMPORT } process { $null = $_ } clean { $CALL }")]
    [InlineData("param($PSScriptRoot) begin { $IMPORT } process { $CALL }")]
    [InlineData("function Invoke-Inventory { param($PSScriptRoot) begin { $IMPORT } process { $CALL } }")]
    [InlineData("function Invoke-Inventory { begin { $IMPORT } process { function Invoke-Local { $CALL } } }")]
    public async Task AmbiguousImportsNeverOverrideNativeBindings(string source)
    {
        using var files = new DotSourcedDefinitionFiles();
        await using var session = new PowerShellSession("ambiguous-pipeline-workspace-helper");
        var ct = TestContext.Current.CancellationToken;
        WorkspaceScriptSnapshot[] helpers = [new(files.Helper, Helper, 7)];
        var candidates = await GetCompletions(Name + " -Mo^Typo", files, session, source, helpers, ct);
        Assert.DoesNotContain(candidates, row => row.ToolTip.Contains("Helpers.ps1", StringComparison.Ordinal));
        var caller = new WorkspaceScriptSnapshot(files.Main, Render(source, Name + " -Mode demo"), 4);
        var use = caller.Text.IndexOf(Name + " -Mode demo", StringComparison.Ordinal);
        Assert.Null(await session.GetDotSourcedDefinitionAsync(new(files.Workspace, caller, use + 4, helpers), ct));
    }

    private static async Task<IReadOnlyList<CompletionItem>> GetCompletions(string call, DotSourcedDefinitionFiles files,
        PowerShellSession session, string template, WorkspaceScriptSnapshot[] helpers, CancellationToken ct)
    {
        var marked = Render(template, call);
        var caret = marked.IndexOf('^');
        var source = marked.Remove(caret, 1);
        var baseline = await session.CompleteEditorAsync(source, caret, ct);
        var projected = await session.CompleteEditorAsync(new WorkspaceCompletionRequest(
            files.Workspace, new(files.Main, source, 4), caret, helpers), ct);
        Assert.Equal(baseline, projected.Take(baseline.Count));
        return projected.Skip(baseline.Count).ToArray();
    }

    private static string Render(string template, string call) => template.Replace("$IMPORT", Import, StringComparison.Ordinal)
        .Replace("$CALL", call, StringComparison.Ordinal);
}
