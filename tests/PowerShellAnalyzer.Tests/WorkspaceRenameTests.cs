using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class WorkspaceRenameTests
{
    private const string Old = "Get-PsaSignal";
    private const string New = "Read-PsaSignal";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("function")]
    [InlineData("filter")]
    public async Task PlansSourceEditsWithoutExecutingAndLeavesMatchingStringsAlone(string declaration)
    {
        var root = WorkspaceReferenceTests.CreateWorkspace();
        try
        {
            var text = $"{declaration} {Old} {{ throw 'Do not execute' }}\r\nGET-PSASIGNAL; {Old}\r\n'{Old}' # {Old}\r\n";
            var file = new WorkspaceSource(Path.Combine(root.FullName, "Signal.ps1"), "Signal.ps1", text, null);
            var unrelated = new WorkspaceSource(Path.Combine(root.FullName, "Unrelated.ps1"), "Unrelated.ps1",
                $"function {Old} {{ 'unrelated binding' }}\n{Old}", null);
            var request = Request(root, file, unrelated);
            await using var session = new PowerShellSession("rename-exact");
            var analysis = await session.AnalyzeWorkspaceRenameAsync(request, New, Token);
            var references = Assert.IsType<WorkspaceReferences>(analysis.References);
            var edit = Assert.IsType<WorkspaceReplacement.Change>(
                WorkspaceReplacement.ComposeRename(file, references.Entries, Old, New, Token));
            Assert.Equal($"{declaration} {New} {{ throw 'Do not execute' }}\r\n{New}; {New}\r\n'{Old}' # {Old}\r\n", edit.Updated);
            Assert.Equal(3, edit.Edits.Count);
            Assert.Equal(2, edit.Lines.Count);
            Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(Old,
                System.Management.Automation.CommandTypes.Function | System.Management.Automation.CommandTypes.Filter, false));
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("Read-PsaSignal", "function Read-PsaSignal {}", "declaration already uses")]
    [InlineData("Read-PsaSignal", "Read-PsaSignal", "call already uses")]
    [InlineData("Read-PsaSignal", "Read-Psa`Signal", "call already uses")]
    [InlineData("Read-PsaSignal", "Get-PsaSignal", "could not be resolved")]
    [InlineData("Read-PsaSignal", "& 'Get-PsaSignal'", "indirect invocation")]
    [InlineData("Read-PsaSignal", "Get-Psa`Signal", "indirect invocation")]
    [InlineData("Read-PsaSignal", "Set-Alias signal Get-PsaSignal", "alias")]
    [InlineData("Read-PsaSignal", "${function:Get-PsaSignal}", "function-provider")]
    [InlineData("Get-Date", "", "already a command")]
    [InlineData("if", "", "valid PowerShell")]
    [InlineData("Get-PsaSignal", "", "case-insensitive")]
    public async Task DeclinesConflictsAndUnprovenUses(string proposed, string otherText, string reason)
    {
        var root = WorkspaceReferenceTests.CreateWorkspace();
        try
        {
            var file = new WorkspaceSource(Path.Combine(root.FullName, "Signal.ps1"), "Signal.ps1", $"function {Old} {{}}", null);
            var other = new WorkspaceSource(Path.Combine(root.FullName, "Other.ps1"), "Other.ps1", otherText, null);
            var request = Request(root, file, other);
            await using var session = new PowerShellSession("rename-conflicts");
            var outcome = await session.AnalyzeWorkspaceRenameAsync(request, proposed, Token);
            Assert.Null(outcome.References);
            Assert.Contains(reason, outcome.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task RequiresACompleteCatalogAndVerifiedImportForModuleExports()
    {
        var root = WorkspaceReferenceTests.CreateWorkspace();
        try
        {
            var path = Path.Combine(root.FullName, "Signal.psm1");
            var source = new WorkspaceSource(path, "Signal.psm1", $"function {Old} {{}}", null);
            var request = Request(root, source);
            await using var session = new PowerShellSession("rename-incomplete");
            var outcome = await session.AnalyzeWorkspaceRenameAsync(request, New, Token);
            Assert.Null(outcome.References);
            Assert.Contains("verified workspace import", outcome.Message, StringComparison.Ordinal);
            outcome = await session.AnalyzeWorkspaceRenameAsync(request with { Sources = new([source], 0, true) }, New, Token);
            Assert.Null(outcome.References);
            Assert.Contains("incomplete", outcome.Message, StringComparison.Ordinal);
        }
        finally { root.Delete(recursive: true); }
    }

    private static WorkspaceReferenceRequest Request(DirectoryInfo root, WorkspaceSource origin, params WorkspaceSource[] others) =>
        new(root.FullName, origin, origin.Text.IndexOf(Old, StringComparison.Ordinal), new([origin, .. others], 0, false), []);
}
