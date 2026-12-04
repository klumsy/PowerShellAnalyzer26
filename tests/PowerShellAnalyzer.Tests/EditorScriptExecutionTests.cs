using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorScriptExecutionTests
{
    [Fact]
    public async Task NamedEditorDraftKeepsItsFileIdentityAndUsesTheInteractiveScope()
    {
        using var files = new WorkspaceModuleCompletionTests.Files(" [relay]'s script");
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(files.CallerPath, "throw 'The saved copy must not run.'", token);
        var working = Directory.CreateDirectory(Path.Combine(files.Root, "Working")).FullName;
        await using var session = new PowerShellSession("editor-document");
        var context = Assert.IsAssignableFrom<ProviderLocationContext>(session.CaptureProviderLocationContext());
        Assert.Null((await session.TrySetProviderLocationAsync(context, "FileSystem::" + working, token)).Error);
        const string draft = """
            param([int]$seed = 41)
            $reading = $seed + 1
            function Get-PsaDraftReading { $reading }
            $PSScriptRoot
            $PSCommandPath
            $args.Count
            (Get-Location).ProviderPath
            """;
        var summary = Assert.Single((await RunAsync(session,
            new ExecutionRequest(draft, SourcePath: files.CallerPath), token)).OfType<ExecutionCompletedEvent>()).Summary;
        Assert.Empty(summary.Errors);
        Assert.Equal(new object?[] { files.Root, files.CallerPath, 0, working }, summary.OutputObjects);
        Assert.Equal("throw 'The saved copy must not run.'", await File.ReadAllTextAsync(files.CallerPath, token));

        var followUp = Assert.Single((await RunAsync(session, new ExecutionRequest(
            "Get-PsaDraftReading; $args.Count; (Get-History -Count 1).CommandLine",
            ExecutionKind.SingleLine, AddToHistory: false), token)).OfType<ExecutionCompletedEvent>()).Summary;
        Assert.Empty(followUp.Errors);
        Assert.Equal(new object?[] { 42, 0, draft }, followUp.OutputObjects);
    }

    [Fact]
    public async Task RuntimeErrorFromACompiledDraftUsesTheDraftPathAndCoordinates()
    {
        using var files = new WorkspaceModuleCompletionTests.Files();
        var token = TestContext.Current.CancellationToken;
        const string draft = "# unsaved lead-in\n\nGet-Item -LiteralPath (Join-Path $PSScriptRoot 'missing-relay.ps1')";
        await using var session = new PowerShellSession("editor-document-error");
        var events = await RunAsync(session, new ExecutionRequest(draft, SourcePath: files.CallerPath), token);
        var error = Assert.Single(events.OfType<ErrorReceivedEvent>());
        Assert.Contains("missing-relay.ps1", error.Text);
        var source = Assert.IsType<RuntimeErrorSource>(error.Snapshot?.Source);
        Assert.Equal(files.CallerPath, source.FilePath);
        Assert.Equal((3, 1), (source.Line, source.Column));
        Assert.Equal(RuntimeErrorSource.Fingerprint(draft), source.SourceFingerprint);
    }

    private static async Task<IReadOnlyList<SessionEvent>> RunAsync(PowerShellSession session, ExecutionRequest request, CancellationToken token)
    {
        var events = await session.ExecuteAsync(request, token);
        var result = new List<SessionEvent>();
        await foreach (var item in events.ReadAllAsync(token)) result.Add(item);
        return result;
    }
}
