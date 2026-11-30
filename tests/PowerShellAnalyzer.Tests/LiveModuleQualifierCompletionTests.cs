using System.Management.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class LiveModuleQualifierCompletionTests
{
    private const string ModuleSetup = """
        Import-Module Microsoft.PowerShell.Management
        $module = New-Module -Name PsaProofInventory -ScriptBlock {
            function Get-PsaProofWidget { param([ValidateSet('Light','Dark')][string]$Theme) }
            function Get-PsaPrivateWidget {}
            Set-Alias psaproofwidget Get-PsaProofWidget
            Export-ModuleMember -Function Get-PsaProofWidget -Alias psaproofwidget
        }
        Import-Module $module
        """;

    [AvaloniaTheory]
    [InlineData("Microsoft.PowerShell.Man^\\Get-Item -LiteralPath . | Out-String", "Microsoft.PowerShell.Management")]
    [InlineData("& PsaProofIn^ventoryTypo\\psaproofwidget -Theme Dark # keep", "PsaProofInventory")]
    public async Task TabCompletesOnlyTheLoadedModuleQualifierOnBothSurfaces(string marked, string module)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var session = Assert.IsType<PowerShellSession>(runspace.Session);
        await LoadFixtureAsync(session);
        var caret = marked.IndexOf('^');
        var draft = marked.Remove(caret, 1);
        var start = draft.StartsWith("& ", StringComparison.Ordinal) ? 2 : 0;
        var separator = draft.IndexOf('\\');
        Assert.Empty(NativeRows(session, draft, caret));

        var candidate = Assert.Single(await session.CompleteAsync(draft, caret, Token));
        Assert.Equal(CompletionKind.Command, candidate.Kind);
        Assert.Equal(module, candidate.CompletionText);
        Assert.Equal(start, candidate.ReplacementIndex);
        Assert.Equal(separator - start, candidate.ReplacementLength);
        Assert.Equal(candidate, Assert.Single(await session.CompleteEditorAsync(draft, caret, Token)));
        var expected = draft[..start] + module + draft[separator..];
        var expectedCaret = start + module.Length;

        var document = Assert.Single(shell.ViewModel.Documents);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        document.Text = draft;
        document.CaretOffset = caret;
        Assert.True(view.FocusEditor());
        RequestCompletion(shell);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal([module], view.VisibleCompletionItems);
        if (module == "PsaProofInventory")
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-live-module-qualifier.png", shell.ContentRoot)));
        }

        AcceptTab(shell);
        Assert.Equal(expected, document.Text);
        Assert.Equal(expectedCaret, editor.CaretOffset);
        Assert.False(view.IsCompletionWindowOpen);

        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        Assert.True(command.Focus());
        command.Text = draft;
        command.CaretIndex = caret;
        RequestCompletion(shell);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Assert.Equal(candidate, Assert.Single(runspace.CommandSuggestions).Item);
        AcceptTab(shell);
        Assert.Equal(expected, command.Text);
        Assert.Equal(expectedCaret, command.CaretIndex);
        Assert.False(popup.IsOpen);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [Fact]
    public async Task LeavesNativeQualifiedAliasCompletionAloneAndDoesNotSuggestUnexportedOrNonCommandTargets()
    {
        await using var session = new PowerShellSession("live-module-qualifier");
        await LoadFixtureAsync(session);
        const string alias = "PsaProofInventory\\psaproofw";
        var native = Assert.Single(NativeRows(session, alias, alias.Length));
        Assert.Equal("PsaProofInventory\\psaproofwidget", native.CompletionText);
        Assert.Equal(native, Assert.Single(await session.CompleteAsync(alias, alias.Length, Token)));
        Assert.Equal(native, Assert.Single(await session.CompleteEditorAsync(alias, alias.Length, Token)));
        foreach (var marked in new[]
        {
            "PsaProofIn^\\Get-PsaPrivateWidget",
            "PsaProofIn^\\Get-Psa",
            "Get-Command PsaProofIn^\\Get-PsaProofWidget",
            "./PsaProofIn^\\Get-PsaProofWidget",
            "& \"PsaProofIn^\\Get-PsaProofWidget\"",
            "# PsaProofIn^\\Get-PsaProofWidget"
        })
        {
            var caret = marked.IndexOf('^');
            var draft = marked.Remove(caret, 1);
            Assert.Equal(NativeRows(session, draft, caret), await session.CompleteAsync(draft, caret, Token));
        }
    }

    [Fact]
    public async Task ReadsOnlyCurrentLoadedExportsEvenWhenUnqualifiedCommandsAreShadowed()
    {
        await using var session = new PowerShellSession("live-module-qualifier");
        await LoadFixtureAsync(session);
        await ExecuteFixtureAsync(session, """
            Import-Module (New-Module -Name PsaProofInventoryArchive -ScriptBlock {
                function Get-PsaProofWidget { throw 'module export must not be run' }
                Export-ModuleMember -Function Get-PsaProofWidget
            })
            function global:Get-Module { throw 'shadowing command must not be run' }
            function global:Get-PsaProofWidget { throw 'unqualified command must not be run' }
            """);
        const string source = "PsaProof\\Get-PsaProofWidget";
        var caret = "PsaProof".Length;
        Assert.Empty(NativeRows(session, source, caret));
        Assert.Equal(
            ["PsaProofInventory", "PsaProofInventoryArchive"],
            (await session.CompleteAsync(source, caret, Token)).Select(row => row.CompletionText));

        const string exact = "PsaProofInventory\\Get-PsaProofWidget";
        Assert.Equal(NativeRows(session, exact, exact.IndexOf('\\')),
            await session.CompleteAsync(exact, exact.IndexOf('\\'), Token));

        await ExecuteFixtureAsync(session, "Microsoft.PowerShell.Core\\Remove-Module -Name PsaProofInventoryArchive,PsaProofInventory");
        Assert.Empty(await session.CompleteAsync(source, caret, Token));
    }

    [Theory]
    [InlineData("using module './not-loaded.psm1'")]
    [InlineData("using assembly './not-loaded.dll'")]
    [InlineData("#requires -Modules PsaMissingModule")]
    [InlineData("[System.Int32, PsaAbsentAssembly]")]
    [InlineData("configuration PsaExample {}")]
    public void UnsafeAdditionalParseShapesDoNotQueryLoadedModules(string preface)
    {
        const string prefix = "PsaProof";
        var source = preface + "\n" + prefix + "\\Get-PsaProofWidget";
        Assert.Empty(LiveModuleQualifierCompletion.CompleteIfMissing(
            source, preface.Length + 1 + prefix.Length, [],
            () => throw new InvalidOperationException("An unverified shape must not reach the module query."), Token));
    }

    private static CompletionItem[] NativeRows(PowerShellSession session, string source, int caret)
    {
        using var engine = System.Management.Automation.PowerShell.Create();
        engine.Runspace = session.NativeRunspace;
        var native = CommandCompletion.CompleteInput(source, caret, options: null, engine);
        return native.CompletionMatches.Select(row => new CompletionItem(row.CompletionText, row.ListItemText, row.ToolTip,
            native.ReplacementIndex, native.ReplacementLength, (CompletionKind)row.ResultType)).ToArray();
    }

    private static Task LoadFixtureAsync(PowerShellSession session) => ExecuteFixtureAsync(session, ModuleSetup);

    private static async Task ExecuteFixtureAsync(PowerShellSession session, string script)
    {
        var events = await session.ExecuteAsync(new ExecutionRequest(script), Token);
        await foreach (var item in events.ReadAllAsync(Token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
        }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static void RequestCompletion(UiShellHandle shell) =>
        shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);

    private static void AcceptTab(UiShellHandle shell) =>
        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
}
