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

public sealed class QuotedSplatCompletionTests
{
    private const string Setup = """
        Import-Module Microsoft.PowerShell.Management
        function Invoke-PsaPalette {
            [CmdletBinding()]
            param(
                [Parameter(Mandatory, ParameterSetName='ByPath')][Alias('Folder')][string]$Path,
                [Parameter(Mandatory, ParameterSetName='ByName')][string]$Name,
                [Parameter(ParameterSetName='ByPath')][string]$Color,
                [Parameter(ParameterSetName='ByName')][string]$Collection)
            throw 'The completion must not run this function.'
        }
        Set-Alias psa-palette Invoke-PsaPalette
        """;

    private const string Draft = """
        function Invoke-DraftPalette {
            [CmdletBinding()]
            param(
                [Parameter(Mandatory, ParameterSetName='ByPath')][Alias('Folder')][string]$Path,
                [Parameter(Mandatory, ParameterSetName='ByName')][string]$Name,
                [Parameter(ParameterSetName='ByPath')][string]$Color,
                [Parameter(ParameterSetName='ByName')][string]$Collection)
            $global:psaDraftSplatRan++
            throw 'The completion must not run this function.'
        }
        """;

    [AvaloniaTheory]
    [InlineData("'C^lorTypo' = 'Red'", "editor-quoted-draft-splat.png")]
    [InlineData("C^lorTypo = 'Red'", null)]
    public async Task TypingCompletesAnUnsavedDraftSplatWithoutExecutingOrChangingItsNeighbors(string key, string? screenshot)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var session = Assert.IsType<PowerShellSession>(runspace.Session);
        await ExecuteFixtureAsync(session, "$global:psaDraftSplatRan = 0");
        var (source, caret) = Unmark(Draft + "\n$opts = @{ Folder = '.'; " + key + " }; Invoke-DraftPalette @opts # keep");
        var typed = source.Insert(caret, "o");
        Assert.Empty(NativeRows(session, typed, caret + 1));
        Assert.Empty(await session.CompleteAsync(typed, caret + 1, Token));

        var document = Assert.Single(shell.ViewModel.Documents);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        document.Text = source;
        document.CaretOffset = caret;
        Assert.True(view.FocusEditor());
        shell.Window.KeyTextInput("o");
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal(["Color"], view.VisibleCompletionItems);
        var row = Assert.Single(await session.CompleteEditorAsync(typed, caret + 1, Token));
        Assert.Equal(caret - 1, row.ReplacementIndex);
        Assert.Equal("ColorTypo".Length, row.ReplacementLength);
        Assert.Equal(CompletionKind.ParameterName, row.Kind);
        if (screenshot is not null)
        {
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, screenshot, shell.ContentRoot)));
        }
        AcceptTab(shell);
        Assert.Equal(typed.Replace("ColorTypo", "Color", StringComparison.Ordinal), document.Text);
        Assert.Equal(caret - 1 + "Color".Length, editor.CaretOffset);
        Assert.Equal(0, session.NativeRunspace.SessionStateProxy.GetVariable("psaDraftSplatRan"));
        Assert.Null(session.NativeRunspace.SessionStateProxy.GetVariable("opts"));
        Assert.DoesNotContain(runspace.TranscriptBlocks, block => block.HasCommandText);
    }

    [Fact]
    public async Task NamedBlockDraftSplatUsesVerifiedBeginDeclarationDespiteSourceOrder()
    {
        await using var session = new PowerShellSession("named-block-draft-splat");
        var (source, caret) = Unmark("process { $opts = @{ Name = 'Demo'; Co^llecTypo = 'X' }; Invoke-DraftPalette @opts }\nbegin {\n" + Draft + "\n}");
        Assert.Empty(NativeRows(session, source, caret));
        var row = Assert.Single(await session.CompleteEditorAsync(source, caret, Token));
        Assert.Equal("Collection", row.CompletionText);
        Assert.Equal(caret - 2, row.ReplacementIndex);
        Assert.Equal("CollecTypo".Length, row.ReplacementLength);
    }

    [Fact]
    public async Task LiveAliasWinsOverDraftSplatWithoutImportOrExecution()
    {
        await using var session = new PowerShellSession("alias-draft-splat");
        await ExecuteFixtureAsync(session, "function Invoke-PsaLive { param([string]$Country) }; Set-Alias Invoke-DraftPalette Invoke-PsaLive");
        var (source, caret) = Unmark(Draft + "\n$opts = @{ 'Co^lorTypo' = 'Red' }; Invoke-DraftPalette @opts");
        var native = NativeRows(session, source, caret);
        Assert.Equal(native, await session.CompleteEditorAsync(source, caret, Token));
        Assert.Null(session.NativeRunspace.SessionStateProxy.GetVariable("opts"));
    }

    [Theory]
    [InlineData("if ($flag) { function Invoke-DraftPalette { param($Color) } };", "")]
    [InlineData("function Outer { function Invoke-DraftPalette { param($Color) } };", "")]
    [InlineData("", "; function Invoke-DraftPalette { param($Color) }")]
    [InlineData("function Invoke-DraftPalette { param($Color) }; function Invoke-DraftPalette {};", "")]
    [InlineData("function Invoke-DraftPalette { param($Color) }; Set-Alias Invoke-DraftPalette Write-Output;", "")]
    [InlineData("function Invoke-DraftPalette { param($Color) }; . './potential-shadow.ps1';", "")]
    [InlineData("function Invoke-DraftPalette { param($Color); dynamicparam { throw 'never run' } };", "")]
    [InlineData("function Invoke-DraftPalette { param($Color) };", "; Get-Variable opts | Out-Null; Write-Output @opts")]
    public void UnverifiedDraftBindingsNeverReachLiveDraftLookup(string before, string after)
    {
        var (source, caret) = Unmark(before + " $opts = @{ 'Co^lorTypo' = 'Red' }; Invoke-DraftPalette @opts" + after);
        Assert.Empty(SplatKeyCompletion.CompleteIfMissing(source, caret, [], (_, _) => null, Token,
            _ => throw new InvalidOperationException("An unverified draft must not ask for precedence.")));
    }

    [AvaloniaTheory]
    [InlineData("$opts = @{ 'Filt^erTypo' = '*' }; Get-ChildItem @opts | Out-String", "Filter")]
    [InlineData("$opts = @{ Folder = '.'; \"Co^lorTypo\" }; psa-palette @opts # keep", "Color")]
    [InlineData("$opts = @{ 'Filt^erTypo' = '*' }; Get-ChildItem -LiteralPath . @opts -Recurse:$false # keep", "Filter")]
    [InlineData("$opts = @{ 'Filt^erTypo' = '*' }; Get-ChildItem -LiteralPath 'a','b' @opts", "Filter")]
    [InlineData("$opts = @{ Path = 'from table'; \"Co^lorTypo\" = 'Amber' }; psa-palette @opts -Folder . -Verbose # keep", "Color")]
    [InlineData("$opts = @{ Co^lorTypo = 'Amber' }; psa-palette -Folder . @opts -Debug:$false", "Color")]
    public async Task TabCompletesTheSplatKeyOnBothSurfaces(string marked, string parameter)
    {
        await using var shell = await UiTestHost.LaunchMainWindowAsync();
        var runspace = Assert.Single(shell.ViewModel.Runspaces);
        var session = Assert.IsType<PowerShellSession>(runspace.Session);
        await ExecuteFixtureAsync(session, Setup);
        var (source, caret) = Unmark(marked);

        var start = caret;
        var end = caret;
        while (char.IsLetter(source[start - 1])) start--;
        while (char.IsLetter(source[end])) end++;
        Assert.Empty(NativeRows(session, source, caret));
        var candidate = Assert.Single(await session.CompleteAsync(source, caret, Token));
        Assert.Equal(CompletionKind.ParameterName, candidate.Kind);
        Assert.Equal(parameter, candidate.CompletionText);
        Assert.Equal(start, candidate.ReplacementIndex);
        Assert.Equal(end - start, candidate.ReplacementLength);
        Assert.Equal(candidate, Assert.Single(await session.CompleteEditorAsync(source, caret, Token)));
        var expected = source[..start] + parameter + source[end..];
        var expectedCaret = start + parameter.Length;

        var doc = Assert.Single(shell.ViewModel.Documents);
        var view = UiTestHost.FindRequiredDescendant<DocumentEditorView>(shell.Window);
        var editor = UiTestHost.FindRequiredDescendant<TextEditor>(view);
        doc.Text = source;
        doc.CaretOffset = caret;
        Assert.True(view.FocusEditor());
        RequestCompletion(shell);
        await UiTestHost.WaitForAsync(() => view.IsCompletionWindowOpen);
        Assert.Equal([parameter], view.VisibleCompletionItems);
        if (parameter == "Color" && source.Contains('"'))
        {
            var screenshot = source.Contains("-Folder", StringComparison.Ordinal) ? "editor-mixed-splat-key.png" : "editor-quoted-splat-key.png";
            Assert.True(File.Exists(await UiTestHost.CaptureAsync(shell.Window, screenshot, shell.ContentRoot)));
        }
        AcceptTab(shell);
        Assert.Equal(expected, doc.Text);
        Assert.Equal(expectedCaret, editor.CaretOffset);
        Assert.False(view.IsCompletionWindowOpen);

        var workspace = shell.Window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")!;
        var command = workspace.FindControl<TextBox>("CommandBox")!;
        var popup = workspace.FindControl<Popup>("CommandSuggestionPopup")!;
        Assert.True(command.Focus());
        command.Text = source;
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

    [Theory]
    [InlineData("$opts = @{ 'Co^lorTypo' = 'Amber' }; Invoke-DraftPalette -Folder '.' @opts -Verbose", "Color")]
    [InlineData("$opts = @{ Co^llecTypo = 'Amber' }; Invoke-DraftPalette @opts -Name:'station' -ea Stop", "Collection")]
    [InlineData("$opts = @{ Folder = 'table'; 'Co^lorTypo' = 'Amber' }; Invoke-DraftPalette -Path '.' @opts", "Color")]
    public async Task ExplicitNamedArgumentsNarrowDraftSplatWithoutLoadingIt(string marked, string expected)
    {
        await using var session = new PowerShellSession("mixed-draft-splat");
        var (source, caret) = Unmark(Draft + "\n" + marked);
        Assert.Empty(NativeRows(session, source, caret));
        var item = Assert.Single(await session.CompleteEditorAsync(source, caret, Token));
        Assert.Equal(expected, item.CompletionText);
        Assert.Equal(caret - 2, item.ReplacementIndex);
        Assert.Empty(await session.CompleteAsync(source, caret, Token));
        Assert.Null(session.NativeRunspace.SessionStateProxy.GetVariable("opts"));
    }

    [Theory]
    [InlineData("@opts 'positional'")]
    [InlineData("@opts -Co 'abbreviation'")]
    [InlineData("@opts -Path . -Folder .")]
    [InlineData("@opts -Path . -Name station")]
    [InlineData("@opts -Path . -Verbose $false")]
    [InlineData("-Path @opts '.'")]
    [InlineData("@opts @other -Path .")]
    [InlineData("@opts -Path $(throw 'not a literal')")]
    [InlineData("@opts -Path . -- stop")]
    public async Task UnsafeOrAmbiguousMixedCallsDoNotAddRows(string arguments)
    {
        await using var session = new PowerShellSession("mixed-splat-guard");
        await ExecuteFixtureAsync(session, Setup);
        var (source, caret) = Unmark("$opts = @{ 'Co^lorTypo' = 'Amber' }; psa-palette " + arguments);
        var native = NativeRows(session, source, caret);
        Assert.Equal(native, await session.CompleteAsync(source, caret, Token));
        Assert.Equal(native, await session.CompleteEditorAsync(source, caret, Token));
    }

    [Theory]
    [InlineData("Set-Alias psa-palette Write-Output;")]
    [InlineData(". './potential-shadow.ps1';")]
    public void MixedLoadedSplatDoesNotResolveThroughEarlierBindingChanges(string preamble)
    {
        var (source, caret) = Unmark(preamble + " $opts = @{ 'Co^lorTypo' = 'Amber' }; psa-palette @opts -Path .");
        Assert.Empty(SplatKeyCompletion.CompleteIfMissing(source, caret, [],
            (_, _) => throw new InvalidOperationException("The binding guard must run before loaded lookup."), Token));
    }

    [Fact]
    public async Task MixedSplatDoesNotSuggestAKeyThatAnExplicitArgumentAlreadySupplies()
    {
        await using var session = new PowerShellSession("mixed-splat-used");
        await ExecuteFixtureAsync(session, Setup);
        var (source, caret) = Unmark("$opts = @{ 'Co^lorTypo' = 'Amber' }; psa-palette @opts -Path . -Color Blue");
        Assert.Empty(NativeRows(session, source, caret));
        Assert.Empty(await session.CompleteEditorAsync(source, caret, Token));
    }

    [Fact]
    public async Task CompletesQuotedKeyWhereSdkOnlyUnderstandsBareKeys()
    {
        await using var session = new PowerShellSession("quoted-splat");
        await ExecuteFixtureAsync(session, Setup);
        // Use the session gate before invoking the raw comparison on its runspace.
        const string parameter = "psa-palette -Co";
        Assert.Contains(await session.CompleteAsync(parameter, parameter.Length, Token),
            row => row is { CompletionText: "-Color", Kind: CompletionKind.ParameterName });
        var (bare, bareCaret) = Unmark("$opts = @{ Path = '.'; Co^ = 'Red' }; psa-palette @opts");
        var native = NativeRows(session, bare, bareCaret);
        Assert.Contains(native, row => row is { CompletionText: "Color", Kind: CompletionKind.ParameterName });
        Assert.Equal(native, await session.CompleteAsync(bare, bareCaret, Token));

        var (source, caret) = Unmark("$opts = @{ Folder = '.'; \"Co^lorTypo\" = 'Red' }; psa-palette @opts");
        Assert.Empty(NativeRows(session, source, caret));
        Assert.Equal("Color", Assert.Single(await session.CompleteAsync(source, caret, Token)).CompletionText);

        var (incomplete, incompleteCaret) =
            Unmark("function Use-PsaPalette { $opts = @{ Folder = '.'; 'Co^lorTypo' = }; & 'psa-palette' @opts }");
        Assert.Equal("Color",
            Assert.Single(await session.CompleteEditorAsync(incomplete, incompleteCaret, Token)).CompletionText);
    }

    [Fact]
    public async Task DoesNotUseShadowedDraftsOrInvokeDynamicMetadataBeyondTheNativeRequest()
    {
        await using var session = new PowerShellSession("quoted-splat-guard");
        await ExecuteFixtureAsync(session, Setup + "\n" + """
            Set-Alias psa-palette-chain psa-palette
            $global:psaSplatDynamicReads = 0
            function Invoke-PsaDynamicSplat {
                param([string]$LiteralName)
                dynamicparam { $global:psaSplatDynamicReads++; throw 'do not run dynamic metadata' }
            }
            """);
        const string barrier = "psa-palette -Co";
        Assert.NotEmpty(await session.CompleteAsync(barrier, barrier.Length, Token));
        var (shadowed, shadowedCaret) = Unmark(
            "function psa-palette {}; $opts = @{ 'Col^orTypo' = 'Red' }; psa-palette-chain @opts");
        Assert.Empty(NativeRows(session, shadowed, shadowedCaret));
        Assert.Empty(await session.CompleteEditorAsync(shadowed, shadowedCaret, Token));

        var (dynamic, dynamicCaret) = Unmark("$opts = @{ 'Lit^eralNameTypo' = 'x' }; Invoke-PsaDynamicSplat @opts");
        int DynamicReads() => Assert.IsType<int>(session.NativeRunspace.SessionStateProxy.GetVariable("psaSplatDynamicReads"));
        var before = DynamicReads();
        var native = NativeRows(session, dynamic, dynamicCaret);
        var nativeReads = DynamicReads() - before;
        before = DynamicReads();
        Assert.Equal(native, await session.CompleteAsync(dynamic, dynamicCaret, Token));
        Assert.Equal(nativeReads, DynamicReads() - before);
    }

    [Theory]
    [InlineData("$opts = @{ 'Col^or' = 'Red' }; & $cmd @opts")]
    [InlineData("$opts = @{ 'Col^or' = 'Red' }; Write-Output 1; psa-palette @opts")]
    [InlineData("$opts = @{ 'Col^or' = 'Red' }; psa-palette @opts; Write-Output @opts")]
    [InlineData("$opts = @{ 'Col^or' = $(throw 'never run') }; psa-palette @opts")]
    [InlineData("$opts = @{ 'Col^or'; Path = '.' }; psa-palette @opts")]
    [InlineData("$opts = @{ 'Col^or' = 'Red' }; if ($true) { psa-palette @opts }")]
    [InlineData("using module './missing.psm1'\n$opts = @{ 'Col^or' = 'Red' }; psa-palette @opts")]
    [InlineData("#requires -Modules Missing\n$opts = @{ 'Col^or' = 'Red' }; psa-palette @opts")]
    [InlineData("[System.Int32, PsaAbsentAssembly]\n$opts = @{ 'Col^or' = 'Red' }; psa-palette @opts")]
    public void UnverifiedOrUnsafeSourcesNeverReachLoadedLookup(string marked)
    {
        var (source, caret) = Unmark(marked);
        Assert.Empty(SplatKeyCompletion.CompleteIfMissing(source, caret, [],
            (_, _) => throw new InvalidOperationException("The splat shape was not verified."), Token));
    }

    private static (string Text, int Caret) Unmark(string marked)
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
