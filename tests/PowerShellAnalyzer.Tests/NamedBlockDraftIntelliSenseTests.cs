using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class NamedBlockDraftIntelliSenseTests
{
    private const string Name = "Get-PsaNamedHelper";
    private const string Declaration = "function " + Name + " { param([string]$Destination) throw 'Draft helper must not run' }";
    private const string Query = Name + " -De^Typo";

    [Theory]
    [InlineData("[CmdletBinding()] param()\nbegin { $DECL } process { $CALL }")]
    [InlineData("end { $DECL; $CALL }")]
    [InlineData("function Invoke-Station { begin { $DECL } process { $CALL } }")]
    [InlineData("function Invoke-Station { end { $CALL } process { $null = $_ } begin { $DECL } }")]
    [InlineData("function Invoke-Station { process { $DECL; $CALL } }")]
    [InlineData("function Invoke-Station { clean { $DECL; $CALL } }")]
    [InlineData("function Invoke-Station { begin { function Get-Name { return }; $DECL } end { $CALL } }")]
    [InlineData("function Invoke-Station { begin { function Invoke-Local { $DECL; $CALL } } }")]
    public async Task CompletionSignatureAndDefinitionUseTheSameProvenPhase(string template)
    {
        await using var session = new PowerShellSession("named-block-draft");
        var token = TestContext.Current.CancellationToken;
        var marked = template.Replace("$DECL", Declaration, StringComparison.Ordinal).Replace("$CALL", Query, StringComparison.Ordinal);
        var caret = marked.IndexOf('^');
        var source = marked.Remove(caret, 1);
        var commandStart = source.IndexOf(Query.Replace("^", "", StringComparison.Ordinal), StringComparison.Ordinal);
        var declarationStart = source.IndexOf("function " + Name, StringComparison.Ordinal) + "function ".Length;
        var completion = Assert.Single(await session.CompleteEditorAsync(source, caret, token), row => row.CompletionText == "-Destination");
        Assert.Equal((commandStart + Name.Length + 1, "-DeTypo".Length), (completion.ReplacementIndex, completion.ReplacementLength));
        Assert.Equal(CompletionKind.ParameterName, completion.Kind);
        var signature = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(source, commandStart + Name.Length, token));
        Assert.Equal(CommandSignatureSource.EditorDraft, signature.Source);
        Assert.Equal("Destination", Assert.Single(Assert.Single(signature.Signatures).Parameters).Name);
        var definition = Assert.IsType<BufferDefinitionLocation>(BufferDefinitionResolver.Resolve(source, commandStart + 4, workspace: null, token));
        Assert.Equal(declarationStart, definition.NameOffset);
        var nameDraft = source.Remove(commandStart + Name.Length - 3, 3);
        Assert.Contains(await session.CompleteEditorAsync(nameDraft, commandStart + Name.Length - 3, token),
            candidate => candidate is { CompletionText: Name, Kind: CompletionKind.Command } && candidate.ReplacementIndex == commandStart);
        Assert.Null(await session.GetCommandSignatureHelpAsync(source, commandStart + Name.Length, token));
    }

    [Theory]
    [InlineData("begin { if ($true) { return }; $DECL } process { $CALL }")]
    [InlineData("begin { $DECL } process { $CALL; function Get-PsaNamedHelper {} }")]
    [InlineData("begin { $DECL } process { function Get-PsaNamedHelper {} } end { $CALL }")]
    [InlineData("process { $DECL } end { $CALL }")]
    [InlineData("begin { $DECL } clean { $CALL }")]
    [InlineData("process { $CALL; $DECL }")]
    [InlineData("end { $CALL } process { Set-Alias Get-PsaNamedHelper Get-Item } begin { $DECL }")]
    [InlineData("process { $CALL; Set-Alias Get-PsaNamedHelper Get-Item } begin { $DECL }")]
    [InlineData("process { $CALL } begin { $DECL; . $helper }")]
    [InlineData("dynamicparam { } begin { $DECL } process { $CALL }")]
    [InlineData("begin { $DECL } process { & { $CALL } }")]
    [InlineData("begin { $DECL } process { function Invoke-Inner { $CALL } }")]
    public async Task ADeclarationThatMightNotBeVisibleDoesNotSupplyDraftMetadata(string body)
    {
        await using var session = new PowerShellSession("ambiguous-named-block-draft");
        var token = TestContext.Current.CancellationToken;
        var marked = "function Invoke-Station { " + body.Replace("$DECL", Declaration, StringComparison.Ordinal)
            .Replace("$CALL", Query, StringComparison.Ordinal) + " }";
        var caret = marked.IndexOf('^');
        var source = marked.Remove(caret, 1);
        var start = caret - (Name + " -De").Length;
        Assert.DoesNotContain(await session.CompleteEditorAsync(source, caret, token), row => row.CompletionText == "-Destination");
        Assert.Null(await session.GetEditorCommandSignatureHelpAsync(source, start + Name.Length, token));
        Assert.Null(BufferDefinitionResolver.Resolve(source, start + 4, workspace: null, token));
    }

    [Fact]
    public async Task ALoadedAliasKeepsItsNativeCompletionAndSignatureInANamedRootBlock()
    {
        await using var session = new PowerShellSession("named-block-native-precedence");
        var token = TestContext.Current.CancellationToken;
        var events = await session.ExecuteAsync(new ExecutionRequest(
            "function Get-PsaNamedTarget { param($LiveValue) }; Set-Alias Get-PsaNamedHelper Get-PsaNamedTarget"), token);
        await foreach (var item in events.ReadAllAsync(token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
        }

        var source = "begin { " + Declaration + " } process { " + Name + " - }";
        var caret = source.LastIndexOf("- }", StringComparison.Ordinal) + 1;
        var native = source.Replace("function " + Name, "function Set-PsaNamedHelper", StringComparison.Ordinal);
        var expected = await session.CompleteAsync(native, caret, token);
        Assert.Contains(expected, row => row.CompletionText == "-LiveValue");
        Assert.Equal(expected, await session.CompleteEditorAsync(source, caret, token));
        var signature = Assert.IsType<CommandSignatureHelp>(await session.GetEditorCommandSignatureHelpAsync(source, caret - 2, token));
        Assert.Equal(CommandSignatureSource.Runspace, signature.Source);
        Assert.Equal("LiveValue", Assert.Single(Assert.Single(signature.Signatures).Parameters).Name);
    }

    [AvaloniaFact]
    public async Task EditorCompletesTheBeginHelperAtTheExactProcessToken()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        shell.Window.Width = 1024;
        shell.Window.Height = 760;
        var document = shell.ViewModel.SelectedDocument!;
        var editor = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var head = "function Invoke-Station {\n    begin {\n        " + Declaration + "\n    }\n    process {\n        " + Name;
        const string tail = " | Out-Null # keep\n    }\n}\n";
        document.Text = head + " -DeTypo" + tail;
        document.CaretOffset = head.Length + " -De".Length;
        Assert.True(editor.FocusEditor());
        shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => editor.IsCompletionWindowOpen);
        Assert.Equal(["-Destination"], editor.VisibleCompletionItems);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-named-block-intellisense.png", shell.ContentRoot)));
        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Assert.Equal(head + " -Destination" + tail, document.Text);
        Assert.Equal(head.Length + " -Destination".Length, document.CaretOffset);
        document.CaretOffset = head.Length - 2;
        shell.Window.KeyPress(Key.Space, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => shell.Window.GetVisualDescendants().OfType<CommandSignatureCard>().Any(card => card.IsEffectivelyVisible));
        var card = shell.Window.GetVisualDescendants().OfType<CommandSignatureCard>().Single(control => control.IsEffectivelyVisible);
        Assert.Equal("Editor draft", card.FindControl<TextBlock>("SignatureOrigin")!.Text);
        Assert.Contains("-Destination", card.FindControl<TextBlock>("SignatureSyntax")!.Text);
        shell.Window.KeyPress(Key.F12, RawInputModifiers.Alt, PhysicalKey.F12, null);
        var declarationStart = head.IndexOf("function " + Name, StringComparison.Ordinal) + "function ".Length;
        await UiTestHost.WaitForAsync(() => document.CaretOffset == declarationStart);
        Assert.Equal(head + " -Destination" + tail, document.Text);
        Assert.DoesNotContain(shell.ViewModel.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
    }
}
