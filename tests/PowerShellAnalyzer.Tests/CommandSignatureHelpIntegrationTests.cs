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
        using var barrier = new PipelineTestBarrier();
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("signature-busy");
        var events = await session.ExecuteAsync(new ExecutionRequest(barrier.WaitScript), token);
        try
        {
            await barrier.WaitUntilReachedAsync(token);
            Assert.Null(await RequestAsync(session, "Get-Process ^").WaitAsync(TimeSpan.FromSeconds(2), token));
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

    private static Task<CommandSignatureHelp?> RequestAsync(PowerShellSession session, string source)
    {
        var caret = source.IndexOf('^');
        return session.GetCommandSignatureHelpAsync(source.Remove(caret, 1), caret, TestContext.Current.CancellationToken);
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
