using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class DotSourcedCompletionTests
{
    private const string Import = ". \"$PSScriptRoot/Helpers.ps1\"\n";
    private const string BracedImport = ". \"${PSScriptRoot}/Helpers.ps1\"\n";
    private const string Definition = "function Get-WorkspaceWidget { param([string]$Name, [string]$Note) }";
    private const string LiteralModes = "function Get-WorkspaceWidget { param([Alias('State')][ValidateSet('Relay Lab','Relay Ready','Rack')][string]$Mode) }";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(Import + "Get-WorkspaceW^Typo -Name demo # keep", "Get-WorkspaceWTypo", "Get-WorkspaceWidget", CompletionKind.Command)]
    [InlineData(BracedImport + "Get-WorkspaceWidget -Na^Typo demo # keep", "-NaTypo", "-Name", CompletionKind.ParameterName)]
    [InlineData(Import + "Get-WorkspaceWidget -Name used -N^", "-N", "-Note", CompletionKind.ParameterName)]
    [InlineData(Import + "$items = @(Get-WorkspaceWidget -Na^Typo demo)", "-NaTypo", "-Name", CompletionKind.ParameterName)]
    [InlineData(Import + "$items = Get-WorkspaceW^Typo -Name demo", "Get-WorkspaceWTypo", "Get-WorkspaceWidget", CompletionKind.Command)]
    [InlineData("function Invoke-Inventory {\n" + Import + "Get-WorkspaceW^Typo -Name demo # keep\n}", "Get-WorkspaceWTypo", "Get-WorkspaceWidget", CompletionKind.Command)]
    [InlineData("function Invoke-Inventory {\n  param([string]$Group = 'default')\n" + BracedImport + "Get-WorkspaceWidget -Na^Typo demo # keep\n}", "-NaTypo", "-Name", CompletionKind.ParameterName)]
    public async Task OpenSnapshotSuppliesNamesAndParametersAtTheWholeCallerTokenSpan(
        string marked, string replaced, string expected, CompletionKind kind)
    {
        using var files = new DotSourcedDefinitionFiles();
        await using var session = new PowerShellSession("dot-sourced-completion");
        var request = Request(files, marked, Definition + "\nfunction Get-WorkspaceOther { throw 'Cannot execute' }");
        var baseline = await BaselineAsync(session, request);
        var editor = await session.CompleteEditorAsync(request, Token);
        Assert.Equal(baseline, editor.Take(baseline.Count));
        var item = Assert.Single(editor.Skip(baseline.Count));
        Assert.Equal(expected, item.CompletionText);
        Assert.Equal(kind, item.Kind);
        Assert.Equal(request.Caller.Text.LastIndexOf(replaced, StringComparison.Ordinal), item.ReplacementIndex);
        Assert.Equal(replaced.Length, item.ReplacementLength);
        Assert.Contains("Helpers.ps1", item.ToolTip);

        var commandBar = await session.CompleteAsync(request.Caller.Text, request.CaretOffset, Token);
        Assert.DoesNotContain(commandBar, entry => entry.CompletionText == expected);
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(
            "Get-WorkspaceWidget", CommandTypes.Function, nameIsPattern: false));
        Assert.False(File.Exists(files.ExecutedMarker));
    }

    [Fact]
    public async Task CompletesLiteralValidateSetValuesFromTheVerifiedHelperWithoutRunningIt()
    {
        using var files = new DotSourcedDefinitionFiles();
        await using var session = new PowerShellSession("dot-sourced-literal-values");
        foreach (var (syntax, token, insertion) in new[]
        {
            ("Get-WorkspaceWidget -Mode Re^Typo # keep", "ReTypo", "'Relay Lab'"),
            ("Get-WorkspaceWidget -State 'Relay^Typo' # keep", "'RelayTypo'", "'Relay Lab'"),
            ("Get-WorkspaceWidget -Mode:\"Relay^Typo\" # keep", "\"RelayTypo\"", "\"Relay Lab\""),
            ("$items = (Get-WorkspaceWidget -Mode Re^Typo) # keep", "ReTypo", "'Relay Lab'"),
            ("Get-WorkspaceWidget Relay^Typo # keep", "RelayTypo", "'Relay Lab'")
        })
        {
            var request = Request(files, "function Invoke-Inventory {\n" + Import + syntax + "\n}", LiteralModes);
            var baseline = await BaselineAsync(session, request);
            var items = await session.CompleteEditorAsync(request, Token);
            Assert.Equal(baseline, items.Take(baseline.Count));
            var values = items.Skip(baseline.Count).ToArray();
            Assert.Equal(["Relay Lab", "Relay Ready"], values.Select(item => item.ListItemText));
            Assert.Equal(insertion, values[0].CompletionText);
            Assert.All(values, item =>
            {
                Assert.Equal(CompletionKind.ParameterValue, item.Kind);
                Assert.Equal(request.Caller.Text.LastIndexOf(token, StringComparison.Ordinal), item.ReplacementIndex);
                Assert.Equal(token.Length, item.ReplacementLength);
                Assert.Contains("Helpers.ps1", item.ToolTip);
            });
        }
        Assert.False(File.Exists(files.ExecutedMarker));
        Assert.Empty(session.NativeRunspace.SessionStateProxy.InvokeCommand.GetCommands(
            "Get-WorkspaceWidget", CommandTypes.Function, nameIsPattern: false));
    }

    [Fact]
    public async Task CompletesAnEmptyNamedValueAndStillShowsTheValidatedParameterName()
    {
        using var files = new DotSourcedDefinitionFiles();
        await using var session = new PowerShellSession("dot-sourced-empty-values");
        var empty = Request(files, Import + "Get-WorkspaceWidget -Mode ^ # keep", LiteralModes);
        var baseline = await BaselineAsync(session, empty);
        var completed = await session.CompleteEditorAsync(empty, Token);
        Assert.Equal(baseline, completed.Take(baseline.Count));
        var values = completed.Skip(baseline.Count).ToArray();
        Assert.Equal(["Rack", "Relay Lab", "Relay Ready"], values.Select(item => item.ListItemText));
        Assert.All(values, item => Assert.Equal((empty.CaretOffset, 0), (item.ReplacementIndex, item.ReplacementLength)));

        var name = Request(files, Import + "Get-WorkspaceWidget -Mo^Typo", LiteralModes);
        Assert.Contains(await session.CompleteEditorAsync(name, Token), item =>
            item.Kind == CompletionKind.ParameterName && item.CompletionText == "-Mode");
    }

    [Theory]
    [InlineData("Get-WorkspaceWidget -Mode ^Rack # occupied", LiteralModes)]
    [InlineData("Get-WorkspaceWidget -Mo Ra^Typo", LiteralModes)]
    [InlineData("Get-WorkspaceWidget @arguments -Mode Ra^Typo", LiteralModes)]
    [InlineData("Get-WorkspaceWidget -Mode a -State Ra^Typo", LiteralModes)]
    [InlineData("Get-WorkspaceWidget -Mode Ra^Typo", "function Get-WorkspaceWidget { param([ValidateSet([PsaValueGenerator])]$Mode) }")]
    [InlineData("Get-WorkspaceWidget -Mode Ra^Typo", "function Get-WorkspaceWidget { param([ValidateSet('Rack', IgnoreCase=$false)]$Mode) }")]
    public async Task LiteralValuesNeverGuessBindingsOrDynamicAttributes(string call, string definition)
    {
        using var files = new DotSourcedDefinitionFiles();
        await using var session = new PowerShellSession("dot-sourced-literal-values-guards");
        var request = Request(files, Import + call, definition);
        Assert.Equal(await BaselineAsync(session, request), await session.CompleteEditorAsync(request, Token));
    }

    [Fact]
    public async Task NativeValuesRemainAuthoritativeEvenWithAHelperValidateSet()
    {
        using var files = new DotSourcedDefinitionFiles();
        await using var session = new PowerShellSession("dot-sourced-live-value-precedence");
        await RunAsync(session, "function Get-WorkspaceWidget { param([ValidateSet('Relay Live')]$Mode) }");
        var request = Request(files, Import + "Get-WorkspaceWidget -Mode Rel^", LiteralModes);
        var baseline = await BaselineAsync(session, request);
        Assert.Contains(baseline, item => item.ListItemText == "Relay Live");
        Assert.Equal(baseline, await session.CompleteEditorAsync(request, Token));
    }

    [Fact]
    public async Task QuotesSpecialHelperValuesAndPreservesSignificantWhitespace()
    {
        const string literals = """
            function Get-WorkspaceWidget { param([ValidateSet('T $1','T ''quote''','T `tick','prod','prod ')][string]$Mode) }
            """;
        using var files = new DotSourcedDefinitionFiles();
        await using var session = new PowerShellSession("dot-sourced-special-values");
        var single = Request(files, Import + "Get-WorkspaceWidget -Mode 'T^old'", literals);
        var doubleQuoted = Request(files, Import + "Get-WorkspaceWidget -Mode \"T^old\"", literals);
        var edges = Request(files, Import + "Get-WorkspaceWidget -Mode pro^", literals);
        Assert.Equal(["'T $1'", "'T ''quote'''", "'T `tick'"], await Values(single));
        Assert.Equal(["\"T `$1\"", "\"T 'quote'\"", "\"T ``tick\""], await Values(doubleQuoted));
        Assert.Equal(["prod", "'prod '"], await Values(edges));

        async Task<string[]> Values(WorkspaceCompletionRequest request) => (await session.CompleteEditorAsync(request, Token))
            .Where(item => item.Kind == CompletionKind.ParameterValue).Select(item => item.CompletionText).ToArray();
    }

    [Fact]
    public async Task PowerShellResolvesTheFunctionScriptsOwnHelperFromAnUnrelatedCaller()
    {
        using var files = new DotSourcedDefinitionFiles();
        await File.WriteAllTextAsync(files.Helper, "function Get-WorkspaceWidget { param([string]$Name) $Name }", Token);
        await File.WriteAllTextAsync(files.Main,
            "function Invoke-Outer {\nfunction Invoke-Inventory {\n" + Import +
            "Get-WorkspaceWidget -Name 'correct helper'\n}\nInvoke-Inventory\n}", Token);
        var invoker = Path.Combine(files.Root, "Invoker.ps1");
        var main = files.Main.Replace("'", "''", StringComparison.Ordinal);
        await File.WriteAllTextAsync(invoker,
            $". '{main}'\nif ((Invoke-Outer) -cne 'correct helper') {{ throw 'Incorrect helper root' }}", Token);
        var unrelated = files.Root.Replace("'", "''", StringComparison.Ordinal);
        var invocation = invoker.Replace("'", "''", StringComparison.Ordinal);
        await using var session = new PowerShellSession("dot-sourced-function-root");
        await RunAsync(session, $"Set-Location -LiteralPath '{unrelated}'; & '{invocation}'");
    }

    [Fact]
    public async Task NativeThenCurrentDraftThenSiblingOrderAndBothPrecedenceRulesArePreserved()
    {
        using var files = new DotSourcedDefinitionFiles();
        await using var session = new PowerShellSession("dot-sourced-precedence");
        await RunAsync(session, """
            function Get-WorkspaceLive { param($LiveName) }
            Set-Alias Get-WorkspaceAlias Get-WorkspaceLive
            Set-Alias Get-WorkspaceBroken PsaMissingAliasTarget
            """);
        const string declarations = """
            function Get-WorkspaceZulu {}
            function Get-WorkspaceAlpha {}
            function Get-WorkspaceLive { param($SiblingOnly) }
            function Get-WorkspaceLocal { param($SiblingOnly) }
            function Get-WorkspaceAlias { param($SiblingOnly) }
            function Get-WorkspaceBroken { param($SiblingOnly) }
            """;
        const string local = "function Get-WorkspaceLocal { param($LocalOnly) }\n";
        var request = Request(files, Import + local + "Get-Workspace^", declarations);
        var baseline = await BaselineAsync(session, request);
        Assert.Contains(baseline, item => item.CompletionText == "Get-WorkspaceLive");
        Assert.Contains(baseline, item => item.CompletionText == "Get-WorkspaceLocal");
        var completed = await session.CompleteEditorAsync(request, Token);
        Assert.Equal(baseline, completed.Take(baseline.Count));
        Assert.Equal(["Get-WorkspaceZulu", "Get-WorkspaceAlpha"], completed.Skip(baseline.Count).Select(item => item.CompletionText));

        foreach (var caller in new[] { Import + local + "Get-WorkspaceLocal -Sib^",
            Import + "Get-WorkspaceLive -Sib^", Import + "Get-WorkspaceAlias -Sib^", Import + "Get-WorkspaceBroken -Sib^" })
        {
            var shadow = Request(files, caller, declarations);
            Assert.Equal(await BaselineAsync(session, shadow), await session.CompleteEditorAsync(shadow, Token));
        }

        var localParameter = Request(files, Import + local + "Get-WorkspaceLocal -Lo^", declarations);
        var localItems = await session.CompleteEditorAsync(localParameter, Token);
        Assert.Equal("-LocalOnly", Assert.Single(localItems).CompletionText);
    }

    [Theory]
    [InlineData("& \"$PSScriptRoot/Helpers.ps1\"\nGet-WorkspaceW^")]
    [InlineData(". './Helpers.ps1'\nGet-WorkspaceW^")]
    [InlineData(". \"$PSScriptRoot/../Helpers.ps1\"\nGet-WorkspaceW^")]
    [InlineData(". \"$PSScriptRoot/sub/Helpers.ps1\"\nGet-WorkspaceW^")]
    [InlineData(". \"$(Get-Location)/Helpers.ps1\"\nGet-WorkspaceW^")]
    [InlineData("if ($true) { " + Import + "}\nGet-WorkspaceW^")]
    [InlineData(Import + "if ($true) { Get-WorkspaceW^ }")]
    [InlineData(Import + "Set-Alias other Get-Item\nGet-WorkspaceW^")]
    [InlineData("Get-WorkspaceW^\n" + Import)]
    [InlineData(Import + "Write-Output Get-WorkspaceW^")]
    [InlineData(Import + "Get-WorkspaceWid -Na^")]
    [InlineData(Import + "Get-WorkspaceWidget @splat -Na^")]
    [InlineData(Import + "Get-WorkspaceWidget -Name:^value")]
    [InlineData(Import + "Get-WorkspaceWidget -Name va^")]
    [InlineData(Import + "function Invoke-Inventory { Get-WorkspaceW^ }")]
    [InlineData("function Invoke-Inventory {\nparam($PSScriptRoot)\n" + Import + "Get-WorkspaceW^\n}")]
    [InlineData("function Invoke-Inventory {\nparam($Input = $(Get-Location))\n" + Import + "Get-WorkspaceW^\n}")]
    [InlineData("function Invoke-Inventory {\nprocess {\n" + Import + "Get-WorkspaceW^\n}\n}")]
    [InlineData("function Invoke-Inventory {\n" + Import + "Set-Alias other Get-Item\nGet-WorkspaceW^\n}")]
    [InlineData("function Invoke-Inventory {\n" + Import + "function Get-WorkspaceWidget { param($Own) }\nGet-WorkspaceWidget -Na^\n}")]
    public async Task UnsupportedCallerFormsLeaveNativeCompletionUntouched(string marked)
    {
        using var files = new DotSourcedDefinitionFiles();
        await using var session = new PowerShellSession("dot-sourced-boundaries");
        var request = Request(files, marked, Definition);
        Assert.Equal(await BaselineAsync(session, request), await session.CompleteEditorAsync(request, Token));
    }

    [Fact]
    public async Task ClosedUnrelatedAndOutsideSnapshotsNeverContribute()
    {
        using var files = new DotSourcedDefinitionFiles();
        await using var session = new PowerShellSession("dot-sourced-snapshots");
        var request = Request(files, Import + "Get-WorkspaceW^", Definition);
        var native = await BaselineAsync(session, request);
        var sibling = request.OpenScripts[0];
        Assert.Equal(native, await session.CompleteEditorAsync(request with { OpenScripts = [] }, Token));
        Assert.Equal(native, await session.CompleteEditorAsync(request with
        {
            OpenScripts = [sibling with { SourcePath = Path.Combine(files.Workspace, "Unrelated.ps1") }]
        }, Token));
        Assert.Equal(native, await session.CompleteEditorAsync(request with
        {
            OpenScripts = [sibling with { SourcePath = Path.Combine(files.Root, "Helpers.ps1") }]
        }, Token));
        Assert.Equal(native, await session.CompleteEditorAsync(request with { OpenScripts = [sibling, sibling] }, Token));

        var savedOnly = Request(files, Import + "Get-Disk^", Definition);
        Assert.DoesNotContain(await session.CompleteEditorAsync(savedOnly, Token), item => item.CompletionText == "Get-DiskOnly");
        Assert.False(File.Exists(files.ExecutedMarker));
    }

    [Theory]
    [InlineData(Import + "Get-WorkspaceW^", Definition + "\nfunction GET-WORKSPACEWIDGET {}")]
    [InlineData(Import + "Get-WorkspaceW^", "if ($true) { " + Definition + " }")]
    [InlineData(Import + "Get-WorkspaceW^", Definition + "\nreturn")]
    [InlineData(Import + "Get-WorkspaceWidget -Na^", "function Get-WorkspaceWidget { param([ValidateScript({ throw 'no eval' })]$Name) }")]
    [InlineData(Import + "Get-WorkspaceWidget -Na^", "function Get-WorkspaceWidget { param($Name) dynamicparam { throw 'no eval' } }")]
    public async Task AmbiguousOrUnsupportedSiblingMetadataDoesNotReplaceNativeRows(string marked, string sibling)
    {
        using var files = new DotSourcedDefinitionFiles();
        await using var session = new PowerShellSession("dot-sourced-sibling-guard");
        var request = Request(files, marked, sibling);
        Assert.Equal(await BaselineAsync(session, request), await session.CompleteEditorAsync(request, Token));
    }

    [Fact]
    public async Task SiblingDiscoveryDirectiveCannotLoadAModule()
    {
        using var files = new DotSourcedDefinitionFiles();
        var module = Path.Combine(files.Root, "CompletionDiscovery.psm1");
        File.WriteAllText(module, $"[IO.File]::WriteAllText('{files.ExecutedMarker.Replace("'", "''")}', 'loaded')");
        var request = Request(files, Import + "Get-WorkspaceW^",
            $"using <# separator #> module '{module.Replace("'", "''")}'\n" + Definition);
        await using var session = new PowerShellSession("dot-sourced-no-discovery");
        Assert.Equal(await BaselineAsync(session, request), await session.CompleteEditorAsync(request, Token));
        Assert.False(File.Exists(files.ExecutedMarker));
    }

    [Fact]
    public async Task ExactShadowLookupRunsNoneOfTheCommandLookupHooks()
    {
        using var files = new DotSourcedDefinitionFiles();
        await using var session = new PowerShellSession("dot-sourced-hooks");
        await RunAsync(session, "Set-Alias Get-WorkspaceLive PsaMissingAliasTarget");
        var commands = session.NativeRunspace.SessionStateProxy.InvokeCommand;
        var calls = 0;
        EventHandler<CommandLookupEventArgs> hook = (_, _) => Interlocked.Increment(ref calls);
        commands.PreCommandLookupAction = hook;
        commands.PostCommandLookupAction = hook;
        commands.CommandNotFoundAction = hook;
        var request = Request(files, Import + "Get-Workspace^", Definition + "\nfunction Get-WorkspaceLive {}");

        // Isolate the new lookup from arbitrary hooks on the existing native SDK path.
        var items = DotSourcedCompletion.Append(request, [],
            name => PowerShellSession.HasEditorCompletionCommand(commands, name), Token);
        Assert.Equal("Get-WorkspaceWidget", Assert.Single(items).CompletionText);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void AugmentationDoesNotInheritParserCallbacksOrChangeAnIncompatibleSpan()
    {
        using var files = new DotSourcedDefinitionFiles();
        const string keywordName = "PsaSiblingCompletionKeyword";
        const string helper = "function Get-WorkspaceWidget { " + keywordName + " {} }";
        var callbacks = 0;
        var keyword = new DynamicKeyword
        {
            Keyword = keywordName, ResourceName = keywordName, ImplementingModule = keywordName,
            BodyMode = DynamicKeywordBodyMode.ScriptBlock, NameMode = DynamicKeywordNameMode.NoName,
            PreParse = _ => { callbacks++; return []; }
        };
        DynamicKeyword.Push();
        try
        {
            DynamicKeyword.AddKeyword(keyword);
            Parser.ParseInput(helper, out _, out _);
            Assert.True(callbacks > 0);
            callbacks = 0;
            var request = Request(files, Import + "Get-WorkspaceW^ $(" + keywordName + " {})", helper);
            Assert.Equal("Get-WorkspaceWidget",
                Assert.Single(DotSourcedCompletion.Append(request, [], _ => false, Token)).CompletionText);
            Assert.Equal(0, callbacks);
            Assert.Same(keyword, DynamicKeyword.GetKeyword(keywordName));

            CompletionItem[] native = [new("native", "native", "native", request.CaretOffset, 0)];
            Assert.Same(native, DotSourcedCompletion.Append(request, native, _ => throw new InvalidOperationException(), Token));
        }
        finally
        {
            DynamicKeyword.Pop();
        }
    }

    [Fact]
    public async Task NativeArgumentCompleterStillSeesOnlyCallerAndRunsOncePerRequest()
    {
        using var files = new DotSourcedDefinitionFiles();
        await using var session = new PowerShellSession("dot-sourced-native");
        await RunAsync(session, """
            $global:PsaDotSourcedCompletionCalls = 0
            function Get-WorkspaceLive { param($Name) }
            Register-ArgumentCompleter -CommandName Get-WorkspaceLive -ParameterName Name -ScriptBlock {
                param($commandName, $parameterName, $wordToComplete, $commandAst)
                ++$global:PsaDotSourcedCompletionCalls
                $source = $commandAst.Extent.StartScriptPosition.GetFullScript()
                if ($source -notmatch 'PSScriptRoot' -or $source -match 'Get-WorkspaceWidget') { return }
                foreach ($value in 'Zulu', 'Alpha') {
                    [System.Management.Automation.CompletionResult]::new($value, $value, 'ParameterValue', "Choice: $value")
                }
            }
            """);
        var request = Request(files, Import + "Get-WorkspaceLive -Name ^", Definition);
        var native = await BaselineAsync(session, request);
        Assert.Equal(["Zulu", "Alpha"], native.Select(item => item.CompletionText));
        Assert.Equal(native, await session.CompleteEditorAsync(request, Token));
        await RunAsync(session, "if ($global:PsaDotSourcedCompletionCalls -ne 2) { throw 'Unexpected completer call count' }");
    }

    private static WorkspaceCompletionRequest Request(DotSourcedDefinitionFiles files, string marked, string helper)
    {
        var caret = marked.IndexOf('^');
        return new(files.Workspace, new(files.Main, marked.Remove(caret, 1), 3), caret, [new(files.Helper, helper, 7)]);
    }

    private static Task<IReadOnlyList<CompletionItem>> BaselineAsync(PowerShellSession session, WorkspaceCompletionRequest request) =>
        session.CompleteEditorAsync(request.Caller.Text, request.CaretOffset, Token);

    private static async Task RunAsync(PowerShellSession session, string source)
    {
        var events = await session.ExecuteAsync(new ExecutionRequest(source), Token);
        await foreach (var item in events.ReadAllAsync(Token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
        }
    }
}
