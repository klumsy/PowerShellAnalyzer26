using System.Management.Automation.Language;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class EditorDraftParserIsolationTests
{
    [Theory]
    [InlineData("function Get-PsaDraft {}\nPsaAuditKeyword {}\nGet-PsaDr", true)]
    [InlineData("function Get-PsaDraft {}\nPsaAuditKeyword {}\n$value.", false)]
    [InlineData("function Get-PsaDraft { [System.ValueTuple[int,int]]::new(1,2) }\nPsaAuditKeyword {}\nGet-PsaDr", true)]
    [InlineData("\"$($(function Get-PsaDraft {}; PsaAuditKeyword {}))\"\n$value.", false)]
    [InlineData("function Outer { function Get-PsaDraft {}; PsaAuditKeyword {}; Get-PsaDr^ }", true)]
    [InlineData("function Outer { function Get-PsaDraft {}; PsaAuditKeyword {}; $value.^ }", false)]
    public void GuardedSdkPassClearsAmbientKeywordsWithBothProjectedAndOriginalSource(string marked, bool projected)
    {
        WithKeyword((keyword, count) =>
        {
            var calls = 0;
            var marker = marked.IndexOf('^');
            var source = marker < 0 ? marked : marked.Remove(marker, 1);
            var caret = marker < 0 ? source.Length : marker;
            var result = EditorDraftCompletion.Complete(source, caret, (text, position) =>
            {
                calls++;
                Assert.Equal(caret, position);
                if (projected)
                {
                    Assert.NotEqual(source, text);
                    Assert.Equal(source.Length, text.Length);
                }
                else
                {
                    Assert.Equal(source, text);
                }

                Parser.ParseInput(text, out _, out _);
                return [];
            }, static _ => false, TestContext.Current.CancellationToken);

            Assert.Equal(1, calls);
            Assert.Equal(0, count());
            Assert.Same(keyword, DynamicKeyword.GetKeyword(keyword.Keyword));
            if (projected)
            {
                Assert.Equal("Get-PsaDraft", Assert.Single(result).CompletionText);
            }
        });
    }

    [Fact]
    public void NestedDraftSignatureDoesNotInheritAmbientKeywords()
    {
        WithKeyword((keyword, count) =>
        {
            const string source = "function Outer { function Get-PsaDraft { param($Name) }; PsaAuditKeyword {}; Get-PsaDraft -Name 'value' }";
            var context = CommandSignatureContext.Find(source, source.LastIndexOf('}'), includeDraft: true);
            Assert.Equal("Get-PsaDraft", context?.DraftFunction?.Name);
            Assert.True(context!.PrefersLiveCommand);
            Assert.Equal(0, count());
            Assert.Same(keyword, DynamicKeyword.GetKeyword(keyword.Keyword));
        });
    }

    [Theory]
    [InlineData("PsaAuditKeyword {}\n:outer while (1) { break ^}")]
    [InlineData("PsaAuditKeyword {}\nGet-Command -CommandType Alias,^")]
    public void GuardedPunctuationTriggerDoesNotInheritAmbientKeywords(string marked)
    {
        WithKeyword((keyword, count) =>
        {
            var caret = marked.IndexOf('^');
            Assert.True(EditorCompletionTrigger.IsEligible(marked.Remove(caret, 1), caret));
            Assert.Equal(0, count());
            Assert.Same(keyword, DynamicKeyword.GetKeyword(keyword.Keyword));
        });
    }

    [Fact]
    public void ProviderInvocationProofDoesNotInheritAmbientKeywords()
    {
        WithKeyword((keyword, count) =>
        {
            const string source = "PsaAuditKeyword {}\n& ./Sam -Verbose";
            CompletionItem[] rows =
            [
                new("& './Sample With Space.ps1'", "Sample With Space.ps1", "Path", source.IndexOf("./Sam", StringComparison.Ordinal),
                    "./Sam".Length, CompletionKind.ProviderItem)
            ];
            InvocationOperatorCompletion.MarkVerifiedTargets(source, rows, TestContext.Current.CancellationToken);
            Assert.True(Assert.Single(rows).ReuseExistingInvocationOperator);
            Assert.Equal(0, count());
            Assert.Same(keyword, DynamicKeyword.GetKeyword(keyword.Keyword));
        });
    }

    [Theory]
    [InlineData("using <# separator #> module './not-loaded.psm1'\n& ./Sam -Verbose")]
    [InlineData("[System.Int32, PsaAbsentAssembly]\n& ./Sam -Verbose")]
    [InlineData("#requires -Modules PsaAbsentModule\n& ./Sam -Verbose")]
    [InlineData("Write-Output 'prefix & ./Sam -Verbose'")]
    [InlineData("Write-Output --% & ./Sam -Verbose")]
    [InlineData("function Outer { & ./Sam -Verbose")]
    public void UnprovenProviderTargetsKeepTheirRawAcceptance(string source)
    {
        var original = new CompletionItem("& './Sample With Space.ps1'", "Sample With Space.ps1", "Path",
            source.IndexOf("./Sam", StringComparison.Ordinal), "./Sam".Length, CompletionKind.ProviderItem);
        CompletionItem[] rows = [original];
        InvocationOperatorCompletion.MarkVerifiedTargets(source, rows, TestContext.Current.CancellationToken);
        Assert.Same(original, Assert.Single(rows));
    }

    [Fact]
    public void ArrayBoundaryProofIsIsolatedAndPreservesRowsThatSupplyASeparator()
    {
        WithKeyword((keyword, count) =>
        {
            const string source = "PsaAuditKeyword {}\nGet-Command -CommandType Alias,Function";
            var caret = source.IndexOf("Function", StringComparison.Ordinal);
            var native = new CompletionItem("Cmdlet", "Cmdlet", "Cmdlet", caret, 0, CompletionKind.ParameterValue);
            var separated = native with { CompletionText = "Cmdlet, " };
            CompletionItem[] rows = [native, separated];
            ArrayValueCompletionBoundary.MarkOccupiedInsertions(source, caret, rows, TestContext.Current.CancellationToken);
            Assert.Equal(native with { JoinsExistingArrayValue = true }, rows[0]);
            Assert.Same(separated, rows[1]);
            Assert.Equal(0, count());
            Assert.Same(keyword, DynamicKeyword.GetKeyword(keyword.Keyword));
        });
    }

    [Fact]
    public void NamedBoundaryProofDoesNotInvokeAmbientKeywordCallbacks()
    {
        WithKeyword((keyword, count) =>
        {
            const string source = "PsaAuditKeyword {}\nGet-Command -CommandType -Name Get-Item";
            var caret = source.IndexOf("-Name", StringComparison.Ordinal);
            var native = new CompletionItem("Cmdlet", "Cmdlet", "Cmdlet", caret, 0, CompletionKind.ParameterValue);
            CompletionItem[] rows = [native];
            NamedArgumentCompletionBoundary.MarkInsertions(source, caret, rows, TestContext.Current.CancellationToken);
            Assert.Equal(native with { SeparateFollowingArgument = true }, Assert.Single(rows));
            Assert.Equal(0, count());
            Assert.Same(keyword, DynamicKeyword.GetKeyword(keyword.Keyword));
        });
    }

    [Theory]
    [InlineData("Get-Command -CommandType 'Function'-Name Get-Item")]
    [InlineData("Get-Command -CommandType Alias,'Function'-Name Get-Item")]
    [InlineData("Get-Command -CommandType:Alias,'Function'-Name Get-Item")]
    [InlineData("Write-Output \"$(Get-Command -CommandType Alias,'Function'-Name Get-Item)\"")]
    public void ReplacementBoundaryIsolatesOriginalDraftAndReplacementProbe(string invocation)
    {
        WithKeyword((keyword, count) =>
        {
            var source = "PsaAuditKeyword {}\n" + invocation;
            var start = source.IndexOf("'Function'", StringComparison.Ordinal);
            var raw = new CompletionItem("Cmdlet", "Cmdlet", "Cmdlet", start, "'Function'".Length, CompletionKind.ParameterValue);
            var parsed = raw with { CompletionText = "$(PsaAuditKeyword {})" };
            CompletionItem[] rows = [raw, parsed];
            NamedArgumentCompletionBoundary.MarkReplacements(source, start + 2, rows, TestContext.Current.CancellationToken);
            Assert.Equal(raw with { SeparateFollowingArgument = true }, rows[0]);
            Assert.Same(parsed, rows[1]);
            Assert.Equal(0, count());
            Assert.Same(keyword, DynamicKeyword.GetKeyword(keyword.Keyword));
        });
    }

    [Theory]
    [InlineData("Get-Command -CommandType Alias,<# gap #>'Function'-Name Get-Item", "'Function'")]
    [InlineData("Get-Command -CommandType Alias,'Function'-Name Get-Item", "Function")]
    [InlineData("Get-Command -CommandType ('Alias','Function'# keep\n)", "'Function'")]
    [InlineData("Get-Command -CommandType Alias,\"$Function\"-Name Get-Item", "\"$Function\"")]
    [InlineData("$values = 'Alias','Function'# keep", "'Function'")]
    [InlineData("using module './not-loaded.psm1'\nGet-Command -CommandType Alias,'Function'-Name Get-Item", "'Function'")]
    public void ReplacementBoundaryDoesNotClaimUnprovenArrayElements(string source, string replaced)
    {
        var start = source.IndexOf(replaced, StringComparison.Ordinal);
        var native = new CompletionItem("Cmdlet", "Cmdlet", "Cmdlet", start, replaced.Length, CompletionKind.ParameterValue);
        CompletionItem[] rows = [native];
        NamedArgumentCompletionBoundary.MarkReplacements(source, start + 2, rows, TestContext.Current.CancellationToken);
        Assert.Same(native, Assert.Single(rows));
    }

    [Theory]
    [InlineData("using <# separator #> module './not-loaded.psm1'\nGet-Command -CommandType Alias,Function")]
    [InlineData("[System.Int32, PsaAbsentAssembly]\nGet-Command -CommandType Alias,Function")]
    [InlineData("#requires -Modules PsaAbsentModule\nGet-Command -CommandType Alias,Function")]
    [InlineData("$values = 'Alias',Function")]
    [InlineData("Write-Output 'Alias,Function'")]
    public void ArrayBoundaryLeavesUnprovenSlotsUntouched(string source)
    {
        var caret = source.IndexOf("Function", StringComparison.Ordinal);
        var native = new CompletionItem("Cmdlet", "Cmdlet", "Cmdlet", caret, 0, CompletionKind.ParameterValue);
        CompletionItem[] rows = [native];
        ArrayValueCompletionBoundary.MarkOccupiedInsertions(source, caret, rows, TestContext.Current.CancellationToken);
        Assert.Same(native, Assert.Single(rows));
    }

    [Fact]
    public void AutomaticTriggerAndCommentHelpDoNotInheritAmbientKeywords()
    {
        WithKeyword((keyword, count) =>
        {
            const string source = "PsaAuditKeyword {}\nfunction Get-PsaDraft { param($Name) }\nGet-PsaDraft ";
            Assert.True(EditorCompletionTrigger.IsEligible(source, source.Length));
            Assert.Equal(0, count());

            const string help = "PsaAuditKeyword {}\nfunction Get-PsaDraft {\n# .PARAMETER Na\nparam($Name)\n}";
            var result = LineCommentHelpCompletion.Complete(help, help.IndexOf("Na\n", StringComparison.Ordinal) + 2,
                static (_, _) => throw new InvalidOperationException("Parameter help does not need the SDK completer"));
            Assert.Equal("Name", Assert.Single(result!).CompletionText);
            Assert.Equal(0, count());
            Assert.Same(keyword, DynamicKeyword.GetKeyword(keyword.Keyword));
        });
    }

    [Theory]
    [InlineData("PsaAuditKeyword {}\nusing ")]
    [InlineData("# function mention only\nPsaAuditKeyword {}\n[System.ValueTuple[int,int]]::new(1,2).Ite")]
    [InlineData("'just a function mention'\nPsaAuditKeyword {}\n[System.ValueTuple[int,int]]::new(1,2).Ite")]
    public void NativeOnlySdkPassKeepsTheOriginalParserEnvironment(string source)
    {
        WithKeyword((keyword, count) =>
        {
            var calls = 0;
            EditorDraftCompletion.Complete(source, source.Length, (text, caret) =>
            {
                calls++;
                Assert.Equal(source, text);
                Assert.Equal(source.Length, caret);
                Assert.Same(keyword, DynamicKeyword.GetKeyword(keyword.Keyword));
                Parser.ParseInput(text, out _, out _);
                return [];
            }, static _ => false, TestContext.Current.CancellationToken);

            Assert.Equal(1, calls);
            Assert.True(count() > 0);
        });
    }

    [Theory]
    [InlineData("using <# separator #> module $modulePath")]
    [InlineData("using assembly './not-loaded.dll'")]
    [InlineData("configuration PsaExample {}")]
    [InlineData("[System.Int32, PsaAbsentAssembly]")]
    [InlineData("[System.ValueTuple[int,int], PsaAbsentAssembly]")]
    [InlineData("[System.ValueTuple[[System.Int32, PsaAbsentAssembly],int]]")]
    [InlineData("[System.ValueTuple[int,int]]; [System.Int32, PsaAbsentAssembly]")]
    [InlineData("\"$($( [System.Int32, PsaAbsentAssembly] ))\"; [System.ValueTuple[int,int]]")]
    [InlineData("using `\n<# separator #> assembly './not-loaded.dll'; [System.ValueTuple[int,int]]")]
    [InlineData("#requires -Modules ([System.Int32, PsaAbsentAssembly])\n[System.ValueTuple[int,int]]")]
    public void PossibleDraftDiscoveryDeclinesBeforeSdkOrTriggerParsing(string discovery)
    {
        var source = discovery + "\nfunction Get-PsaDraft {}\nGet-PsaDr";
        Assert.Empty(EditorDraftCompletion.Complete(source, source.Length,
            static (_, _) => throw new InvalidOperationException("Guarded source reached the SDK"),
            static _ => false, TestContext.Current.CancellationToken));
        Assert.False(EditorCompletionTrigger.IsEligible(source, source.Length));
    }

    [Theory]
    [InlineData("using <# separator #> module './not-loaded.psm1'")]
    [InlineData("using `\nmodule @{ModuleName='NotLoaded'; RequiredVersion='1.0'}")]
    public void LiteralPreambleMakesTriggerEligibleWithoutRelaxingTheRawDraftGuard(string preamble)
    {
        var source = preamble + "\nfunction Get-PsaDraft {}\nGet-PsaDr";
        Assert.Empty(EditorDraftCompletion.Complete(source, source.Length,
            static (_, _) => throw new InvalidOperationException("The unmasked source reached the SDK"),
            static _ => false, TestContext.Current.CancellationToken));
        Assert.True(EditorCompletionTrigger.IsEligible(source, source.Length));
    }

    [Theory]
    [InlineData("\"$($(function Get-PsaDraft {}; [System.Int32, PsaAbsentAssembly]))\"")]
    [InlineData("\"$($(function Get-PsaDraft {}; configuration PsaExample {}))\"")]
    [InlineData("\"$($(function Get-PsaDraft {}; using module './not-loaded.psm1'))\"")]
    [InlineData("@\"\n$($(function Get-PsaDraft {}; [System.Int32, PsaAbsentAssembly]))\n\"@")]
    public void InterpolationCannotProveThatDeclarationOrDiscoverySyntaxIsInert(string preface)
    {
        var source = preface + "\nGet-PsaDr";
        Assert.Equal(EditorCompletionGuard.Route.Decline, EditorCompletionGuard.Classify(source));
        Assert.Empty(EditorDraftCompletion.Complete(source, source.Length,
            static (_, _) => throw new InvalidOperationException("Uncertain source reached the SDK"),
            static _ => false, TestContext.Current.CancellationToken));
        Assert.False(EditorCompletionTrigger.IsEligible(source, source.Length));
    }

    [Theory]
    [InlineData("using module './not-loaded.psm1'")]
    [InlineData("using assembly './not-loaded.dll'")]
    [InlineData("configuration PsaExample {}")]
    [InlineData("[System.Int32, PsaAbsentAssembly]")]
    public void ProvenFalseDeclarationAllowsOneNativeRequestButNoExtraParse(string preface)
    {
        var source = "# function mention only\n" + preface + "\n# .SYN";
        Assert.Equal(EditorCompletionGuard.Route.NativeWithoutExtraParsing, EditorCompletionGuard.Classify(source));
        Assert.False(EditorCompletionTrigger.IsEligible(source, source.Length));
        var calls = 0;
        EditorDraftCompletion.Complete(source, source.Length, (text, caret) =>
        {
            calls++;
            Assert.Equal(source, text);
            Assert.Equal(source.Length, caret);
            return [];
        }, static _ => false, TestContext.Current.CancellationToken);
        Assert.Equal(1, calls);
    }

    private static void WithKeyword(Action<DynamicKeyword, Func<int>> test)
    {
        var callbacks = 0;
        var keyword = new DynamicKeyword
        {
            Keyword = "PsaAuditKeyword",
            ResourceName = "PsaAuditKeyword",
            ImplementingModule = "PsaAudit",
            BodyMode = DynamicKeywordBodyMode.ScriptBlock,
            NameMode = DynamicKeywordNameMode.NoName,
            PreParse = _ => Count(),
            PostParse = _ => Count(),
            SemanticCheck = _ => Count()
        };
        DynamicKeyword.Push();
        try
        {
            DynamicKeyword.AddKeyword(keyword);
            test(keyword, () => callbacks);
        }
        finally
        {
            DynamicKeyword.Pop();
        }

        ParseError[] Count()
        {
            callbacks++;
            return [];
        }
    }
}
