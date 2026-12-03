using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorDraftCompletionTests
{
    private const string Definition = "function Get-PsaDraftWidget { param([string]$Destination, [string]$Detail) }\r\n";

    [Theory]
    [InlineData("# function mention only")]
    [InlineData("<#\nfunction in a block comment\n#>")]
    [InlineData("'function isn''t a declaration'")]
    [InlineData("$label = \"function in ordinary quoted text\"")]
    public async Task InertDeclarationWordsPreserveNativeGenericMemberResults(string preface)
    {
        await using var session = new PowerShellSession("editor-native-generic");
        const string query = "[System.ValueTuple[int,int]]::new(1,2).Ite";
        var text = preface + "\r\n" + query;
        var native = await session.CompleteAsync(text + " | Out-Null", text.Length, Token);

        Assert.Equal(["Item1", "Item2"], native.Select(item => item.CompletionText));
        Assert.All(native, item =>
        {
            Assert.Equal(text.Length - 3, item.ReplacementIndex);
            Assert.Equal(3, item.ReplacementLength);
        });
        Assert.Equal(native, await EditorAsync(session, text + "^ | Out-Null"));
    }

    [Theory]
    [InlineData("Get-PsaDr^", "Get-PsaDraftWidget")]
    [InlineData("Get-PsaDraftWidget -Des^", "-Destination")]
    public async Task ARealDraftCanContainAPlainGenericType(string query, string expected)
    {
        await using var session = new PowerShellSession("editor-draft-generic");
        const string source = """
            function Get-PsaDraftWidget {
                param([string]$Destination)
                [System.ValueTuple[int, System.Int32]]::new(1, 2)
            }
            """;

        var item = Assert.Single(await EditorAsync(session, source + "\n" + query));
        Assert.Equal(expected, item.CompletionText);
        Assert.Contains("draft function", item.ToolTip, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Get-PsaDr^Typo | Out-Null", "Get-PsaDrTypo", CompletionKind.Command, "Get-PsaDraftWidget")]
    [InlineData("'unused' | Get-PsaD^ | Out-Null", "Get-PsaD", CompletionKind.Command, "Get-PsaDraftWidget")]
    [InlineData("Get-PsaDraftWidget -Des^Typo | Out-Null", "-DesTypo", CompletionKind.ParameterName, "-Destination")]
    [InlineData("get-psadraftwidget -Detail old -dE^ | Out-Null", "-dE", CompletionKind.ParameterName, "-Destination")]
    public async Task AddsDraftCandidatesWithTheWholeTokenSpan(string invocation, string replaced, CompletionKind kind, string expected)
    {
        await using var session = new PowerShellSession("editor-draft-spans");
        var matches = await EditorAsync(session, Definition + invocation);
        var item = Assert.Single(matches, item => item.Kind == kind);
        Assert.Equal(expected, item.CompletionText);
        Assert.Contains("draft function", item.ToolTip, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Definition.Length + invocation.Replace("^", "").LastIndexOf(replaced, StringComparison.Ordinal),
            item.ReplacementIndex);
        Assert.Equal(replaced.Length, item.ReplacementLength);
    }

    [Theory]
    [InlineData("$value = Get-PsaDraftWidget; $value.^")]
    [InlineData("$value = Get-PsaDraftWidget; $value.Ext^")]
    [InlineData("Get-PsaDraftWidget | Select-Object -Property ^")]
    [InlineData("Get-PsaDraftWidget | Select-Object -Property Ext*,^")]
    [InlineData("Get-PsaDraftWidget | Select-Object -Property Ext^")]
    public async Task PreservesSdkPropertyInferenceOutsideDraftNameOrParameterCompletion(string invocation)
    {
        await using var session = new PowerShellSession("editor-draft-member-inference");
        const string definition = "function Get-PsaDraftWidget { [OutputType([System.IO.FileInfo])] param() }\n";
        var caret = definition.Length + invocation.IndexOf('^');
        var native = await session.CompleteAsync(definition + invocation.Replace("^", ""), caret, Token);
        Assert.Contains(native, item => item.CompletionText == "Extension");
        Assert.Equal(native, await EditorAsync(session, definition + invocation));
    }

    [Theory]
    [InlineData("Get-PsaDraftWidget ^")]
    [InlineData("Get-PsaDraftWidget -Mode ^")]
    public async Task PreservesImplicitAndNamedNativeValuesInDraftInvocations(string invocation)
    {
        await using var session = new PowerShellSession("editor-draft-value-inference");
        const string definition = "function Get-PsaDraftWidget { param([ValidateSet('Zulu','Alpha')]$Mode) }\n";
        var caret = definition.Length + invocation.IndexOf('^');
        var native = await session.CompleteAsync(definition + invocation.Replace("^", ""), caret, Token);
        Assert.Equal(["Alpha", "Zulu"], native.Select(item => item.CompletionText));
        Assert.Equal(native, await EditorAsync(session, definition + invocation));
    }

    [Fact]
    public async Task NativeCompleterSeesOriginalSourceAndRunsOncePerRequestEvenWhenAnArgumentMatchesADraftPrefix()
    {
        await using var session = new PowerShellSession("editor-draft-live-completer");
        await RunAsync(session, """
            $global:PsaCompletionCalls = 0
            function Invoke-PsaCompletionProbe { param($Target) }
            Register-ArgumentCompleter -CommandName Invoke-PsaCompletionProbe -ParameterName Target -ScriptBlock {
                param($commandName, $parameterName, $wordToComplete, $commandAst)
                ++$global:PsaCompletionCalls
                if ($commandAst.Extent.StartScriptPosition.GetFullScript() -notmatch 'function ZuluDraft') { return }
                foreach ($value in 'ZuluFixture', 'AlphaFixture') {
                    [System.Management.Automation.CompletionResult]::new($value, $value, 'ParameterValue', "Choice: $value")
                }
            }
            """);

        const string header = "function ZuluDraft {}\nInvoke-PsaCompletionProbe -Target ";
        foreach (var query in new[] { header, header + "Zul" })
        {
            const string suffix = " | Out-Null";
            var native = await session.CompleteAsync(query + suffix, query.Length, Token);
            Assert.Equal(["ZuluFixture", "AlphaFixture"], native.Select(item => item.CompletionText));
            Assert.Equal(native, await EditorAsync(session, query + "^" + suffix));
        }

        await RunAsync(session, "if ($global:PsaCompletionCalls -ne 4) { throw 'Unexpected completer call count' }");
    }

    [Fact]
    public async Task AppendsDraftNamesAfterNativeCandidatesAndPreservesTheirOrderAndMetadata()
    {
        await using var session = new PowerShellSession("editor-draft-sdk-order");
        await RunAsync(session, "function Get-PsaOrderAlpha {}\nSet-Alias Get-PsaOrderAlias Get-PsaOrderAlpha");
        const string declarations = "function Get-PsaOrderZulu {}\nfunction Get-PsaOrderBeta {}\n";
        const string query = "Get-PsaOrder";
        var native = await session.CompleteAsync(Pad(declarations) + query, declarations.Length + query.Length, Token);
        var editor = await EditorAsync(session, declarations + query + "^");
        Assert.NotEmpty(native);
        Assert.Equal(native, editor.Take(native.Count));
        Assert.Equal(["Get-PsaOrderZulu", "Get-PsaOrderBeta"], editor.Skip(native.Count).Select(item => item.CompletionText));

        const string members = "[string]::IsNullOr | Out-String";
        var caret = declarations.Length + members.IndexOf(' ');
        var nativeMembers = await session.CompleteAsync(declarations + members, caret, Token);
        Assert.NotEmpty(nativeMembers);
        Assert.Equal(nativeMembers, await session.CompleteEditorAsync(declarations + members, caret, Token));
    }

    [Fact]
    public async Task LiveCmdletFunctionAndEvenUnresolvedAliasMaskTheDraft()
    {
        await using var session = new PowerShellSession("editor-draft-live");
        await RunAsync(session, """
            Get-ChildItem -ErrorAction Stop | Out-Null
            function Get-PsaLiveWidget { param([string]$LiveName) }
            Set-Alias Get-PsaAliasWidget Get-PsaLiveWidget
            Set-Alias Get-PsaBrokenWidget Get-PsaMissing
            """);

        foreach (var (name, expected) in new[]
        {
            ("Get-ChildItem", "-Path"), ("Get-PsaLiveWidget", "-LiveName"),
            ("Get-PsaAliasWidget", "-LiveName"), ("Get-PsaBrokenWidget", null)
        })
        {
            var header = $"function {name} {{ param($DraftOnly) }}\n";
            var command = name + " -";
            var native = await session.CompleteAsync(Pad(header) + command, header.Length + command.Length, Token);
            if (expected is not null)
            {
                Assert.Contains(native, item => item.CompletionText == expected);
            }
            Assert.Equal(native, await EditorAsync(session, header + command + "^"));
            var nativeName = await session.CompleteAsync(Pad(header) + name[..^2], header.Length + name.Length - 2, Token);
            Assert.Equal(nativeName, await EditorAsync(session, header + name[..^2] + "^"));
        }
    }

    [Theory]
    [InlineData("Get-PsaDr^\nfunction Get-PsaDraftWidget {}")]
    [InlineData("Get-PsaDr^\nfunction\n<# comment #>\n Get-PsaDraftWidget {}")]
    [InlineData("Get-PsaDraftWidget -Des^\nfunction Get-PsaDraftWidget { param($Destination) }")]
    [InlineData("function Get-PsaDraftWidget {}; function GET-PSADRAFTWIDGET {}; Get-PsaDr^")]
    [InlineData("function Get-PsaDraftWidget {}; function Get-PsaDraftWidget; Get-PsaDr^")]
    [InlineData("function Get-PsaDraftWidget { param($Destination) }; if ($true) { function script:Get-PsaDraftWidget {} }; Get-PsaDraftWidget -Des^")]
    [InlineData("if ($true) { function Get-PsaDraftWidget {} }; Get-PsaDr^")]
    [InlineData("function Outer { function Get-PsaDraftWidget {} }; Get-PsaDr^")]
    [InlineData("function Get-PsaDraftWidget {}; & { Get-PsaDr^ }")]
    [InlineData("function Get-PsaDraftWidget {}; Write-Output Get-PsaDr^")]
    [InlineData("function Get-PsaDraftWidget {}; & Get-PsaDr^")]
    [InlineData("function script:Get-PsaDraftWidget {}; Get-PsaDr^")]
    [InlineData("function Get-PsaDra`ftWidget {}; Get-PsaDr^")]
    [InlineData("filter Get-PsaDraftWidget {}; Get-PsaDr^")]
    [InlineData("function Get-PsaDraftWidget { param($Destination,) }; Get-PsaDr^")]
    [InlineData("function Get-PsaDraftWidget { param($Destination, $DESTINATION) }; Get-PsaDraftWidget -Des^")]
    [InlineData("function Get-PsaDraftWidget { param([ValidateScript({ throw 'do not evaluate' })]$Destination) }; Get-PsaDraftWidget -Des^")]
    [InlineData("function Get-PsaDraftWidget { param([ValidateRange(100, 1)][int]$Destination) }; Get-PsaDraftWidget -Des^")]
    [InlineData("function Get-PsaDraftWidget { param([ValidateRange((Get-Date), 100)][int]$Destination) }; Get-PsaDraftWidget -Des^")]
    [InlineData("function Get-PsaDraftWidget { param($Destination) dynamicparam { throw 'do not evaluate' } }; Get-PsaDraftWidget -Des^")]
    [InlineData("function Get-PsaDraftWidget { param($Destination) }; Get-PsaDraftWidget -- -Des^")]
    [InlineData("function Get-PsaDraftWidget { param($Destination) }; Get-PsaDraftWidget --% -Des^")]
    [InlineData("function Get-PsaDraftWidget { param($Destination) }; Get-PsaDraftWidget @args -Des^")]
    [InlineData("function Get-PsaDraftWidget { param($Destination) }; Get-PsaDraftWidget `-^")]
    [InlineData("function Get-PsaDraftWidget { param($Destination) }; Get-PsaDraftWidget -Destination:^other")]
    public async Task RejectsUnsafeOrAmbiguousDraftMatches(string marked)
    {
        await using var session = new PowerShellSession("editor-draft-boundaries");
        Assert.DoesNotContain(await EditorAsync(session, marked), item =>
            item.CompletionText.Equals("Get-PsaDraftWidget", StringComparison.OrdinalIgnoreCase) ||
            item.CompletionText.Equals("-Destination", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task OnlyReadsTheCurrentSnapshotAndNeitherRunsNorRegistersADraft()
    {
        await using var session = new PowerShellSession("editor-draft-isolation");
        await RunAsync(session, "$global:PsaDraftEffects = 0");
        const string definition = """
            function Get-PsaDraftWidget([string]$Destination) { ++$global:PsaDraftEffects }
            """;
        const string invocation = "Get-PsaDraftWidget -Des^";
        const string later = "\nfunction\n <# comment #> Get-PsaDraftWidget { param($IgnoredLater) }";
        Assert.Contains(await EditorAsync(session, definition + "\n" + invocation + later), item => item.CompletionText == "-Destination");
        Assert.DoesNotContain(await EditorAsync(session, invocation), item => item.CompletionText == "-Destination");
        var edited = definition.Replace("Destination", "Designation", StringComparison.Ordinal);
        Assert.Equal("-Designation", Assert.Single(await EditorAsync(session, edited + "\n" + invocation),
            item => item.Kind == CompletionKind.ParameterName).CompletionText);

        const string commandBar = "Get-PsaDraftW";
        Assert.DoesNotContain(await session.CompleteAsync(commandBar, commandBar.Length, Token),
            item => item.CompletionText == "Get-PsaDraftWidget");
        // The command bar still exposes native SDK behavior when given a complete multiline input.
        Assert.Contains(await session.CompleteAsync(commandBar + "\n" + definition, commandBar.Length, Token),
            item => item.CompletionText == "Get-PsaDraftWidget");
        await RunAsync(session, """
            if ($global:PsaDraftEffects -ne 0 -or (Get-Command Get-PsaDraftWidget -ListImported -ErrorAction Ignore)) {
                throw 'Draft was executed or registered'
            }
            """);
    }

    [Fact]
    public async Task GuardedEditorCompletionDoesNotImportAnExistingModule()
    {
        var folder = Directory.CreateTempSubdirectory("psa-editor-draft-");
        try
        {
            var module = Path.Combine(folder.FullName, "PsaDraftCompletionDiscovery.psm1");
            var marker = Path.Combine(folder.FullName, "imported");
            static string Quote(string path) => "'" + path.Replace("'", "''", StringComparison.Ordinal) + "'";
            await File.WriteAllTextAsync(module, $"[System.IO.File]::WriteAllText({Quote(marker)}, 'imported')", Token);
            await using var session = new PowerShellSession("editor-draft-no-parser-discovery");
            var item = Assert.Single(await EditorAsync(session, $"using <# guard #> module {Quote(module)}\n" + Definition + "Get-PsaDr^"));
            Assert.Equal(("Get-PsaDraftWidget", CompletionKind.Command), (item.CompletionText, item.Kind));
            Assert.False(File.Exists(marker));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Pad(string text) => new(text.Select(ch => ch is '\r' or '\n' ? ch : ' ').ToArray());

    private static Task<IReadOnlyList<CompletionItem>> EditorAsync(PowerShellSession session, string marked)
    {
        var caret = marked.IndexOf('^');
        return session.CompleteEditorAsync(marked.Remove(caret, 1), caret, Token);
    }

    private static async Task RunAsync(PowerShellSession session, string text)
    {
        var reader = await session.ExecuteAsync(new ExecutionRequest(text), Token);
        await foreach (var item in reader.ReadAllAsync(Token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
        }
    }
}
