using System.Management.Automation;
using System.Management.Automation.Language;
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

public sealed class DraftEnumValueCompletionTests
{
    private const string Declaration = """
        enum PsaDraftHue { PsaBrown = 4; PsaArchive; PsaBronze = 9 }
        function Set-PsaDraftHue {
            [CmdletBinding()]
            param([Parameter(Mandatory)][Alias('Shade')][PsaDraftHue]$Hue, [string]$Target)
            $global:psaDraftEnumEffects++
        }
        """;

    [Fact]
    public async Task EditorCompletesUnsavedEnumValuesWhereTheSdkAndReplDoNot()
    {
        await using var session = new PowerShellSession("draft-enum-values");
        await RunAsync(session, "$global:psaDraftEnumEffects = 0");
        var (source, caret) = Unmark(Declaration + "\nSet-PsaDraftHue -Target build -Shade PsaBr^Typo | Out-Null");
        Assert.Empty(NativeRows(session, source, caret));
        Assert.Empty(await session.CompleteAsync(source, caret, Token));

        var rows = await session.CompleteEditorAsync(source, caret, Token);
        Assert.Equal(["PsaBronze", "PsaBrown"], rows.Select(row => row.CompletionText));
        Assert.All(rows, row =>
        {
            Assert.Equal(CompletionKind.ParameterValue, row.Kind);
            Assert.Equal(caret - "PsaBr".Length, row.ReplacementIndex);
            Assert.Equal("PsaBrTypo".Length, row.ReplacementLength);
            Assert.Contains("PsaDraftHue", row.ToolTip);
        });

        // The SDK can see the same enum's static members without providing parameter values.
        var (member, memberCaret) = Unmark(Declaration + "\n[PsaDraftHue]::PsaBr^");
        var native = NativeRows(session, member, memberCaret);
        Assert.Equal(["PsaBronze", "PsaBrown"], native.Select(row => row.CompletionText));
        Assert.Equal(native, await session.CompleteEditorAsync(member, memberCaret, Token));
        await RunAsync(session, """
            if ($global:psaDraftEnumEffects -ne 0 -or ([System.Management.Automation.PSTypeName]'PsaDraftHue').Type) {
                throw 'Draft declarations must not be loaded or run'
            }
            """);
    }

    [Fact]
    public async Task CompletesAnAttachedEnumArrayThroughAnExactAliasInItsOwnFunctionBody()
    {
        await using var session = new PowerShellSession("nested-draft-enum-values");
        var (source, caret) = Unmark("function Build-PsaReport {\n" +
            Declaration.Replace("[PsaDraftHue]", "[PsaDraftHue[]]", StringComparison.Ordinal) +
            "\nSet-PsaDraftHue -Shade:PsaArchive,PsaBr^Wrong -Target preview\n}");
        var rows = await session.CompleteEditorAsync(source, caret, Token);
        Assert.Equal(["PsaBronze", "PsaBrown"], rows.Select(row => row.CompletionText));
        Assert.All(rows, row =>
        {
            Assert.Equal(CompletionKind.ParameterValue, row.Kind);
            Assert.Equal("PsaBrWrong", source.Substring(row.ReplacementIndex, row.ReplacementLength));
        });
        Assert.Empty(await session.CompleteAsync(source, caret, Token));
    }

    [Theory]
    [InlineData("Set-PsaDraftHue -Hue:^", false)]
    [InlineData("Set-PsaDraftHue -Target preview -Shade:\t^", false)]
    [InlineData("Set-PsaDraftHue -Shade:^ # keep the comment", false)]
    [InlineData("Set-PsaDraftHue -Hue:^ | Out-Null", false)]
    [InlineData("Set-PsaDraftHue -Hue:^; Write-Output next", false)]
    [InlineData("Set-PsaDraftHue -Shade:^", true)]
    public async Task AttachedColonRecoversOnlyItsMissingValueWithoutChangingTheSdkRows(string invocation, bool nested)
    {
        await using var session = new PowerShellSession("empty-attached-draft-enum");
        var marked = Declaration + "\n" + invocation;
        var (source, caret) = Unmark(nested ? "function Invoke-PsaParent {\n" + marked + "\n}" : marked);
        var native = NativeRows(session, source, caret);
        var items = await session.CompleteEditorAsync(source, caret, Token);
        Assert.Equal(native, items.Take(native.Length));
        var draft = items.Skip(native.Length).ToArray();
        Assert.Equal(["PsaArchive", "PsaBronze", "PsaBrown"], draft.Select(item => item.CompletionText));
        Assert.All(draft, item =>
        {
            Assert.Equal(caret, item.ReplacementIndex);
            Assert.Equal(0, item.ReplacementLength);
            Assert.Equal(CompletionKind.ParameterValue, item.Kind);
            var accepted = Parser.ParseInput(source.Insert(caret, item.CompletionText), out _, out var errors);
            Assert.Empty(errors);
            var command = Assert.IsType<CommandAst>(accepted.Find(node =>
                node is CommandAst candidate && candidate.GetCommandName() == "Set-PsaDraftHue", searchNestedScriptBlocks: true));
            var argument = Assert.IsType<StringConstantExpressionAst>(
                Assert.IsType<CommandParameterAst>(command.CommandElements[^1]).Argument);
            Assert.Equal(item.CompletionText, argument.Value);
        });
        Assert.Equal(native, await session.CompleteAsync(source, caret, Token));
        await RunAsync(session, "Set-Alias Set-PsaDraftHue Get-PsaMissingEnumTarget");
        Assert.Equal(NativeRows(session, source, caret), await session.CompleteEditorAsync(source, caret, Token));
    }

    [Theory]
    [InlineData("Set-PsaDraftHue -Hue ^")]
    [InlineData("Set-PsaDraftHue -Target preview -Shade\t^")]
    [InlineData("Set-PsaDraftHue -Hue ^ # keep the comment")]
    public async Task EmptyNamedSlotsAppendDraftValuesAfterTheExactSdkRows(string invocation)
    {
        await using var session = new PowerShellSession("empty-draft-enum");
        var (source, caret) = Unmark(Declaration + "\n" + invocation);
        var native = NativeRows(session, source, caret);
        Assert.NotEmpty(native);
        Assert.Equal(native, await session.CompleteAsync(source, caret, Token));

        var rows = await session.CompleteEditorAsync(source, caret, Token);
        Assert.Equal(native, rows.Take(native.Length));
        var draft = rows.Skip(native.Length).ToArray();
        Assert.Equal(["PsaArchive", "PsaBronze", "PsaBrown"], draft.Select(item => item.CompletionText));
        Assert.All(draft, item =>
        {
            Assert.Equal(caret, item.ReplacementIndex);
            Assert.Equal(0, item.ReplacementLength);
            Assert.Equal(CompletionKind.ParameterValue, item.Kind);
        });

        await RunAsync(session, "Set-Alias Set-PsaDraftHue Get-PsaMissingEnumTarget");
        native = NativeRows(session, source, caret);
        Assert.Equal(native, await session.CompleteEditorAsync(source, caret, Token));
    }

    [Theory]
    [InlineData("Set-PsaDraftHue -Hue ^ occupied")]
    [InlineData("Set-PsaDraftHue -Hue ^ -Target preview")]
    [InlineData("Set-PsaDraftHue -Hue ^# keep the comment")]
    [InlineData("Set-PsaDraftHue -Hue ^<# keep the comment #>")]
    [InlineData("Set-PsaDraftHue -Hue:^# keep the comment")]
    [InlineData("Set-PsaDraftHue -Hue:^<# keep the comment #>")]
    [InlineData("Set-PsaDraftHue -Hue:^`\n")]
    [InlineData("Set-PsaDraftHue -Hue ^`\n")]
    [InlineData("Set-PsaDraftHue -Hue: ^ occupied")]
    [InlineData("Set-PsaDraftHue -Hue:^ -Target preview")]
    [InlineData("Set-PsaDraftHue -Hue^:")]
    [InlineData("Set-PsaDraftHue -Hue:^ }")]
    [InlineData("Set-PsaDraftHue -Hue ^; Write-Output -InputObject:")]
    [InlineData("Set-PsaDraftHue -Hue:^; Write-Output -InputObject:")]
    [InlineData("Set-PsaDraftHue -Hu:^")]
    [InlineData("Set-PsaDraftHue -Target:^")]
    [InlineData("Set-PsaDraftHue -Hue PsaBrown -Shade ^")]
    [InlineData("Set-PsaDraftHue -Hu ^")]
    [InlineData("Set-PsaDraftHue -Target ^")]
    [InlineData("Set-Alias Set-PsaDraftHue Write-Output; Set-PsaDraftHue -Hue ^")]
    public void DoesNotInventValuesForAnUnprovenEmptySlot(string invocation)
    {
        var (source, caret) = Unmark(Declaration + "\n" + invocation);
        CompletionItem[] native = [new("./authority", "authority", "Native result", caret, 0, CompletionKind.ProviderItem)];
        Assert.Same(native, EditorDraftCompletion.Complete(source, caret, (_, _) => native,
            _ => throw new InvalidOperationException("Unverified empty slots need no live lookup."), Token));
    }

    [Theory]
    [InlineData(CompletionKind.ProviderItem, 1)]
    [InlineData(CompletionKind.ParameterValue, 0)]
    public void RespectsANativeReplacementSpanOrSpecificValue(CompletionKind kind, int length)
    {
        var (source, caret) = Unmark(Declaration + "\nSet-PsaDraftHue -Hue ^");
        CompletionItem[] native = [new("authority", "authority", "Native result", caret - length, length, kind)];
        Assert.Same(native, EditorDraftCompletion.Complete(source, caret, (_, _) => native,
            _ => throw new InvalidOperationException("Authoritative SDK rows need no live lookup."), Token));
    }

    [Fact]
    public async Task LoadedFunctionsAndEvenUnresolvedAliasesBlockDraftEnumValues()
    {
        await using var session = new PowerShellSession("live-draft-enum-shadowing");
        var (source, caret) = Unmark(Declaration + "\nSet-PsaDraftHue -Hue PsaBr^Typo");
        await RunAsync(session, "function Set-PsaDraftHue { param([string]$Hue) throw 'do not run' }");
        var native = NativeRows(session, source, caret);
        Assert.Empty(native);
        Assert.Equal(native, await session.CompleteEditorAsync(source, caret, Token));

        await RunAsync(session, "Set-Alias Set-PsaDraftHue Get-PsaMissingEnumTarget");
        Assert.Equal(NativeRows(session, source, caret), await session.CompleteEditorAsync(source, caret, Token));
    }

    [Fact]
    public async Task IncompatibleParameterSetsDoNotOfferEnumValues()
    {
        await using var session = new PowerShellSession("draft-enum-parameter-sets");
        var (source, caret) = Unmark("""
            enum PsaDraftHue { PsaBronze; PsaBrown }
            function Set-PsaDraftHue {
                param(
                    [Parameter(ParameterSetName='ByHue')][PsaDraftHue]$Hue,
                    [Parameter(ParameterSetName='ByTarget')][string]$Target)
            }
            Set-PsaDraftHue -Target preview -Hue PsaBr^Typo
            """);
        Assert.Empty(await session.CompleteEditorAsync(source, caret, Token));
    }

    [Theory]
    [InlineData("enum PsaDraftHue { PsaBronze }; function Invoke-PsaDemo { param([PsaDraftHue]$Hue) }; Invoke-PsaDemo -Hu PsaBr^Typo")]
    [InlineData("enum PsaDraftHue { PsaBronze }; function Invoke-PsaDemo { param([PsaDraftHue]$Hue) }; Invoke-PsaDemo -Hue PsaBr^Typo @rest")]
    [InlineData("enum PsaDraftHue { PsaBronze }; function Invoke-PsaDemo { param([PsaDraftHue[]]$Hue) }; Invoke-PsaDemo -Hue $unknown,PsaBr^Typo")]
    [InlineData("enum PsaDraftHue { PsaBronze }; function Invoke-PsaDemo { param([PsaDraftHue]$Hue) }; Invoke-PsaDemo -Hue PsaBronze,PsaBr^Typo")]
    [InlineData("enum PsaDraftHue { PsaBronze }; function Invoke-PsaDemo { param([PsaDraftHue]$Hue) }; . Something; Invoke-PsaDemo -Hue PsaBr^Typo")]
    [InlineData("enum PsaDraftHue { PsaBronze }; function Invoke-PsaDemo { param([PsaDraftHue]$Hue) dynamicparam {} }; Invoke-PsaDemo -Hue PsaBr^Typo")]
    [InlineData("[Flags()] enum PsaDraftHue { PsaBronze }; function Invoke-PsaDemo { param([PsaDraftHue]$Hue) }; Invoke-PsaDemo -Hue PsaBr^Typo")]
    [InlineData("enum PsaDraftHue { PsaBronze }; function Other { enum PsaDraftHue { PsaBrown } }; function Invoke-PsaDemo { param([PsaDraftHue]$Hue) }; Invoke-PsaDemo -Hue PsaBr^Typo")]
    [InlineData("if ($true) { enum PsaDraftHue { PsaBronze } }; function Invoke-PsaDemo { param([PsaDraftHue]$Hue) }; Invoke-PsaDemo -Hue PsaBr^Typo")]
    [InlineData("function Invoke-PsaDemo { param([PsaDraftHue]$Hue) }; Invoke-PsaDemo -Hue PsaBr^Typo; enum PsaDraftHue { PsaBronze }")]
    public void UnverifiedShapesDoNotReachLiveLookup(string marked)
    {
        var (source, caret) = Unmark(marked);
        Assert.Empty(EditorDraftCompletion.Complete(source, caret, (_, _) => [],
            _ => throw new InvalidOperationException("Unverified enum values need no live lookup."), Token));
    }

    [AvaloniaFact]
    public async Task TabReplacesTheWholeQuotedValueInTheEditor()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        var (source, caret) = Unmark(Declaration + "\nSet-PsaDraftHue -Hue 'PsaBr^Typo' | Out-Null");
        document.Text = source;
        document.CaretOffset = caret;
        Assert.True(view.FocusEditor());
        shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal(["'PsaBronze'", "'PsaBrown'"], view.VisibleCompletionItems);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-draft-enum-values.png", shell.ContentRoot)));

        shell.Window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Assert.Equal(source.Replace("PsaBrTypo", "PsaBrown", StringComparison.Ordinal), document.Text);
        Assert.Equal(document.Text.LastIndexOf('|') - 1, editor.CaretOffset);
        Assert.DoesNotContain(shell.ViewModel.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
    }

    [AvaloniaTheory]
    [InlineData(" -Shade \t^", "editor-draft-enum-empty-slot.png")]
    [InlineData(" -Shade:^", "editor-draft-enum-attached-colon.png")]
    public async Task TabInsertsTheDraftValueAtTheEmptyCaretWithoutReplacingProviderChoices(string arguments, string screenshot)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var session = Assert.IsType<PowerShellSession>(runspace.Session);
        var fixture = Directory.CreateTempSubdirectory("psa-empty-enum-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(fixture.FullName, "preview.ps1"), "# completion fixture", Token);
            await RunAsync(session, $"Set-Location -LiteralPath '{fixture.FullName.Replace("'", "''", StringComparison.Ordinal)}'");
            var document = Assert.Single(shell.ViewModel.Documents);
            var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
            var (source, caret) = Unmark(Declaration + "\nSet-PsaDraftHue" + arguments);
            var native = await session.CompleteAsync(source, caret, Token);
            Assert.NotEmpty(native);
            var typeColon = source[caret - 1] == ':';
            document.Text = typeColon ? source.Remove(caret - 1, 1) : source;
            document.CaretOffset = typeColon ? caret - 1 : caret;
            Assert.True(view.FocusEditor());
            if (typeColon)
            {
                shell.Window.KeyTextInput(":");
            }
            else
            {
                shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
            }
            await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
            Assert.Equal([.. native.Select(item => item.CompletionText), "PsaArchive", "PsaBronze", "PsaBrown"],
                view.VisibleCompletionItems);
            for (var index = 0; index <= native.Count; index++)
            {
                shell.Window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            }
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, screenshot, shell.ContentRoot)));
            shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Assert.Equal(source.Insert(caret, "PsaBronze"), document.Text);
            Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
        }
        finally
        {
            fixture.Delete(recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task NativeLoadedEnumValuesStillAcceptOnBothSurfaces()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var session = Assert.IsType<PowerShellSession>(runspace.Session);
        await RunAsync(session, "function Set-PsaLiveHue { param([DayOfWeek]$Day) throw 'do not run' }");
        var (source, caret) = Unmark("Set-PsaLiveHue -Day Tu^ | Out-Null");
        const string expected = "Set-PsaLiveHue -Day Tuesday | Out-Null";
        var row = Assert.Single(await session.CompleteAsync(source, caret, Token));
        Assert.Equal("Tuesday", row.CompletionText);

        var document = Assert.Single(shell.ViewModel.Documents);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        document.Text = source;
        document.CaretOffset = caret;
        Assert.True(view.FocusEditor());
        shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal([row.CompletionText], view.VisibleCompletionItems);
        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Assert.Equal(expected, document.Text);

        var workspace = UiTestHost.FindRequiredDescendant<RunspaceWorkspaceView>(shell.Window);
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        Assert.True(command.Focus());
        command.Text = source;
        command.CaretIndex = caret;
        shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => popup.IsOpen);
        Assert.Equal(row, Assert.Single(runspace.CommandSuggestions).Item);
        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Assert.Equal(expected, command.Text);
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    private static (string Source, int Caret) Unmark(string marked)
    {
        var caret = marked.IndexOf('^');
        return (marked.Remove(caret, 1), caret);
    }

    private static CompletionItem[] NativeRows(PowerShellSession session, string source, int caret)
    {
        using var engine = System.Management.Automation.PowerShell.Create();
        engine.Runspace = session.NativeRunspace;
        var native = CommandCompletion.CompleteInput(source, caret, options: null, engine);
        return native.CompletionMatches.Select(row => new CompletionItem(row.CompletionText, row.ListItemText, row.ToolTip,
            native.ReplacementIndex, native.ReplacementLength, (CompletionKind)row.ResultType)).ToArray();
    }

    private static async Task RunAsync(PowerShellSession session, string script)
    {
        var events = await session.ExecuteAsync(new ExecutionRequest(script), Token);
        await foreach (var item in events.ReadAllAsync(Token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
        }
        await session.GetPromptTextAsync(Token);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;
}
