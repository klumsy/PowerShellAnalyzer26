using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class NestedDotSourcedIntelliSenseTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private const string Import = ". \"${PSScriptRoot}/lib/Inventory Tools/Helpers.ps1\"\n";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NestedHelperProvidesCompletionAndSignaturesFromTheExactSource(bool open)
    {
        using var files = new DotSourcedDefinitionFiles();
        var callerDir = Directory.CreateDirectory(Path.Combine(files.Workspace, "scripts")).FullName;
        var caller = Path.Combine(callerDir, "Main.ps1");
        File.WriteAllText(caller, "# The editor draft contains the import.");
        var nested = Directory.CreateDirectory(Path.Combine(callerDir, "lib", "Inventory Tools")).FullName;
        var helper = Path.Combine(nested, "Helpers.ps1");
        File.WriteAllText(helper, "function Get-NestedReport { param([string]$DiskName) throw 'Do not execute this definition' }");
        File.WriteAllText(files.Helper, "function Get-NestedWrongLocation {}");
        var buffer = new WorkspaceScriptSnapshot(helper, "function Get-NestedReport { param([int]$DraftId) }", 19);
        var decoy = new WorkspaceScriptSnapshot(files.Helper, "function Get-NestedWrongLocation {}", 4);
        var snapshots = open ? new[] { decoy, buffer } : new[] { decoy };
        await using var session = new PowerShellSession("descendant-intellisense");

        const string partial = Import + "Get-NestedR";
        var name = Assert.Single(await session.CompleteEditorAsync(
            new WorkspaceCompletionRequest(files.Workspace, new(caller, partial + "Typo # keep", 3), partial.Length, snapshots), Token));
        Assert.Equal("Get-NestedReport", name.CompletionText);
        Assert.Contains("lib/Inventory Tools/Helpers.ps1", name.ToolTip);
        Assert.Equal((Import.Length, "Get-NestedRTypo".Length), (name.ReplacementIndex, name.ReplacementLength));

        var prefix = Import + "Get-NestedReport -D";
        var parameter = Assert.Single(await session.CompleteEditorAsync(
            new WorkspaceCompletionRequest(files.Workspace, new(caller, prefix, 3), prefix.Length, snapshots), Token));
        Assert.Equal(open ? "-DraftId" : "-DiskName", parameter.CompletionText);

        var invocation = Import + "Get-NestedReport " + parameter.CompletionText + " ";
        var invocationSnapshot = new WorkspaceScriptSnapshot(caller, invocation, 3);
        var signature = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(
            new WorkspaceSignatureHelpRequest(files.Workspace, invocationSnapshot, invocation.Length, snapshots), Token));
        Assert.Equal(open ? CommandSignatureSource.DotSourcedDraft : CommandSignatureSource.DotSourcedDisk, signature.Source);
        Assert.Equal("lib/Inventory Tools/Helpers.ps1", signature.SourceFileName);
        Assert.Equal(parameter.CompletionText[1..], Assert.Single(signature.Signatures).ActiveParameter);

        var definition = await session.GetDotSourcedDefinitionAsync(
            new(files.Workspace, invocationSnapshot, Import.Length + 1, snapshots), Token);
        if (open)
        {
            Assert.Same(buffer, definition?.Target);
            Assert.Equal("function ".Length, definition!.NameOffset);
        }
        else
        {
            Assert.Equal(helper, definition?.Target.SourcePath);
            Assert.NotNull(definition!.DiskWitness);
        }

        Assert.False(File.Exists(files.ExecutedMarker));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("Get-NestedReport",
            System.Management.Automation.CommandTypes.Function, nameIsPattern: false));
    }

    [Theory]
    [InlineData("lib/../Helpers.ps1")]
    [InlineData("lib/./Helpers.ps1")]
    [InlineData("lib//Helpers.ps1")]
    [InlineData("lib/Helper*.ps1")]
    [InlineData("lib/Help`ers.ps1")]
    public async Task NonLiteralPathSpellingDoesNotReadTheExistingHelper(string path)
    {
        using var files = new DotSourcedDefinitionFiles();
        var library = Directory.CreateDirectory(Path.Combine(files.Workspace, "lib")).FullName;
        const string text = "function Get-NestedReport { param([int]$Reading) }";
        File.WriteAllText(files.Helper, text);
        File.WriteAllText(Path.Combine(library, "Helpers.ps1"), text);
        var caller = $". \"$PSScriptRoot/{path}\"\nGet-NestedR";
        await using var session = new PowerShellSession("nonliteral-descendant");
        Assert.Empty(await session.CompleteEditorAsync(new WorkspaceCompletionRequest(files.Workspace,
            new(files.Main, caller, 3), caller.Length, []), Token));
    }

    [Fact]
    public async Task LinkedHelperAncestorNeverContributesOpenOrDiskIntelliSense()
    {
        using var files = new DotSourcedDefinitionFiles();
        var external = Directory.CreateDirectory(Path.Combine(files.Root, "external")).FullName;
        var text = "function Get-NestedReport { param([int]$Elsewhere) }";
        File.WriteAllText(Path.Combine(external, "Helpers.ps1"), text);
        var library = Directory.CreateDirectory(Path.Combine(files.Workspace, "lib")).FullName;
        var linked = Path.Combine(library, "Inventory Tools");
        try
        {
            Directory.CreateSymbolicLink(linked, external);
        }
        catch (Exception error) when (OperatingSystem.IsWindows() && error is (IOException or UnauthorizedAccessException))
        {
            return; // Unprivileged Windows test hosts may disable link creation.
        }

        await using var session = new PowerShellSession("linked-descendant-intellisense");
        var snapshot = new WorkspaceScriptSnapshot(files.Main, Import + "Get-NestedReport ", 3);
        foreach (var scripts in new WorkspaceScriptSnapshot[][] { [], [new(Path.Combine(linked, "Helpers.ps1"), text, 19)] })
        {
            Assert.Empty(await session.CompleteEditorAsync(new WorkspaceCompletionRequest(files.Workspace,
                snapshot with { Text = Import + "Get-NestedR" }, Import.Length + "Get-NestedR".Length, scripts), Token));
            Assert.Null(await session.GetEditorCommandSignatureHelpAsync(new WorkspaceSignatureHelpRequest(files.Workspace,
                snapshot, snapshot.Text.Length, scripts), Token));
            Assert.Null(await session.GetDotSourcedDefinitionAsync(new(files.Workspace, snapshot, Import.Length + 1, scripts), Token));
        }
    }
}
