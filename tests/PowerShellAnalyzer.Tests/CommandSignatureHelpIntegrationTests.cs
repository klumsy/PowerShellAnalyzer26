using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class CommandSignatureHelpIntegrationTests
{
    private const string DefineTarget = """
        function Invoke-PsaSignature {
            [CmdletBinding(DefaultParameterSetName = 'ByName')]
            param(
                [Parameter(Mandatory, Position = 0, ParameterSetName = 'ByName', ValueFromPipeline)]
                [Alias('Label')][string]$Name,
                [Parameter(Mandatory, Position = 0, ParameterSetName = 'ById', ValueFromPipelineByPropertyName)]
                [int]$Id,
                [Parameter(Position = 2)][string[]]$Tail,
                [switch]$Flag
            )
            throw 'The target body must not run'
        }
        """;

    [Fact]
    public async Task EditorUsesUnexecutedDeclarationsAndReplacesStaleLiveFunctionMetadata()
    {
        await using var session = new PowerShellSession("draft-signature");
        await RunAsync(session, "$global:psaDraftEffects = 0");
        const string definition = """
            $global:psaDraftEffects++
            function Get-PsaDraft {
                param([string]$Name = 'literal', [switch]$Force, [int[]]$Count)
                $global:psaDraftEffects++
                throw 'Do not run the function'
            }
            """;
        var named = definition + "\nget-psadraft -Na ^$($global:psaDraftEffects++) | Out-Null";
        Assert.Null(await RequestAsync(session, named));

        var help = Assert.IsType<CommandSignatureHelp>(await RequestAsync(session, named, editor: true));
        Assert.Equal(CommandSignatureSource.EditorDraft, help.Source);
        Assert.Equal("Get-PsaDraft", help.CommandName);
        Assert.Null(help.ModuleName);
        var set = Assert.Single(help.Signatures);
        Assert.Equal("Name", set.ActiveParameter);
        Assert.Equal("Get-PsaDraft [[-Name] <String>] [-Force] [[-Count] <Int32[]>]", set.Syntax);
        Assert.Equal(
            [new("Name", "String", false, 0, false), new("Force", "SwitchParameter", false, null, false),
                new("Count", "Int32[]", false, 1, false)],
            set.Parameters);

        var positional = await RequestAsync(session, definition + "\nGet-PsaDraft first -Force ^", editor: true);
        Assert.Equal("Count", Assert.Single(positional!.Signatures).ActiveParameter);
        var uncertain = await RequestAsync(session, definition + "\nGet-PsaDraft @args ^", editor: true);
        Assert.Null(Assert.Single(uncertain!.Signatures).ActiveParameter);

        await RunAsync(session, """
            if ($global:psaDraftEffects -ne 0 -or (Get-Command Get-PsaDraft -CommandType Function -ErrorAction Ignore)) {
                throw 'Signature help executed the draft or installed the function'
            }
            function Get-PsaDraft { param([int]$OldName) }
            """);
        var edited = Assert.IsType<CommandSignatureHelp>(await RequestAsync(session, named, editor: true));
        Assert.Equal(CommandSignatureSource.EditorDraft, edited.Source);
        Assert.Equal(set.Syntax, Assert.Single(edited.Signatures).Syntax);
        Assert.Equal("Name", Assert.Single(edited.Signatures).ActiveParameter);
        var live = await RequestAsync(session, named, editor: false);
        Assert.Equal(CommandSignatureSource.Runspace, live!.Source);
        Assert.Equal("OldName", Assert.Single(Assert.Single(live.Signatures).Parameters).Name);

        var inline = await RequestAsync(session,
            "function Get-PsaInline([string]$Label = 'literal', $Id = $null) {}\nGet-PsaInline -Id ^", editor: true);
        Assert.Equal(CommandSignatureSource.EditorDraft, inline!.Source);
        Assert.Equal("Id", Assert.Single(inline.Signatures).ActiveParameter);
    }

    [Fact]
    public async Task EditorProjectsOnlyThePrecedingSameBodyDraftAndDoesNotRunOrLoadIt()
    {
        await using var session = new PowerShellSession("nested-draft-signature");
        await RunAsync(session, "$global:psaNestedSignatureEffects = 0");
        const string source = """
            function Get-PsaNestedSignature { param($RootName) }
            function Outer {
                function Get-PsaNestedSignature { param($OuterName) }
                function Sibling { function Get-PsaNestedSignature { param($SiblingName) } }
                function Middle {
                    function Get-PsaNestedSignature {
                        param([Alias('Label')][string]$LocalName, [int]$Count)
                        ++$global:psaNestedSignatureEffects
                    }
                    Get-PsaNestedSignature -Lab ^$(++$global:psaNestedSignatureEffects) | Out-Null
                    function Get-PsaNestedSignature { param($LaterName) }
                }
            }
            """;
        Assert.Null(await RequestAsync(session, source));
        var help = Assert.IsType<CommandSignatureHelp>(await RequestAsync(session, source, editor: true));
        Assert.Equal(CommandSignatureSource.EditorDraft, help.Source);
        var set = Assert.Single(help.Signatures);
        Assert.Equal("LocalName", set.ActiveParameter);
        Assert.Equal(["LocalName", "Count"], set.Parameters.Select(parameter => parameter.Name));
        Assert.Equal("String", set.Parameters[0].TypeName);

        var edited = Assert.IsType<CommandSignatureHelp>(
            await RequestAsync(session, source.Replace("LocalName", "EditedName", StringComparison.Ordinal), editor: true));
        Assert.Equal("EditedName", Assert.Single(edited.Signatures).ActiveParameter);
        await RunAsync(session, """
            if ($global:psaNestedSignatureEffects -ne 0 -or (Get-Command Get-PsaNestedSignature,Outer -ListImported -ErrorAction Ignore)) {
                throw 'Signature help ran or loaded the buffer'
            }
            """);
    }

    [Theory]
    [InlineData("function Get-PsaNestedSignature {}; function Outer { Get-PsaNestedSignature ^ }")]
    [InlineData("function Outer { function Get-PsaNestedSignature {}; function Middle { Get-PsaNestedSignature ^ } }")]
    [InlineData("function Outer { function Other { function Get-PsaNestedSignature {} }; Get-PsaNestedSignature ^ }")]
    [InlineData("function Outer { Get-PsaNestedSignature ^; function Get-PsaNestedSignature {} }")]
    [InlineData("function Outer { function Get-PsaNestedSignature {}; function GET-PSANESTEDSIGNATURE {}; Get-PsaNestedSignature ^ }")]
    [InlineData("function Outer { function Get-PsaNestedSignature {}; function Get-PsaNestedSignature; Get-PsaNestedSignature ^ }")]
    [InlineData("function Outer { if ($true) { function Get-PsaNestedSignature {} }; Get-PsaNestedSignature ^ }")]
    [InlineData("function Outer { function Get-PsaNestedSignature {}; function Other { function script:Get-PsaNestedSignature {} }; Get-PsaNestedSignature ^ }")]
    [InlineData("function Outer { function Get-PsaNestedSignature {}; . Other; Get-PsaNestedSignature ^ }")]
    [InlineData("function Outer { function Get-PsaNestedSignature {}; & { Get-PsaNestedSignature ^ } }")]
    [InlineData("function Outer { & { function Get-PsaNestedSignature {}; Get-PsaNestedSignature ^ } }")]
    [InlineData("function Outer { function Get-PsaNestedSignature {}; & 'Get-PsaNestedSignature' ^ }")]
    [InlineData("function Outer { function Get-PsaNestedSignature {}; Get-PsaNestedSignature ^")]
    [InlineData("function Outer { process { Get-PsaNestedSignature ^; function Get-PsaNestedSignature {} } }")]
    [InlineData("function Outer { function Get-PsaNestedSignature {}; trap { Get-PsaNestedSignature ^ } }")]
    [InlineData("function Outer { function Get-PsaNestedSignature {}; function Middle($Name = $(Get-PsaNestedSignature ^)) {} }")]
    [InlineData("function Outer { function Get-PsaNestedSignature {}; Get-PsaNestedSignature @args ^ }")]
    [InlineData("function Outer { function Get-PsaNestedSignature {}; Get-PsaNestedSignature -- ^ }")]
    [InlineData("function Outer { function Get-PsaNestedSignature { param($Name) dynamicparam { throw 'must not run' } }; Get-PsaNestedSignature ^ }")]
    public async Task EditorDeclinesNestedDraftsWithoutProvenScopeOrStaticArguments(string source)
    {
        await using var session = new PowerShellSession("nested-signature-boundaries");
        Assert.Null(await RequestAsync(session, source, editor: true));
    }

    [Fact]
    public async Task NestedDraftDoesNotOverrideLiveCmdletsFunctionsOrAliasesAndDoesNotCallLookupHooks()
    {
        await using var session = new PowerShellSession("nested-signature-precedence");
        await RunAsync(session, """
            Import-Module Microsoft.PowerShell.Management
            function Get-PsaNestedLive { param([string]$LiveName) }
            Set-Alias Get-PsaNestedAlias Get-PsaNestedLive
            Set-Alias Get-PsaNestedMissing Get-PsaNestedAbsent
            """);
        var commands = session.NativeRunspace.SessionStateProxy.InvokeCommand;
        var hookCalls = 0;
        commands.PreCommandLookupAction = (_, _) => hookCalls++;
        commands.PostCommandLookupAction = (_, _) => hookCalls++;
        commands.CommandNotFoundAction = (_, _) => hookCalls++;

        foreach (var (name, parameter) in new[]
        {
            ("Get-Item", "Path"), ("Get-PsaNestedLive", "LiveName"), ("Get-PsaNestedAlias", "LiveName")
        })
        {
            var source = $"function Outer {{ function {name} {{ param($DraftOnly) }}; {name} -{parameter} ^ }}";
            var live = Assert.IsType<CommandSignatureHelp>(await RequestAsync(session, source));
            var editor = Assert.IsType<CommandSignatureHelp>(await RequestAsync(session, source, editor: true));
            Assert.Equal(CommandSignatureSource.Runspace, editor.Source);
            Assert.Equal(live.CommandName, editor.CommandName);
            Assert.Equal(live.Signatures.Select(set => set.Syntax), editor.Signatures.Select(set => set.Syntax));
            Assert.Equal(parameter, editor.Signatures[editor.SelectedIndex].ActiveParameter);
        }

        Assert.Null(await RequestAsync(session, """
            function Outer { function Get-PsaNestedMissing {}; Get-PsaNestedMissing ^ }
            """, editor: true));
        Assert.Equal(0, hookCalls);
    }

    [Fact]
    public async Task EditorProjectsCompatibleAdvancedSetsAndTracksTheArgumentAtTheCaret()
    {
        await using var session = new PowerShellSession("draft-signature-advanced");
        const string command = "Invoke-PsaSignature";
        string InDraft(string arguments) => DefineTarget + "\n" + command + " " + arguments;

        var initial = Assert.IsType<CommandSignatureHelp>(await RequestAsync(session, InDraft("^"), editor: true));
        Assert.Equal(CommandSignatureSource.EditorDraft, initial.Source);
        Assert.Equal(2, initial.Signatures.Count);
        var byName = initial.Signatures[initial.SelectedIndex];
        Assert.Equal("ByName", byName.Name);
        Assert.True(byName.IsDefault);
        Assert.Equal("Name", byName.ActiveParameter);
        Assert.Equal(
            [new("Name", "String", true, 0, true), new("Tail", "String[]", false, 2, false),
                new("Flag", "SwitchParameter", false, null, false)],
            byName.Parameters);
        var byId = Assert.Single(initial.Signatures, set => set.Name == "ById");
        Assert.Equal("Id", byId.ActiveParameter);
        Assert.Contains(new CommandSignatureParameter("Id", "Int32", true, 0, true), byId.Parameters);

        foreach (var (arguments, setName, active) in new[]
        {
            ("-la^bel value -Flag -Tail suffix", "ByName", "Name"),
            ("-Label:va^lue -Flag -Tail suffix", "ByName", "Name"),
            ("-Label value -Fl^ag -Tail suffix", "ByName", "Flag"),
            ("first^ -Id 42 -Flag", "ById", "Tail"),
            ("-Id 42 first,^", "ById", "Tail"),
            ("-Id 42 -Tail su^ffix -Flag", "ById", "Tail")
        })
        {
            var help = await RequestAsync(session, InDraft(arguments), editor: true);
            var set = Assert.Single(help!.Signatures);
            Assert.Equal(setName, set.Name);
            Assert.Equal(active, set.ActiveParameter);
        }

        foreach (var arguments in new[] { "-^", "-Unknown value ^", "@values ^" })
        {
            var help = await RequestAsync(session, InDraft(arguments), editor: true);
            Assert.Equal(2, help!.Signatures.Count);
            Assert.All(help.Signatures, set => Assert.Null(set.ActiveParameter));
        }

        foreach (var arguments in new[] { "-Id 42 -Name x^", "-Name x -Label y^", "-Id 42 one two^" })
        {
            Assert.Null(await RequestAsync(session, InDraft(arguments), editor: true));
        }

        Assert.Null(await RequestAsync(session, InDraft("-Name ^")));
        var live = await RequestAsync(session, command + " ^", editor: true);
        Assert.Null(live);
        await RunAsync(session, DefineTarget);
        live = await HelpAsync(session, command + " ^");
        foreach (var draftSet in initial.Signatures)
        {
            var liveSet = Assert.Single(live.Signatures, set => set.Name == draftSet.Name);
            Assert.Equal(liveSet.IsDefault, draftSet.IsDefault);
            Assert.Equal(liveSet.Parameters.Where(parameter => draftSet.Parameters.Any(draft => draft.Name == parameter.Name)),
                draftSet.Parameters);
        }
    }

    [Fact]
    public async Task EditorUsesPerSetMetadataOverridesWithoutInventingPositions()
    {
        await using var session = new PowerShellSession("draft-signature-per-set");
        const string definition = """
            function Get-PsaDraft {
                [CmdletBinding(PositionalBinding = $false, DefaultParameterSetName = "Second")]
                param(
                    [Parameter(Mandatory, ValueFromPipeline)]
                    [Parameter(ParameterSetName = 'First', Mandatory = $false, Position = 4,
                        ValueFromPipeline = $false, ValueFromPipelineByPropertyName = $true)]
                    [string]$Value,
                    [Parameter(ParameterSetName = 'First')][switch]$First,
                    [Parameter(ParameterSetName = 'Second')][switch]$Second,
                    [int]$Extra
                )
            }
            """;
        async Task<CommandSignatureHelp?> Request(string arguments) =>
            await RequestAsync(session, definition + "\nGet-PsaDraft " + arguments, editor: true);

        var help = Assert.IsType<CommandSignatureHelp>(await Request("^"));
        Assert.Equal(2, help.Signatures.Count);
        Assert.Equal("Second", help.Signatures[help.SelectedIndex].Name);
        var first = Assert.Single(help.Signatures, set => set.Name == "First");
        Assert.Contains(new CommandSignatureParameter("Value", "String", false, 4, true), first.Parameters);
        var second = Assert.Single(help.Signatures, set => set.Name == "Second");
        Assert.Contains(new CommandSignatureParameter("Value", "String", true, null, true), second.Parameters);
        Assert.Null(second.ActiveParameter);
        Assert.All(help.Signatures, set => Assert.Null(Assert.Single(set.Parameters, p => p.Name == "Extra").Position));
        var positional = Assert.Single((await Request("ex^ample"))!.Signatures);
        Assert.Equal("First", positional.Name);
        Assert.Equal("Value", positional.ActiveParameter);
        Assert.Null(await Request("-Second ex^ample"));
    }

    [Theory]
    [InlineData("param([Parameter(Mandatory)]$Value, [switch]$Flag)", 0)]
    [InlineData("[CmdletBinding()] param($Value, [switch]$Flag)", 0)]
    [InlineData("[CmdletBinding(PositionalBinding = $false)] param($Value, [switch]$Flag)", null)]
    [InlineData("param([Parameter(Position = 2)][switch]$Flag, $Value)", null)]
    [InlineData("param([Parameter(ParameterSetName = 'Only')]$Value, [switch]$Flag)", null)]
    public async Task EditorInfersPositionsOnlyWhenPowerShellWould(string body, int? position)
    {
        await using var session = new PowerShellSession("draft-signature-inferred-positions");
        var definition = $"function Get-PsaDraft {{ {body} }}";
        var help = Assert.IsType<CommandSignatureHelp>(
            await RequestAsync(session, definition + "\nGet-PsaDraft ^", editor: true));
        var set = Assert.Single(help.Signatures);
        Assert.Equal(position, Assert.Single(set.Parameters, parameter => parameter.Name == "Value").Position);
        await RunAsync(session, definition);
        var live = Assert.Single((await HelpAsync(session, "Get-PsaDraft ^")).Signatures);
        Assert.Equal(live.ActiveParameter, set.ActiveParameter);
        Assert.Equal(live.Parameters.Where(parameter => parameter.Name is "Value" or "Flag").OrderBy(parameter => parameter.Name),
            set.Parameters.OrderBy(parameter => parameter.Name));
    }

    [Fact]
    public async Task EditorDoesNotHighlightAmbiguousAliasesOrCommonParameterPrefixes()
    {
        await using var session = new PowerShellSession("draft-signature-ambiguous");
        const string definition = """
            function Get-PsaDraft {
                [CmdletBinding()]
                param([Alias('Label', 'Title', 'Warn')][string]$Name, [string]$Language, [string]$VerboseLabel)
            }
            """;
        foreach (var (arguments, expected) in new (string, string?)[]
        {
            ("-La^ value", null),
            ("-Verb^ value", null),
            ("-War^ value", null),
            ("-Warn^ value", "Name"),
            ("-La^bel value", "Name"),
            ("-Tit^ value", "Name"),
            ("-Verbosel^ value", "VerboseLabel"),
            ("-Verbose -Name ^", "Name")
        })
        {
            var help = await RequestAsync(session, definition + "\nGet-PsaDraft " + arguments, editor: true);
            Assert.Equal(expected, Assert.Single(help!.Signatures).ActiveParameter);
        }
    }

    [Fact]
    public async Task DraftResolutionDoesNotOverrideLiveAliasesOrFollowThemIntoTheDraft()
    {
        await using var session = new PowerShellSession("draft-signature-aliases");
        await RunAsync(session, """
            function Get-PsaLiveTarget { param([string]$LiveName) }
            Set-Alias Get-PsaDraft Get-PsaLiveTarget
            Set-Alias Get-PsaDraftChain Get-PsaDraft
            Set-Alias Get-PsaDraftMissing Get-PsaDraftUnloaded
            Set-Alias Get-PsaCycle Get-PsaCycleEnd
            Set-Alias Get-PsaCycleEnd Get-PsaCycle
            """);
        const string definition = "function Get-PsaDraft { param([int]$DraftName) }\n";
        foreach (var name in new[] { "Get-PsaDraft", "Get-PsaDraftChain" })
        {
            var help = await RequestAsync(session, definition + name + " -LiveName ^", editor: true);
            Assert.Equal(CommandSignatureSource.Runspace, help!.Source);
            Assert.Equal("Get-PsaLiveTarget", help.CommandName);
            Assert.Equal("LiveName", Assert.Single(help.Signatures).ActiveParameter);
        }

        Assert.Null(await RequestAsync(session,
            "function Get-PsaDraftUnloaded {}\nGet-PsaDraftMissing ^", editor: true));
        Assert.Null(await RequestAsync(session,
            "function Get-PsaDraftMissing {}\nGet-PsaDraftMissing ^", editor: true));
        Assert.Null(await RequestAsync(session, "function Get-PsaCycle {}\nGet-PsaCycle ^", editor: true));
    }

    [Theory]
    [InlineData("Get-PsaDraft ^\nfunction Get-PsaDraft {}")]
    [InlineData("function Get-PsaDraft {}\nfunction GET-PSADRAFT {}\nGet-PsaDraft ^")]
    [InlineData("function Get-PsaDraft {}\nif ($true) { function Get-PsaDraft {} }; Get-PsaDraft ^")]
    [InlineData("function Get-PsaDraft {}; function script:Get-PsaDraft {}; Get-PsaDraft ^")]
    [InlineData("function Outer { function Get-PsaDraft {} }; Get-PsaDraft ^")]
    [InlineData("if ($true) { function Get-PsaDraft {} }; Get-PsaDraft ^")]
    [InlineData("end { Get-PsaDraft ^; function Get-PsaDraft {} }")]
    [InlineData("function Get-PsaDraft {}; & { Get-PsaDraft ^ }")]
    [InlineData("function Get-PsaDraft {}; & 'Get-PsaDraft' ^")]
    [InlineData("function Get-PsaDraft {}; NoSuchModule\\Get-PsaDraft ^")]
    [InlineData("function Get-PsaDra`ft {}; Get-PsaDraft ^")]
    [InlineData("function Get-PsaDraft {}; Get-PsaDra`ft ^")]
    [InlineData("function script:Get-PsaDraft {}; Get-PsaDraft ^")]
    [InlineData("filter Get-PsaDraft {}; Get-PsaDraft ^")]
    [InlineData("function Get-PsaDraft { param($Name, $Name) }; Get-PsaDraft ^")]
    public async Task EditorRejectsDeclarationsAndCallsOutsideTheUnambiguousBareTopLevelCase(string source)
    {
        await using var session = new PowerShellSession("draft-signature-boundaries");
        Assert.Null(await RequestAsync(session, source, editor: true));
    }

    [Theory]
    [InlineData("param([PsaUnknown()][string]$Name)")]
    [InlineData("param([ValidateScript({ throw 'do not invoke' })]$Name)")]
    [InlineData("param([PsaUnknown]$Name)")]
    [InlineData("param([System.String, PsaAbsentAssembly]$Name)")]
    [InlineData("param($Name = $(++$global:psaDraftEffects))")]
    [InlineData("param($Name = \"$($global:psaDraftEffects++)\")")]
    [InlineData("param($Name) dynamicparam { ++$global:psaDraftEffects }")]
    [InlineData("[System.Management.Automation.CmdletBinding()] param($Name)")]
    [InlineData("[CmdletBinding(SupportsShouldProcess)] param($Name)")]
    [InlineData("[CmdletBinding(PositionalBinding = 1)] param($Name)")]
    [InlineData("[CmdletBinding(DefaultParameterSetName = \"$($global:psaDraftEffects++)\")] param($Name)")]
    [InlineData("[CmdletBinding(DefaultParameterSetName = 'Missing')] param([Parameter(ParameterSetName = 'Actual')]$Name)")]
    [InlineData("param([System.Management.Automation.Parameter()]$Name)")]
    [InlineData("param([Parameter(Position = '0')]$Name)")]
    [InlineData("param([Parameter(ValueFromRemainingArguments)]$Name)")]
    [InlineData("param([Parameter(Mandatory, Mandatory = $false)]$Name)")]
    [InlineData("param([Parameter(ParameterSetName = 'One')][Parameter(ParameterSetName = 'One')]$Name)")]
    [InlineData("param([Parameter(ParameterSetName = 'One')]$Name, [Parameter(ParameterSetName = 'one')]$Other)")]
    [InlineData("param([Parameter(Position = 0)]$Name, [Parameter(Position = 0, ParameterSetName = 'Other')]$Other)")]
    [InlineData("param([Alias(\"$($global:psaDraftEffects++)\")]$Name)")]
    [InlineData("param([Alias('Other')]$Name, $Other)")]
    [InlineData("param([Parameter()][Alias('vb')]$Name)")]
    public async Task UnsupportedMetadataIsNotEvaluatedOrOfferedAsDraftSyntax(string body)
    {
        await using var session = new PowerShellSession("draft-signature-unsafe");
        await RunAsync(session, "$global:psaDraftEffects = 0");
        var source = $"function Get-PsaDraft {{ {body} }}; Get-PsaDraft -Name ^";
        Assert.Null(await RequestAsync(session, source, editor: true));
        await RunAsync(session, "function Get-PsaDraft { param([string]$LiveName) }");
        var fallback = Assert.IsType<CommandSignatureHelp>(await RequestAsync(session, source, editor: true));
        Assert.Equal(CommandSignatureSource.Runspace, fallback.Source);
        Assert.Equal("LiveName", Assert.Single(Assert.Single(fallback.Signatures).Parameters).Name);
        await RunAsync(session, "if ($global:psaDraftEffects -ne 0) { throw 'Draft metadata was evaluated' }");
    }

    [Fact]
    public async Task ASecondDefinitionAfterTheCallDoesNotCountAsPreceding()
    {
        await using var session = new PowerShellSession("draft-signature-preceding");
        var help = await RequestAsync(session, """
            function Get-PsaDraft { param($First) }
            Get-PsaDraft -First ^
            function Get-PsaDraft { param($Second) }
            """, editor: true);
        Assert.Equal("First", Assert.Single(help!.Signatures).ActiveParameter);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditorDoesNotImportAnExistingModuleDuringParserDiscovery(bool nested)
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-draft-signature-");
        try
        {
            var module = Path.Combine(directory.FullName, "PsaDraftDiscovery.psm1");
            var marker = Path.Combine(directory.FullName, "imported");
            static string Quote(string path) => "'" + path.Replace("'", "''", StringComparison.Ordinal) + "'";
            await File.WriteAllTextAsync(module, $"[System.IO.File]::WriteAllText({Quote(marker)}, 'imported')", token);

            await using var session = new PowerShellSession("draft-signature-parser-discovery");
            var source = "function Get-PsaDraft {}; Get-PsaDraft ^";
            var draft = $"using <# separator #> module {Quote(module)}\n" + (nested ? "function Outer { " + source + " }" : source);
            Assert.Null(await RequestAsync(session, draft, editor: true));
            Assert.False(File.Exists(marker));
            await RunAsync(session, "if (Get-Module PsaDraftDiscovery) { throw 'The draft imported a module' }");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task UsesLiveRunspaceMetadataAndFollowsAliasesAndModuleQualification()
    {
        await using var origin = new PowerShellSession("signature-origin");
        await using var other = new PowerShellSession("signature-other");
        await RunAsync(origin, """
            Import-Module Microsoft.PowerShell.Management, Microsoft.PowerShell.Utility
            New-Module -Name PsaSignatureModule -ScriptBlock {
                function Invoke-PsaSignature { param([int]$ModuleOnly) }
                Export-ModuleMember -Function Invoke-PsaSignature
            } | Import-Module
            """ + "\n" + DefineTarget + "\n" + """
            Set-Alias psa-sign Invoke-PsaSignature
            Set-Alias psa-sign-chain psa-sign
            """);

        var help = await HelpAsync(origin, "PSA-SIGN-CHAIN ^");
        Assert.Equal("Invoke-PsaSignature", help.CommandName);
        Assert.Equal("PSA-SIGN-CHAIN", help.InvocationName);
        Assert.Null(help.ModuleName);
        Assert.Equal(2, help.Signatures.Count);
        var selected = help.Signatures[help.SelectedIndex];
        Assert.True(selected.IsDefault);
        Assert.Equal("ByName", selected.Name);
        Assert.Equal("Name", selected.ActiveParameter);
        Assert.Contains("Invoke-PsaSignature [-Name] <String>", selected.Syntax, StringComparison.Ordinal);
        Assert.Contains(new CommandSignatureParameter("Name", "String", true, 0, true), selected.Parameters);
        Assert.Contains(new CommandSignatureParameter("Tail", "String[]", false, 2, false), selected.Parameters);
        Assert.Contains(new CommandSignatureParameter("Flag", "SwitchParameter", false, null, false), selected.Parameters);
        Assert.Contains(new CommandSignatureParameter("Id", "Int32", true, 0, true),
            Assert.Single(help.Signatures, set => set.Name == "ById").Parameters);
        Assert.Null(await RequestAsync(other, "psa-sign-chain ^"));

        var qualified = await HelpAsync(origin, "& 'PsaSignatureModule\\Invoke-PsaSignature' -ModuleOnly:^");
        Assert.Equal("PsaSignatureModule", qualified.ModuleName);
        Assert.Equal("PsaSignatureModule\\Invoke-PsaSignature", qualified.InvocationName);
        Assert.Equal("ModuleOnly", Assert.Single(qualified.Signatures).ActiveParameter);

        await RunAsync(origin, "Set-Alias psa-sign-chain Write-Output");
        Assert.Equal("Write-Output", (await HelpAsync(origin, "psa-sign-chain ^")).CommandName);
        var native = await HelpAsync(origin, "Microsoft.PowerShell.Management\\Get-Process -Id ^");
        Assert.Equal("Microsoft.PowerShell.Management", native.ModuleName);
        Assert.NotEmpty(native.Signatures);
        Assert.All(native.Signatures, set => Assert.Equal("Id", set.ActiveParameter));
    }

    [Fact]
    public async Task InfersOnlyCompatibleStaticNamedAndPositionalBindings()
    {
        await using var session = new PowerShellSession("signature-bindings");
        await RunAsync(session, DefineTarget);

        foreach (var text in new[]
        {
            "Invoke-PsaSignature -La^bel example",
            "Invoke-PsaSignature -Lab:^example",
            "Invoke-PsaSignature -Na exa^mple",
            "Invoke-PsaSignature -Name ^",
            "Invoke-PsaSignature -Name ^ -Flag"
        })
        {
            Assert.Equal("Name", Assert.Single((await HelpAsync(session, text)).Signatures).ActiveParameter);
        }

        foreach (var text in new[]
        {
            "Invoke-PsaSignature first^ -Name value",
            "Invoke-PsaSignature -Name value -Flag extra^",
            "Invoke-PsaSignature -Name value -Flag:$true ^",
            "Invoke-PsaSignature -Name value -Flag extra,^",
            "Invoke-PsaSignature -Name value -Flag extra, ^",
            "Invoke-PsaSignature -Name value -- -Id^"
        })
        {
            Assert.Equal("Tail", Assert.Single((await HelpAsync(session, text)).Signatures).ActiveParameter);
        }

        Assert.Equal("Tail", Assert.Single((await HelpAsync(session,
            "Invoke-PsaSignature -Name value -Tail value,\r\n ^")).Signatures).ActiveParameter);
        Assert.Equal("Tail", Assert.Single((await HelpAsync(session,
            "Invoke-PsaSignature -Name value -Tail:value, ^")).Signatures).ActiveParameter);

        var positional = await HelpAsync(session, "Invoke-PsaSignature anything^");
        Assert.Equal(2, positional.Signatures.Count);
        Assert.Equal(new[] { "Id", "Name" }, positional.Signatures.Select(set => set.ActiveParameter).Order());

        foreach (var text in new[]
        {
            "Invoke-PsaSignature @values ^",
            "Invoke-PsaSignature -Unknown value ^",
            "Invoke-PsaSignature -^",
            "Invoke-PsaSignature --^",
            "Invoke-PsaSignature -Error^"
        })
        {
            Assert.All((await HelpAsync(session, text)).Signatures, set => Assert.Null(set.ActiveParameter));
        }

        Assert.Null(await RequestAsync(session, "Invoke-PsaSignature -Name thing -Id 2^"));
        Assert.Null(await RequestAsync(session, "Invoke-PsaSignature -Name thing -Label again^"));
        Assert.Null(await RequestAsync(session, "Invoke-PsaSignature -Name thing one two^"));
    }

    [Fact]
    public async Task AllowsABriefHandoffFromBackgroundCompletion()
    {
        using var barrier = new PipelineTestBarrier();
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("signature-handoff");
        await RunAsync(session, $$"""
            function Invoke-PsaHandoff { param($Choice) }
            Register-ArgumentCompleter -CommandName Invoke-PsaHandoff -ParameterName Choice -ScriptBlock {
                {{barrier.WaitScript}}
                'PsaChoice'
            }
            """);

        const string draft = "Invoke-PsaHandoff -Choice Psa";
        var completion = session.CompleteAsync(draft, draft.Length, token);
        Task<CommandSignatureHelp?> signature;
        try
        {
            await barrier.WaitUntilReachedAsync(token);
            signature = RequestAsync(session, draft + "^");
            Assert.False(signature.IsCompleted);
        }
        finally
        {
            barrier.Release();
            Assert.Contains(await completion, item => item.CompletionText == "PsaChoice");
        }

        var result = await signature.WaitAsync(TimeSpan.FromSeconds(2), token);
        Assert.NotNull(result);
        Assert.Equal("Choice", Assert.Single(result.Signatures).ActiveParameter);
    }

    [Fact]
    public async Task UsesInnermostCommandAndDoesNotCrossStatementOrExpressionBoundaries()
    {
        await using var session = new PowerShellSession("signature-caret");
        Assert.Null(await RequestAsync(session, "Microsoft.PowerShell.Management\\Get-Process ^"));
        await RunAsync(session, "Import-Module Microsoft.PowerShell.Management, Microsoft.PowerShell.Utility");
        foreach (var source in new[]
        {
            "Write-Output (Get-Process -Id ^)",
            "Write-Output \"$(Get-Process -Id ^)\"",
            "Write-Output { Get-Process -Id ^ }",
            "Write-Output 1 | Get-Process -Id^",
            "Write-Output 1; Get-Process -Id ^",
            "Write-Output 1; Get-Process -Id `\r\n ^",
            "Write-Output (Get-Process -Id ^",
            "# using the runspace\nusing namespace System\nGet-Process -Id ^",
            "\"using a string\"; Get-Process -Id ^"
        })
        {
            var help = await HelpAsync(session, source);
            Assert.Equal("Get-Process", help.CommandName);
            Assert.NotEmpty(help.Signatures);
            Assert.All(help.Signatures, set => Assert.Equal("Id", set.ActiveParameter));
        }

        foreach (var source in new[]
        {
            "Write-Output { Get-Process; ^ }",
            "Write-Output $(Get-Process | ^)",
            "Write-Output $(Get-PsaUnknown ^)",
            "Get-Process | ^",
            "Get-Process; ^",
            "Get-Process\r\n ^",
            "Get-Process # -Id ^",
            "Get-Process > out^",
            "Get-Process --% -Id^",
            "& $command -Name ^",
            ". ./Get-Process.ps1 -Name ^",
            "using <# probe #> module PsaAbsent\nGet-Process ^",
            "using `\nmodule PsaAbsent\nGet-Process ^",
            "configuration PsaNeverLoad {}\nGet-Process ^"
        })
        {
            Assert.Null(await RequestAsync(session, source));
        }

        Assert.Equal("Write-Output", (await HelpAsync(session, "Write-Output (Get-Process)^")).CommandName);
    }

    [Fact]
    public async Task NeverExecutesDraftArgumentsDynamicParametersOrUserAttributes()
    {
        await using var session = new PowerShellSession("signature-static-only");
        await RunAsync(session, """
            $global:psaSignatureEffects = 0
            function Get-PsaDynamic {
                [CmdletBinding()]
                param(
                    [ValidateScript({ $global:psaSignatureEffects++; $true })]
                    [string]$StaticName = $( $global:psaSignatureEffects++; 'default' )
                )
                dynamicparam { $global:psaSignatureEffects++; throw 'dynamic' }
                end { $global:psaSignatureEffects++; throw 'body' }
            }
            class PsaSignatureAttribute : System.Management.Automation.ArgumentTransformationAttribute {
                PsaSignatureAttribute() { $global:psaSignatureEffects++ }
                [object] Transform([System.Management.Automation.EngineIntrinsics]$engine, [object]$inputData) {
                    $global:psaSignatureEffects++
                    return $inputData
                }
            }
            function Get-PsaCustomAttribute { param([PsaSignature()][string]$Name) }
            function Get-Command { throw 'command discovery must not invoke this shadow' }
            Set-Alias psa-cycle-a psa-cycle-b
            Set-Alias psa-cycle-b psa-cycle-a
            Set-Alias psa-external './workspace.ps1'
            """);

        var help = await HelpAsync(session, "Get-PsaDynamic -StaticName ^$($global:psaSignatureEffects++; 'draft')");
        Assert.Equal("StaticName", Assert.Single(help.Signatures).ActiveParameter);
        Assert.Null(await RequestAsync(session, "Get-PsaCustomAttribute ^"));
        Assert.Null(await RequestAsync(session, "psa-cycle-a ^"));
        Assert.Null(await RequestAsync(session, "psa-external ^"));
        Assert.Null(await RequestAsync(session, "NoSuchModule\\Get-Process ^"));
        await RunAsync(session, "if ($global:psaSignatureEffects -ne 0) { throw 'metadata discovery executed code' }");
    }

    [Fact]
    public async Task DoesNotWaitBehindRunningOrDebugStoppedExecutionAndHonorsLifetime()
    {
        const string draft = "function Get-PsaDraft { param([string]$Name) }; Get-PsaDraft -Name ^";
        using var barrier = new PipelineTestBarrier();
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("signature-busy");
        var events = await session.ExecuteAsync(new ExecutionRequest(barrier.WaitScript), token);
        try
        {
            await barrier.WaitUntilReachedAsync(token);
            Assert.Null(await RequestAsync(session, "Get-Process ^").WaitAsync(TimeSpan.FromSeconds(2), token));
            Assert.Null(await RequestAsync(session, draft, editor: true).WaitAsync(TimeSpan.FromSeconds(2), token));
            Assert.False(events.Completion.IsCompleted);
        }
        finally
        {
            barrier.Release();
            await DrainAsync(events, token);
        }

        var path = PausedCompletionFixture.Path;
        Assert.NotNull(await session.ToggleLineBreakpointAsync(path, PausedCompletionFixture.Line, cancellationToken: token));
        events = await session.ExecuteAsync(
            new ExecutionRequest($"& '{path.Replace("'", "''", StringComparison.Ordinal)}'", ExecutionKind.File, SourcePath: path), token);
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(10));
            DebuggerStoppedEvent? stopped = null;
            await foreach (var item in events.ReadAllAsync(deadline.Token))
            {
                if (item is DebuggerStoppedEvent stop)
                {
                    stopped = stop;
                    break;
                }
            }

            Assert.NotNull(stopped);
            Assert.Null(await RequestAsync(session, "Get-Process ^").WaitAsync(TimeSpan.FromSeconds(2), token));
            Assert.Null(await RequestAsync(session, draft, editor: true).WaitAsync(TimeSpan.FromSeconds(2), token));
            Assert.False(events.Completion.IsCompleted);
        }
        finally
        {
            await session.StopAsync(token);
            await DrainAsync(events, token);
        }

        Assert.NotNull(await RequestAsync(session, "Get-Command ^"));
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            session.GetCommandSignatureHelpAsync("Get-Process", 11, canceled.Token));
        await session.DisposeAsync();
        Assert.Null(await RequestAsync(session, "Get-Process ^"));
    }

    private static async Task<CommandSignatureHelp> HelpAsync(PowerShellSession session, string source)
    {
        var help = await RequestAsync(session, source);
        Assert.True(help is not null, $"No signature help at the marked caret: {source}");
        return help;
    }

    private static Task<CommandSignatureHelp?> RequestAsync(PowerShellSession session, string source, bool editor = false)
    {
        var caret = source.IndexOf('^');
        var text = source.Remove(caret, 1);
        var cancellationToken = TestContext.Current.CancellationToken;
        return editor
            ? session.GetEditorCommandSignatureHelpAsync(text, caret, cancellationToken)
            : session.GetCommandSignatureHelpAsync(text, caret, cancellationToken);
    }

    private static async Task RunAsync(PowerShellSession session, string script)
    {
        var token = TestContext.Current.CancellationToken;
        var events = await session.ExecuteAsync(new ExecutionRequest(script), token);
        await DrainAsync(events, token);
    }

    private static async Task DrainAsync(ChannelReader<SessionEvent> events, CancellationToken token)
    {
        await foreach (var item in events.ReadAllAsync(token))
        {
            if (item is ExecutionCompletedEvent completed)
            {
                Assert.Empty(completed.Summary.Errors);
            }
        }
    }
}
