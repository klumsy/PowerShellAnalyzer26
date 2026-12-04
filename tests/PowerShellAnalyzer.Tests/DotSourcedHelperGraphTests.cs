using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class DotSourcedHelperGraphTests
{
    private const string Intro = "$settings = @{ Site = 'Ridge'; Limits = @(4; 8) }\n" +
        ". \"$PSScriptRoot/Helpers.ps1\"\n$labels = 'Relay', 'Node'\n. \"$PSScriptRoot/lib/Loader.ps1\"\n" +
        "$flags = @{ IncludeReadings = $true }\n";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task MixedOpenAndDiskGraphUsesImportOrderAndTheWinningSourceForAllThreeFeatures()
    {
        using var files = new DotSourcedDefinitionFiles();
        var (loader, leaf) = WriteGraph(files);
        var first = new WorkspaceScriptSnapshot(files.Helper,
            "function Get-PsaGraphFirst {}\nfunction Get-PsaGraphReport { param([string]$Earlier) }", 7);
        var draft = new WorkspaceScriptSnapshot(leaf,
            "function Get-PsaGraphReport { param([int]$DraftId) }\nfunction Get-PsaGraphLeaf {}", 12);
        await using var session = new PowerShellSession("dot-sourced-graph");

        const string query = Intro + "Get-PsaGraph";
        var names = await session.CompleteEditorAsync(new WorkspaceCompletionRequest(files.Workspace,
            new(files.Main, query + "Typo # untouched", 3), query.Length, [first, draft]), Token);
        Assert.Equal(["Get-PsaGraphFirst", "Get-PsaGraphReport", "Get-PsaGraphLeaf", "Get-PsaGraphLoader"],
            names.Select(item => item.CompletionText));
        Assert.All(names, item => Assert.Equal((Intro.Length, "Get-PsaGraphTypo".Length), (item.ReplacementIndex, item.ReplacementLength)));
        Assert.Contains("lib/private/Report.ps1", names[1].ToolTip);

        const string parameter = Intro + "Get-PsaGraphReport -";
        var parameters = await session.CompleteEditorAsync(new WorkspaceCompletionRequest(files.Workspace,
            new(files.Main, parameter, 3), parameter.Length, [first, draft]), Token);
        Assert.Equal("-DraftId", Assert.Single(parameters).CompletionText);

        const string invocation = Intro + "Get-PsaGraphReport -DraftId ";
        var caller = new WorkspaceScriptSnapshot(files.Main, invocation, 3);
        var signature = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(
            new WorkspaceSignatureHelpRequest(files.Workspace, caller, invocation.Length, [first, draft]), Token));
        Assert.Equal(CommandSignatureSource.DotSourcedDraft, signature.Source);
        Assert.Equal("lib/private/Report.ps1", signature.SourceFileName);
        Assert.Equal("DraftId", Assert.Single(signature.Signatures).ActiveParameter);
        var location = await session.GetDotSourcedDefinitionAsync(new(files.Workspace, caller, Intro.Length + 2, [first, draft]), Token);
        Assert.Same(draft, location?.Target);
        Assert.Equal("function ".Length, location!.NameOffset);

        // Removing the leaf tab resolves the saved winner, not the open but shadowed first import.
        var closed = Assert.IsType<DotSourcedDefinitionLocation>(await session.GetDotSourcedDefinitionAsync(
            new(files.Workspace, caller, Intro.Length + 2, [first]), Token));
        Assert.Equal(leaf, closed.Target.SourcePath);
        Assert.NotNull(closed.DiskWitness);
        var diskCaller = caller with { Text = Intro + "Get-PsaGraphReport -OnDisk " };
        var onDisk = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(
            new WorkspaceSignatureHelpRequest(files.Workspace, diskCaller, diskCaller.Text.Length, [first]), Token));
        Assert.Equal(CommandSignatureSource.DotSourcedDisk, onDisk.Source);
        Assert.Equal("OnDisk", Assert.Single(onDisk.Signatures).ActiveParameter);

        // A later declaration in the importing helper also shadows its own imports.
        var editedLoader = new WorkspaceScriptSnapshot(loader,
            ". \"$PSScriptRoot/private/Report.ps1\"\nfunction Get-PsaGraphReport { param($FromLoader) }", 19);
        var parent = await session.GetDotSourcedDefinitionAsync(
            new(files.Workspace, caller, Intro.Length + 2, [first, draft, editedLoader]), Token);
        Assert.Same(editedLoader, parent?.Target);
        Assert.False(File.Exists(files.ExecutedMarker));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands("Get-PsaGraphReport",
            System.Management.Automation.CommandTypes.Function, nameIsPattern: false));
    }

    [Fact]
    public void AnUnchangedWinningDraftIsInvalidatedWhenAnotherDiskImportCouldNowShadowIt()
    {
        using var files = new DotSourcedDefinitionFiles();
        WriteGraph(files);
        var first = new WorkspaceScriptSnapshot(files.Helper, "function Get-PsaGraphFirst { param($Reading) }", 7);
        var caller = new WorkspaceScriptSnapshot(files.Main, Intro + "Get-PsaGraphFirst ", 3);
        var request = new WorkspaceSignatureHelpRequest(files.Workspace, caller, caller.Text.Length, [first]);
        var context = Assert.IsType<CommandSignatureContext>(CommandSignatureContext.Find(caller.Text, caller.Text.Length, includeDraft: true));
        var projection = Assert.IsType<DotSourcedSignatureHelp.Projection>(DotSourcedSignatureHelp.Project(request, context, Token));
        var definition = Assert.IsType<DotSourcedDefinitionResolver.DefinitionProjection>(DotSourcedDefinitionResolver.ProjectDefinition(
            new(files.Workspace, caller, Intro.Length + 2, [first]), Token));
        Assert.Equal(CommandSignatureSource.DotSourcedDraft, projection.GetCurrentHelp(Token)?.Source);
        Assert.Same(first, definition.GetCurrentLocation(Token)?.Target);

        File.AppendAllText(Path.Combine(files.Workspace, "lib", "private", "Report.ps1"),
            "\nfunction Get-PsaGraphFirst { param($Changed) }");
        Assert.Null(projection.GetCurrentHelp(Token));
        Assert.Null(definition.GetCurrentLocation(Token));
        Assert.Equal(CommandSignatureSource.DotSourcedDisk,
            DotSourcedSignatureHelp.Project(request, context, Token)?.GetCurrentHelp(Token)?.Source);
    }

    [Fact]
    public async Task VerifiedClosedLocationBecomesStaleWhenItsLoaderChanges()
    {
        using var files = new DotSourcedDefinitionFiles();
        var (loader, leaf) = WriteGraph(files);
        File.WriteAllText(files.Helper, "function Get-PsaGraphReport { param($Earlier) }");
        var caller = new WorkspaceScriptSnapshot(files.Main, Intro + "Get-PsaGraphReport", 3);
        await using var session = new PowerShellSession("closed-dot-sourced-graph");
        var request = new DotSourcedDefinitionRequest(files.Workspace, caller, Intro.Length + 2, []);
        var location = Assert.IsType<DotSourcedDefinitionLocation>(await session.GetDotSourcedDefinitionAsync(request, Token));
        Assert.Equal(leaf, location.Target.SourcePath);
        var witness = Assert.IsAssignableFrom<IDefinitionDiskWitness>(location.DiskWitness);
        Assert.True(await witness.IsCurrentAsync(Token));

        File.AppendAllText(loader, "\nfunction Get-PsaGraphReport { param($Changed) }");
        Assert.False(await witness.IsCurrentAsync(Token));
        var fresh = Assert.IsType<DotSourcedDefinitionLocation>(await session.GetDotSourcedDefinitionAsync(request, Token));
        Assert.Equal(loader, fresh.Target.SourcePath);
        Assert.Equal(fresh.Target.Text.IndexOf(fresh.Name, StringComparison.Ordinal), fresh.NameOffset);
    }

    [Fact]
    public void NativePowerShellUsesTheSameOrderForImportsAndTheImportingFile()
    {
        using var files = new DotSourcedDefinitionFiles();
        var (loader, leaf) = WriteGraph(files);
        File.WriteAllText(files.Helper, "function Get-PsaGraphReport { 'first' }\nfunction Get-PsaGraphParent { 'first' }");
        File.WriteAllText(leaf, "function Get-PsaGraphReport { 'leaf' }\nfunction Get-PsaGraphParent { 'leaf' }");
        File.AppendAllText(loader, "\nfunction Get-PsaGraphParent { 'loader' }");
        File.WriteAllText(files.Main, Intro + "Get-PsaGraphReport\nGet-PsaGraphParent");
        using var shell = System.Management.Automation.PowerShell.Create();
        shell.AddCommand(files.Main);
        Assert.Equal(["leaf", "loader"], shell.Invoke<string>());
        Assert.Empty(shell.Streams.Error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(". \"$PSScriptRoot/Loader.ps1\"")]
    [InlineData(". \"$PSScriptRoot/$Dynamic.ps1\"")]
    [InlineData("function Get-PsaGraphReport {}\nfunction GET-PSAGRAPHREPORT {}")]
    public async Task LaterUnknownOrAmbiguousImportCannotLeaveAnEarlierCandidate(string? later)
    {
        using var files = new DotSourcedDefinitionFiles();
        var (loader, _) = WriteGraph(files);
        if (later is null)
        {
            File.Delete(loader);
        }
        else
        {
            File.WriteAllText(loader, later);
        }
        var first = new WorkspaceScriptSnapshot(files.Helper, "function Get-PsaGraphReport { param($Earlier) }", 7);
        const string query = Intro + "Get-PsaGraphR";
        const string call = Intro + "Get-PsaGraphReport ";
        var caller = new WorkspaceScriptSnapshot(files.Main, call, 3);
        await using var session = new PowerShellSession("incomplete-dot-source-graph");
        Assert.Empty(await session.CompleteEditorAsync(new WorkspaceCompletionRequest(files.Workspace, caller with { Text = query },
            query.Length, [first]), Token));
        Assert.Null(await session.GetEditorCommandSignatureHelpAsync(new WorkspaceSignatureHelpRequest(files.Workspace,
            caller, call.Length, [first]), Token));
        Assert.Null(await session.GetDotSourcedDefinitionAsync(new(files.Workspace, caller, Intro.Length + 2, [first]), Token));
    }

    [Fact]
    public void ImportLimitCountsTransitiveAndRepeatedVisitsTogether()
    {
        using var files = new DotSourcedDefinitionFiles();
        WriteGraph(files);
        const string direct = ". \"$PSScriptRoot/Helpers.ps1\"\n";
        var first = new WorkspaceScriptSnapshot(files.Helper, "function Get-PsaGraphReport {}", 7);
        Assert.Equal("Get-PsaGraphReport", Assert.Single(Complete(14)).CompletionText);
        Assert.Empty(Complete(15));

        CompletionItem[] Complete(int firstVisits)
        {
            var text = string.Concat(Enumerable.Repeat(direct, firstVisits)) + ". \"$PSScriptRoot/lib/Loader.ps1\"\nGet-PsaGraphR";
            return DotSourcedCompletion.Append(new(files.Workspace, new(files.Main, text, 3), text.Length, [first]), [], _ => false, Token);
        }
    }

    private static (string Loader, string Leaf) WriteGraph(DotSourcedDefinitionFiles files)
    {
        var library = Directory.CreateDirectory(Path.Combine(files.Workspace, "lib")).FullName;
        var nested = Directory.CreateDirectory(Path.Combine(library, "private")).FullName;
        var loader = Path.Combine(library, "Loader.ps1");
        var leaf = Path.Combine(nested, "Report.ps1");
        File.WriteAllText(loader, ". \"$PSScriptRoot/private/Report.ps1\"\nfunction Get-PsaGraphLoader {}");
        File.WriteAllText(leaf, "function Get-PsaGraphReport { param([string]$OnDisk) }");
        return (loader, leaf);
    }
}
