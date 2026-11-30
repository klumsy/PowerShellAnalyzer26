using System.Management.Automation;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Views;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class DraftEnumImplicitPositionCompletionTests
{
    private const string Enum = "enum PsaImplicitDraftTint { PsaBrown; PsaBronze; PsaGrey }\n";

    [Theory]
    [InlineData("Set-Alias -Name Set-PsaAliasTint -Value Write-PsaAliasText", true, true)]
    [InlineData("sal Set-PsaAliasTint Write-PsaAliasText", true, true)]
    [InlineData("Microsoft.PowerShell.Utility\\New-Alias -Name:'Set-PsaAliasTint' -Value Write-PsaAliasText", true, true)]
    [InlineData("Set-Alias -Value Write-PsaAliasText -Name $aliasName", true, false)]
    [InlineData("Set-Alias -Name OtherPsaAlias -Value Write-PsaAliasText", false, true)]
    public async Task DraftAliasWritesCannotRedirectProvenEnumCompletion(string alias, bool shadows, bool executeEvidence)
    {
        var definition = Enum + """
            function Set-PsaAliasTint { param([PsaImplicitDraftTint]$Label) "enum:$Label" }
            function Write-PsaAliasText { param([string]$Label) "text:$Label" }
            """;
        await using var session = new PowerShellSession("draft-alias-enum-values");
        foreach (var argument in new[] { "PsaBr^Typo", "-Label PsaBr^Typo" })
        {
            var (source, caret) = Unmark($"{definition}\n{alias}\nSet-PsaAliasTint {argument}");
            var baseline = NativeRows(session, source, caret);
            Assert.Empty(baseline);
            var rows = await session.CompleteEditorAsync(source, caret, Token);
            Assert.Equal(shadows ? [] : new[] { "PsaBronze", "PsaBrown" }, rows.Select(row => row.CompletionText));
        }

        if (executeEvidence)
        {
            var output = await ExecuteAsync(session, $"{Evidence(definition)}\n{alias}\nSet-PsaAliasTint PsaBronze");
            Assert.Equal(shadows ? "text:PsaBronze" : "enum:PsaBronze", Assert.Single(output));
        }
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("", true)]
    [InlineData("[CmdletBinding()]", false)]
    [InlineData("[CmdletBinding(PositionalBinding=$true)]", false)]
    public async Task EngineAndEditorAgreeOnDeclarationOrderAndExactNamedRemoval(string binding, bool inline)
    {
        await using var session = new PowerShellSession("draft-enum-implicit-values");
        await ExecuteAsync(session, "$global:psaImplicitEffects = 0");
        var definition = Definition(binding, inline: inline);
        foreach (var query in new[]
        {
            "Set-PsaImplicitTint home PsaBr^Typo end -Fast | Out-Null",
            "Set-PsaImplicitTint PsaBr^Typo end -Where home | Out-Null"
        })
        {
            var (source, caret) = Unmark(definition + "\n" + query);
            var native = NativeRows(session, source, caret);
            Assert.Empty(native);
            Assert.Equal(native, await session.CompleteAsync(source, caret, Token));
            var rows = await session.CompleteEditorAsync(source, caret, Token);
            Assert.Equal(["PsaBronze", "PsaBrown"], rows.Select(row => row.CompletionText));
            Assert.All(rows, row =>
            {
                Assert.Equal(CompletionKind.ParameterValue, row.Kind);
                Assert.Equal(caret - "PsaBr".Length, row.ReplacementIndex);
                Assert.Equal("PsaBrTypo".Length, row.ReplacementLength);
            });
        }

        await ExecuteAsync(session, """
            if ($global:psaImplicitEffects -ne 0 -or
                ([System.Management.Automation.PSTypeName]'PsaImplicitDraftTint').Type) { throw 'Draft was loaded or run' }
            """);
        // These trusted and separately named fixtures test actual runtime binding.
        var output = await ExecuteAsync(session, Evidence(definition) + """

            $parameters = (Get-Command Set-PsaImplicitTint).ParameterSets[0].Parameters
            foreach ($name in 'Path','Fast','Tint','Suffix') {
                "$name=$($parameters.Where({ $_.Name -eq $name })[0].Position)"
            }
            Set-PsaImplicitTint home PsaBronze end -Fast
            Set-PsaImplicitTint PsaBrown end -Where home
            """);
        Assert.Equal(["Path=0", "Fast=-2147483648", "Tint=1", "Suffix=2", "home:True:PsaBronze:end", "home:False:PsaBrown:end"],
            output.Cast<string>());
    }

    [Theory]
    [InlineData("[CmdletBinding(PositionalBinding=$false)]", "")]
    [InlineData("[CmdletBinding(PositionalBinding=$true)]", "[Parameter(ParameterSetName='Only')]")]
    public async Task DisabledPositionsAndEvenASingleNamedSetDeclineExactlyAsTheEngineDoes(string binding, string attribute)
    {
        var definition = Enum + "\nfunction Set-PsaImplicitTint { " + binding + " param(" + attribute +
            "[PsaImplicitDraftTint]$Tint) throw 'should not reach the body' }";
        await using var session = new PowerShellSession("disabled-enum-implicit-values");
        var (source, caret) = Unmark(definition + "\nSet-PsaImplicitTint PsaBr^Typo");
        var native = NativeRows(session, source, caret);
        Assert.Empty(native);
        Assert.Equal(native, await session.CompleteEditorAsync(source, caret, Token));

        var output = await ExecuteAsync(session, Evidence(definition) + """

            (Get-Command Set-PsaImplicitTint).ParameterSets[0].Parameters.Where({ $_.Name -eq 'Tint' })[0].Position
            try { Set-PsaImplicitTint PsaBronze -ErrorAction Stop } catch { $_.FullyQualifiedErrorId.Split(',')[0] }
            """);
        Assert.Equal([int.MinValue, "PositionalParameterNotFound"], output);
    }

    [Fact]
    public async Task SplatCanChangeTheRealSlotAndIsNeverInferred()
    {
        var definition = Definition("");
        var (source, caret) = Unmark(definition + "\nSet-PsaImplicitTint PsaBr^Typo end @named");
        await using var session = new PowerShellSession("splatted-enum-implicit-values");
        var native = NativeRows(session, source, caret);
        Assert.Equal(native, await session.CompleteEditorAsync(source, caret, Token));
        var output = await ExecuteAsync(session, Evidence(definition) + """

            $named = @{ Path = 'home' }
            Set-PsaImplicitTint PsaBronze end @named
            """);
        Assert.Equal("home:False:PsaBronze:end", Assert.Single(output));
    }

    [Fact]
    public async Task UnpositionedEnumDoesNotGetAnImplicitSlotWhenAnotherParameterHasAnExplicitPosition()
    {
        var definition = Enum + """
            function Set-PsaImplicitTint {
                param([PsaImplicitDraftTint]$Tint, [Parameter(Position=8)][string]$Path)
                "${Path}:${Tint}"
            }
            """;
        var (source, caret) = Unmark(definition + "\nSet-PsaImplicitTint PsaBr^Typo");
        await using var session = new PowerShellSession("mixed-enum-implicit-values");
        var native = NativeRows(session, source, caret);
        Assert.Empty(native);
        Assert.Equal(native, await session.CompleteEditorAsync(source, caret, Token));
        var output = await ExecuteAsync(session, Evidence(definition) + "\nSet-PsaImplicitTint PsaBronze");
        Assert.Equal("PsaBronze:", Assert.Single(output));
    }

    [Fact]
    public async Task NativeImplicitClrEnumOrderAndSpansAreUnchanged()
    {
        var (source, caret) = Unmark(Enum + """
            function Set-PsaNativeImplicitDay { [CmdletBinding()] param([switch]$Fast, [DayOfWeek]$Day) }
            Set-PsaNativeImplicitDay T^ | Out-Null
            """);
        await using var session = new PowerShellSession("native-enum-implicit-values");
        var native = NativeRows(session, source, caret);
        Assert.Equal(["Thursday", "Tuesday"], native.Select(row => row.CompletionText));
        Assert.All(native, row =>
        {
            Assert.Equal(caret - 1, row.ReplacementIndex);
            Assert.Equal(1, row.ReplacementLength);
        });
        Assert.Equal(native, await session.CompleteEditorAsync(source, caret, Token));
        Assert.Equal(native, await session.CompleteAsync(source, caret, Token));
    }

    [Theory]
    [InlineData("Set-PsaImplicitTint $(throw 'must not execute') PsaBr^Typo end")]
    [InlineData("Set-PsaImplicitTint home PsaBr^Typo $(throw 'must not execute')")]
    [InlineData("Set-PsaImplicitTint PsaBr^Typo end -Where $path")]
    [InlineData("Set-PsaImplicitTint PsaBr^Typo end -Wh home")]
    [InlineData("Set-PsaImplicitTint home PsaBr^Typo end surplus")]
    [InlineData("Set-PsaImplicitTint PsaBr^Typo end @named")]
    [InlineData("'object' | Set-PsaImplicitTint home PsaBr^Typo end")]
    public void UnprovedImplicitMappingsNeverReachLiveLookup(string query)
    {
        var (source, caret) = Unmark(Definition("") + "\n" + query);
        Assert.Empty(EditorDraftCompletion.Complete(source, caret, (_, _) => [],
            _ => throw new InvalidOperationException("The implicit mapping was not proven."), Token));
    }

    [AvaloniaFact]
    public async Task TabAcceptsTheImplicitArrayElementAndKeepsTheQuotesAndNamedSuffix()
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var document = Assert.Single(shell.ViewModel.Documents);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        var (source, caret) = Unmark(Definition("[CmdletBinding(PositionalBinding=$true)]", vector: true) +
            "\nSet-PsaImplicitTint PsaGrey,'PsaBr^Typo' end -Where home -Fast | Out-Null");
        document.Text = source;
        document.CaretOffset = caret;
        Assert.True(view.FocusEditor());
        shell.Window.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, null);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal(["'PsaBronze'", "'PsaBrown'"], view.VisibleCompletionItems);
        Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, "editor-draft-enum-implicit-position.png", shell.ContentRoot)));

        shell.Window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        shell.Window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
        Assert.Equal(source.Replace("PsaBrTypo", "PsaBrown", StringComparison.Ordinal), document.Text);
        Assert.Equal(document.Text.LastIndexOf(" end -Where", StringComparison.Ordinal), editor.CaretOffset);
        Assert.DoesNotContain(shell.ViewModel.SelectedRunspace!.TranscriptBlocks, block => block.HasCommandText);
    }

    private static string Definition(string binding, bool inline = false, bool vector = false)
    {
        var parameters = "[Alias('Where')][string]$Path, [switch]$Fast, [" +
            (vector ? "PsaImplicitDraftTint[]" : "PsaImplicitDraftTint") + "]$Tint, [string]$Suffix";
        const string body = """
            $global:psaImplicitEffects++
            "${Path}:${Fast}:$($Tint -join ','):$Suffix"
            """;
        return Enum + (inline
            ? $"function Set-PsaImplicitTint({parameters}) {{\n{body}\n}}"
            : $"function Set-PsaImplicitTint {{\n{binding}\nparam({parameters})\n{body}\n}}");
    }

    private static string Evidence(string definition) =>
        definition.Replace("PsaImplicitDraftTint", "PsaImplicitBindingEvidence", StringComparison.Ordinal);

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
