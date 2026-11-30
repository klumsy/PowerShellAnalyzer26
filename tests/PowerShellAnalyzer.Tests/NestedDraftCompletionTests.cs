using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class NestedDraftCompletionTests
{
    [Theory]
    [InlineData("Get-PsaScopedTh^Typo | Out-Null", "Get-PsaScopedThTypo", "Get-PsaScopedThing", CompletionKind.Command)]
    [InlineData("get-psascopedthing -Loc^Typo | Out-Null", "-LocTypo", "-LocalDestination", CompletionKind.ParameterName)]
    [InlineData("Get-PsaScopedThing -^", "-", "-LocalDestination", CompletionKind.ParameterName)]
    public async Task OnlyTheInnermostFunctionBodyContributesDraftsAndTheWholeTokenIsReplaced(
        string invocation, string replaced, string expected, CompletionKind kind)
    {
        await using var session = new PowerShellSession("nested-draft-scopes");
        const string template = """
            function Get-PsaScopedThing { param($RootDestination) }
            function Outer {
                function Get-PsaScopedThing { param($OuterDestination) }
                function Sibling { function local:Get-PsaScopedThing { param($SiblingDestination) } }
                function Middle {
                    function Get-PsaScopedThing {
                        param($LocalDestination)
                        throw 'Do not run the editor draft'
                    }
                    $QUERY
                    function Get-PsaScopedThing { param($LaterDestination) }
                }
            }
            """;
        var marked = template.Replace("$QUERY", invocation, StringComparison.Ordinal);
        var caret = marked.IndexOf('^');
        var text = marked.Remove(caret, 1);
        var item = Assert.Single(await session.CompleteEditorAsync(text, caret, Token));
        Assert.Equal(expected, item.CompletionText);
        Assert.Equal(kind, item.Kind);
        var tokenStart = template.IndexOf("$QUERY", StringComparison.Ordinal) +
            invocation.Replace("^", "", StringComparison.Ordinal).LastIndexOf(replaced, StringComparison.Ordinal);
        Assert.Equal(tokenStart, item.ReplacementIndex);
        Assert.Equal(replaced.Length, item.ReplacementLength);
        const string bareQuery = "Get-PsaScopedTh";
        Assert.DoesNotContain(await session.CompleteAsync(bareQuery, bareQuery.Length, Token),
            candidate => candidate.CompletionText == "Get-PsaScopedThing");
        await RunAsync(session, """
            if (Get-Command Get-PsaScopedThing,Outer -ListImported -ErrorAction Ignore) { throw 'Draft was registered' }
            """);
    }

    [Fact]
    public async Task AChildDeclarationDoesNotMakeARootCandidateAmbiguous()
    {
        await using var session = new PowerShellSession("nested-draft-root");
        const string marked = """
            function Get-PsaScopedThing { param($RootDestination) }
            function Outer { function Get-PsaScopedThing { param($InnerDestination) } }
            Get-PsaScopedThing -^
            """;
        Assert.Equal("-RootDestination", Assert.Single(await EditorAsync(session, marked)).CompletionText);
    }

    [Theory]
    [InlineData("function Get-PsaScopedThing { param($Destination) }; function Outer { Get-PsaScopedTh^ }")]
    [InlineData("function Outer { function Get-PsaScopedThing { param($Destination) }; function Middle { Get-PsaScopedThing -Des^ } }")]
    [InlineData("function Outer { function One { function Get-PsaScopedThing {} }; function Two { Get-PsaScopedTh^ } }")]
    [InlineData("function Outer { Get-PsaScopedTh^; function Get-PsaScopedThing {} }")]
    [InlineData("function Outer { function Get-PsaScopedThing {}; function GET-PSASCOPEDTHING {}; Get-PsaScopedTh^ }")]
    [InlineData("function Outer { function Get-PsaScopedThing {}; function Get-PsaScopedThing; Get-PsaScopedTh^ }")]
    [InlineData("function Outer { function Get-PsaScopedThing {}; if ($true) { function Get-PsaScopedThing {} }; Get-PsaScopedTh^ }")]
    [InlineData("function Outer { function Get-PsaScopedThing {}; . { function Get-PsaScopedThing {} }; Get-PsaScopedTh^ }")]
    [InlineData("function Outer { function Get-PsaScopedThing {}; function Child { function Get-PsaScopedThing {} }; . Child; Get-PsaScopedTh^ }")]
    [InlineData("function Get-PsaScopedThing {}; function Outer { function Get-PsaScopedThing {} }; . Outer; Get-PsaScopedTh^")]
    [InlineData("function Outer { function One { function script:Get-PsaScopedThing {} }; function Get-PsaScopedThing {}; Get-PsaScopedTh^ }")]
    [InlineData("function Outer { if ($true) { function Get-PsaScopedThing {} }; Get-PsaScopedTh^ }")]
    [InlineData("function Outer { function Local { function Get-PsaScopedThing {} }; Get-PsaScopedTh^ }")]
    [InlineData("function Outer { function Get-PsaScopedThing {}; & { Get-PsaScopedTh^ } }")]
    [InlineData("function Outer { & { function Get-PsaScopedThing {}; Get-PsaScopedTh^ } }")]
    [InlineData("function Outer { function Get-PsaScopedThing {}; & Get-PsaScopedTh^ }")]
    [InlineData("function Outer { function Get-PsaScopedThing {}; . Get-PsaScopedTh^ }")]
    [InlineData("function Outer { function Get-PsaScopedThing {}; Get-PsaScopedTh^")]
    [InlineData("function Outer { throw 'before'; function Get-PsaScopedThing {}; trap { Get-PsaScopedTh^; break } }")]
    [InlineData("function Outer { begin { function Get-PsaScopedThing {} } process { Get-PsaScopedTh^ } }")]
    [InlineData("filter Outer { function Get-PsaScopedThing {}; Get-PsaScopedTh^ }")]
    [InlineData("function Outer { function Get-PsaScopedThing { param($Destination) }; function Child($Value = $(Get-PsaScopedThing -Des^)) {} }")]
    [InlineData("function Outer { function Get-PsaScopedThing { param($Destination) }; Get-PsaScopedThing @args -Des^ }")]
    [InlineData("function Outer { function Get-PsaScopedThing { param($Destination) dynamicparam { throw 'must not run' } }; Get-PsaScopedThing -Des^ }")]
    public async Task UnprovenNestedScopesAndBindingsDoNotProduceDraftRows(string marked)
    {
        await using var session = new PowerShellSession("nested-draft-boundaries");
        Assert.DoesNotContain(await EditorAsync(session, marked), item =>
            item.CompletionText.Equals("Get-PsaScopedThing", StringComparison.OrdinalIgnoreCase) ||
            item.CompletionText.Equals("-Destination", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task LiveCommandsAndAliasesStayFirstWithTheirNativeMetadataAndSpans()
    {
        await using var session = new PowerShellSession("nested-draft-native");
        await RunAsync(session, """
            function Get-PsaScopeNative { param($LiveName) }
            Set-Alias Get-PsaScopeAlias Get-PsaScopeNative
            """);
        const string template = """
            function Outer {
                function Get-PsaScopeNative { param($DraftOnly) }
                function Get-PsaScopeAlias { param($DraftOnly) }
                function Get-PsaScopeZulu {}
                function Get-PsaScopeBeta {}
                $QUERY
            }
            """;
        foreach (var (query, suffix) in new[]
        {
            ("Get-PsaScope^ | Out-Null", new[] { "Get-PsaScopeZulu", "Get-PsaScopeBeta" }),
            ("Get-PsaScopeNative -^", Array.Empty<string>()),
            ("Get-PsaScopeAlias -^", Array.Empty<string>())
        })
        {
            var editor = template.Replace("$QUERY", query, StringComparison.Ordinal);
            var masked = editor.Replace("function Get-PsaScope", "function Not-PsaScope", StringComparison.Ordinal);
            var caret = masked.IndexOf('^');
            var native = await session.CompleteAsync(masked.Remove(caret, 1), caret, Token);
            Assert.NotEmpty(native);
            if (suffix.Length == 0)
            {
                Assert.Contains(native, item => item.CompletionText == "-LiveName");
            }
            var actual = await EditorAsync(session, editor);
            Assert.Equal(native, actual.Take(native.Count));
            Assert.Equal(suffix, actual.Skip(native.Count).Select(item => item.CompletionText));
        }
    }

    [Fact]
    public async Task RuntimeUsesTheLocalShadowAndOnlyLeaksItToTheCallerWhenDotInvoked()
    {
        await using var session = new PowerShellSession("nested-draft-runtime");
        await RunAsync(session, """
            function Get-PsaScopedThing { 'root' }
            function Get-PsaScopeOuter {
                function Get-PsaScopedThing { param($LocalDestination) $LocalDestination }
                if ((Get-PsaScopedThing -LocalDestination 'local') -ne 'local') { throw 'Local shadow not called' }
            }
            Get-PsaScopeOuter
            if ((Get-PsaScopedThing) -ne 'root') { throw 'Local shadow leaked to the caller' }
            . Get-PsaScopeOuter
            if ((Get-PsaScopedThing -LocalDestination 'dot') -ne 'dot') { throw 'Dot invocation did not share scope' }
            """);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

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
