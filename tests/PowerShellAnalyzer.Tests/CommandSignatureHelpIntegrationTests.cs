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
    [InlineData("end { function Get-PsaDraft {}; Get-PsaDraft ^ }")]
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
    public async Task UnsupportedMetadataIsNotEvaluatedOrOfferedAsDraftSyntax(string body)
    {
        await using var session = new PowerShellSession("draft-signature-unsafe");
        await RunAsync(session, "$global:psaDraftEffects = 0");
        Assert.Null(await RequestAsync(session, $"function Get-PsaDraft {{ {body} }}; Get-PsaDraft -Name ^", editor: true));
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

    [Fact]
    public async Task EditorDoesNotImportAnExistingModuleDuringParserDiscovery()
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
            var draft = $"using <# separator #> module {Quote(module)}\nfunction Get-PsaDraft {{}}; Get-PsaDraft ^";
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
