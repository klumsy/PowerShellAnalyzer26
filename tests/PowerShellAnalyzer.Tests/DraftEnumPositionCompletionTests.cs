using System.Management.Automation;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class DraftEnumPositionCompletionTests
{
    private const string Definition = """
        enum PsaPositionalTint { PsaBrown; PsaBronze; PsaGrey }
        function Set-PsaPositionalTint {
            [CmdletBinding(DefaultParameterSetName='Local', PositionalBinding=$false)]
            param(
                [Parameter(Position=8, ParameterSetName='Local')]
                [Parameter(Position=8, ParameterSetName='Remote')]
                [PsaPositionalTint]$Tint,
                [Parameter(Position=2)][Alias('Where')][string]$Destination,
                [Parameter(ParameterSetName='Local')][switch]$Local,
                [Parameter(ParameterSetName='Remote')][switch]$Remote
            )
            $global:psaPositionDraftEffects++
            "$($PSCmdlet.ParameterSetName):${Destination}:$Tint"
        }
        """;

    [Theory]
    [InlineData("Set-PsaPositionalTint home PsaBr^Typo | Out-Null")]
    [InlineData("Set-PsaPositionalTint PsaBr^Typo -Where home | Out-Null")]
    public async Task AgreedExplicitPositionsSupplyEditorRowsWithTheExactTokenSpan(string query)
    {
        await using var session = new PowerShellSession("draft-enum-positions");
        await ExecuteAsync(session, "$global:psaPositionDraftEffects = 0");
        var (text, caret) = Unmark(Definition + "\n" + query);
        var native = NativeRows(session, text, caret);
        Assert.Empty(native);
        Assert.Equal(native, await session.CompleteAsync(text, caret, Token));

        var rows = await session.CompleteEditorAsync(text, caret, Token);
        Assert.Equal(["PsaBronze", "PsaBrown"], rows.Select(row => row.CompletionText));
        Assert.All(rows, row =>
        {
            Assert.Equal(CompletionKind.ParameterValue, row.Kind);
            Assert.Equal(caret - "PsaBr".Length, row.ReplacementIndex);
            Assert.Equal("PsaBrTypo".Length, row.ReplacementLength);
        });

        await ExecuteAsync(session, """
            if ($global:psaPositionDraftEffects -ne 0 -or
                ([System.Management.Automation.PSTypeName]'PsaPositionalTint').Type) { throw 'Draft was loaded or run' }
            """);
    }

    [Fact]
    public async Task EngineBindsGappedPositionsAndExactNamedAliasesBeforePositionals()
    {
        await using var session = new PowerShellSession("draft-enum-position-binding-proof");
        // Run an isolated, trusted fixture with a distinct type. Completion never runs the editing fixture.
        var fixture = Definition.Replace("PsaPositionalTint", "PsaPositionBindingEvidence", StringComparison.Ordinal);
        var output = await ExecuteAsync(session, fixture + """

            Set-PsaPositionBindingEvidence home PsaBronze
            Set-PsaPositionBindingEvidence PsaBrown -Where home -Remote
            """);
        Assert.Equal(["Local:home:PsaBronze", "Remote:home:PsaBrown"], output.Cast<string>());
    }

    [Fact]
    public async Task DefaultSetDoesNotOverrideConflictingSlotsButAnExactNamedSelectorCanDisambiguate()
    {
        const string declarations = """
            enum PsaPositionSetTint { PsaBronze; PsaBrown }
            function Set-PsaSetTint {
                [CmdletBinding(DefaultParameterSetName='Hue')]
                param(
                    [Parameter(Position=4, ParameterSetName='Hue')][PsaPositionSetTint[]]$Tint,
                    [Parameter(Position=4, ParameterSetName='Text')][string[]]$Label,
                    [Parameter(ParameterSetName='Hue')][switch]$UseHue)
                "$($PSCmdlet.ParameterSetName):$(($Tint ?? $Label) -join ',')"
            }
            """;
        await using var session = new PowerShellSession("draft-enum-conflicting-positions");
        var (conflict, conflictCaret) = Unmark(declarations + "\nSet-PsaSetTint PsaBronze,PsaBr^Typo");
        var native = NativeRows(session, conflict, conflictCaret);
        Assert.Empty(native);
        Assert.Equal(native, await session.CompleteEditorAsync(conflict, conflictCaret, Token));

        var selected = conflict + " -UseHue:$false";
        Assert.Empty(NativeRows(session, selected, conflictCaret));
        var rows = await session.CompleteEditorAsync(selected, conflictCaret, Token);
        Assert.Equal(["PsaBronze", "PsaBrown"], rows.Select(row => row.CompletionText));
        Assert.All(rows, row => Assert.Equal("PsaBrTypo", selected.Substring(row.ReplacementIndex, row.ReplacementLength)));

        var fixture = declarations.Replace("PsaPositionSetTint", "PsaPositionSetEvidence", StringComparison.Ordinal);
        var output = await ExecuteAsync(session, fixture + """

            Set-PsaSetTint PsaBronze,PsaBrown
            Set-PsaSetTint PsaBronze,PsaBrown -UseHue:$false
            """);
        // The default is Hue, but the exact string[] match wins without the named selector.
        Assert.Equal(["Text:PsaBronze,PsaBrown", "Hue:PsaBronze,PsaBrown"], output.Cast<string>());
    }

    [Fact]
    public async Task NativeClrEnumRowsRemainInSdkOrderWithExactSpans()
    {
        await using var session = new PowerShellSession("native-clr-enum-positions");
        var (text, caret) = Unmark("""
            enum PsaUnusedPositionTint { PsaBronze }
            function Set-PsaNativeDay { param([Parameter(Position=8)][DayOfWeek]$Day) }
            Set-PsaNativeDay T^ | Out-Null
            """);
        var native = NativeRows(session, text, caret);
        Assert.Equal(["Thursday", "Tuesday"], native.Select(row => row.CompletionText));
        Assert.Equal(native, await session.CompleteEditorAsync(text, caret, Token));
        Assert.Equal(native, await session.CompleteAsync(text, caret, Token));
    }

    [Fact]
    public async Task LiveCommandStillVetoesPositionalDraftValues()
    {
        await using var session = new PowerShellSession("live-draft-enum-positions");
        await ExecuteAsync(session, "Set-Alias Set-PsaPositionalTint PsaUnavailableTarget");
        var (text, caret) = Unmark(Definition + "\nSet-PsaPositionalTint home PsaBr^Typo");
        var native = NativeRows(session, text, caret);
        Assert.Empty(native);
        Assert.Equal(native, await session.CompleteEditorAsync(text, caret, Token));
    }

    [Theory]
    [InlineData("SwitchParameter")]
    [InlineData("switch")]
    public async Task AnEnumThatLooksLikeASwitchStillConsumesItsNamedArgument(string modeType)
    {
        var definitions = $$"""
            enum {{modeType}} { Online }
            enum PsaShadowingAuditTint { PsaBronze }
            function Set-PsaShadowingAuditTint {
                param(
                    [{{modeType}}]$Mode,
                    [Parameter(Position=0)][string]$Label,
                    [Parameter(Position=1)][PsaShadowingAuditTint]$Tint)
                "${Mode}:${Label}:$Tint"
            }
            """;
        await using var session = new PowerShellSession("draft-enum-shadowed-switch");

        var (label, labelCaret) = Unmark(definitions + "\nSet-PsaShadowingAuditTint -Mode Online PsaBr^Typo");
        var nativeLabel = NativeRows(session, label, labelCaret);
        Assert.Empty(nativeLabel);
        Assert.Equal(nativeLabel, await session.CompleteEditorAsync(label, labelCaret, Token));

        var (tint, tintCaret) = Unmark(definitions + "\nSet-PsaShadowingAuditTint -Mode Online label PsaBr^Typo");
        Assert.Empty(NativeRows(session, tint, tintCaret));
        var candidate = Assert.Single(await session.CompleteEditorAsync(tint, tintCaret, Token));
        Assert.Equal("PsaBronze", candidate.CompletionText);
        Assert.Equal("PsaBrTypo", tint.Substring(candidate.ReplacementIndex, candidate.ReplacementLength));

        var actual = await ExecuteAsync(session, definitions + "\nSet-PsaShadowingAuditTint -Mode Online label PsaBronze");
        Assert.Equal("Online:label:PsaBronze", Assert.Single(actual));
    }

    [Theory]
    [InlineData("param([PsaPositionCheck]$Tint)", "Set-PsaCheck PsaBr^Typo")]
    [InlineData("[CmdletBinding()] param([PsaPositionCheck]$Tint, [switch]$Skip)", "Set-PsaCheck PsaBr^Typo")]
    [InlineData("param([Parameter(Position=0)][PsaPositionCheck]$Tint)", "Set-PsaCheck PsaBr^Typo @more")]
    [InlineData("param([Parameter(Position=0)][PsaPositionCheck]$Tint) dynamicparam {}", "Set-PsaCheck PsaBr^Typo")]
    [InlineData("param([Parameter(Position=0)][string]$Name, [Parameter(Position=2)][PsaPositionCheck]$Tint)", "Set-PsaCheck $name PsaBr^Typo")]
    [InlineData("param([Parameter(Position=0)][PsaPositionCheck]$Tint, [string]$Name)", "Set-PsaCheck PsaBr^Typo -Name $(Get-Item .)")]
    [InlineData("param([Parameter(Position=0)][PsaPositionCheck]$Tint)", "'incoming' | Set-PsaCheck PsaBr^Typo")]
    [InlineData("param([Parameter(Position=0)][PsaPositionCheck]$Tint)", "Set-PsaCheck PsaBr^Typo surplus")]
    [InlineData("param([Parameter(Position=0)][switch]$Flag, [Parameter(Position=1)][PsaPositionCheck]$Tint)", "Set-PsaCheck $true PsaBr^Typo")]
    [InlineData("param([Parameter(Position=0)][string]$Name, [Parameter(Position=0)][PsaPositionCheck]$Tint)", "Set-PsaCheck PsaBr^Typo")]
    [InlineData("param([Parameter(Position=0)][Parameter(ParameterSetName='A')][PsaPositionCheck]$Tint, [Parameter(ParameterSetName='B')][switch]$B)", "Set-PsaCheck PsaBr^Typo")]
    [InlineData("param([Parameter(Position=0,ParameterSetName='A')][Parameter(Position=1,ParameterSetName='B')][PsaPositionCheck]$Tint)", "Set-PsaCheck PsaBr^Typo")]
    public void UnprovenPositionalMappingsDoNotReachLiveLookup(string parameters, string invocation)
    {
        var (text, caret) = Unmark("enum PsaPositionCheck { PsaBronze }\nfunction Set-PsaCheck { " +
            parameters + " }\n" + invocation);
        Assert.Empty(EditorDraftCompletion.Complete(text, caret, (_, _) => [],
            _ => throw new InvalidOperationException("The positional mapping was not proven."), Token));
    }

    [AvaloniaFact]
    public async Task TabAcceptsTheQuotedPositionalValueWithoutTouchingNamedArguments()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        var (text, caret) = Unmark(Definition + "\nSet-PsaPositionalTint 'PsaBr^Typo' -Where home | Out-Null");
        document.Text = text;
        document.CaretOffset = caret;
        Assert.True(view.FocusEditor());
        shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal(["'PsaBronze'", "'PsaBrown'"], view.VisibleCompletionItems);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-draft-enum-position.png", shell.ContentRoot)));

        shell.Window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Assert.Equal(text.Replace("PsaBrTypo", "PsaBrown", StringComparison.Ordinal), document.Text);
        Assert.Equal(document.Text.LastIndexOf(" -Where", StringComparison.Ordinal), editor.CaretOffset);
        Assert.DoesNotContain(shell.ViewModel.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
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

    private static async Task<IReadOnlyList<object?>> ExecuteAsync(PowerShellSession session, string script)
    {
        var events = await session.ExecuteAsync(new ExecutionRequest(script), Token);
        ExecutionSummary? summary = null;
        await foreach (var item in events.ReadAllAsync(Token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
            if (item is ExecutionCompletedEvent completed)
            {
                summary = completed.Summary;
            }
        }
        await session.GetPromptTextAsync(Token);
        return Assert.IsType<ExecutionSummary>(summary).OutputObjects;
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;
}
