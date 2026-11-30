using System.Management.Automation;
using System.Management.Automation.Language;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class CommandHoverIntegrationTests
{
    private const string Synopsis = "Shows local hover documentation without running the command.";
    private const string Definition = """
        # .SYNOPSIS
        # Shows local hover documentation without running the command.
        function Get-PsaHover {
            [CmdletBinding()]
            param($Label)
            dynamicparam { $global:psaHoverEffects++; throw 'dynamic parameter evaluation' }
            process { $global:psaHoverEffects++; throw 'target invocation' }
        }
        """;

    [Fact]
    public async Task UsesOnlyLiteralCommandTokensAndAuthoredHelpFromTheLiveRunspace()
    {
        await using var session = new PowerShellSession("hover");
        await RunAsync(session, Definition + """

            $global:psaHoverEffects = 0
            Set-Alias psa-hover Get-PsaHover
            Set-Alias psa-hover-chain psa-hover
            Set-Alias psa-hover-cycle-a psa-hover-cycle-b
            Set-Alias psa-hover-cycle-b psa-hover-cycle-a
            function Get-PsaNoSynopsis { 'no help' }
            function Get-Help { $global:psaHoverEffects++; throw 'help pipeline invoked' }
            $hook = [System.EventHandler[System.Management.Automation.CommandLookupEventArgs]]{
                param($sender, $lookup)
                if ($lookup.CommandName -match 'PsaHover|psa-hover') { $global:psaHoverEffects++ }
            }
            $ExecutionContext.InvokeCommand.PreCommandLookupAction = $hook
            $ExecutionContext.InvokeCommand.PostCommandLookupAction = $hook
            $ExecutionContext.InvokeCommand.CommandNotFoundAction = $hook
            """);

        foreach (var marked in new[]
        {
            "^GET-PSAHOVER -Label $($global:psaHoverEffects++)",
            "Get-PsaHove^r -Label value",
            "$null | psa-hover-^chain",
            "if ($true) { psa-^hover }",
            "& 'Get-Psa^Hover' -Label value",
            ". 'Get-Psa^Hover'",
            Definition.Replace(Synopsis, "Draft documentation") + "\n$global:psaHoverEffects++; Get-Psa^Hover"
        })
        {
            Assert.Equal(Synopsis, await HoverAsync(session, marked));
        }

        foreach (var marked in new[]
        {
            "Get-PsaHover^ -Label value", "Get-PsaHover -La^bel value", "Get-PsaHover -Label val^ue",
            "Get-PsaHover ^| Out-Null", "Get-PsaHover # Get-Psa^Hover", "# Get-Psa^Hover",
            "'Get-Psa^Hover'", "Write-Output Get-Psa^Hover", "$Get-Psa^Hover", "[string]::Emp^ty",
            "& $Get-Psa^Hover", "^& 'Get-PsaHover'", "^. 'Get-PsaHover'", ". './Get-Psa^Hover.ps1'", "Get-PsaHover     ^",
            "function Get-Psa^Hover {}", "Get-Psa^NoSynopsis", "psa-hover-cycle-^a",
            Definition.Replace("Get-PsaHover", "Get-PsaDraftOnly") + "\nGet-Psa^DraftOnly"
        })
        {
            Assert.Null(await HoverAsync(session, marked));
        }

        await RunAsync(session, "if ($global:psaHoverEffects -ne 0) { throw 'Hover ran PowerShell code' }");
        await using var otherSession = new PowerShellSession("another-hover");
        Assert.Null(await HoverAsync(otherSession, "Get-Psa^Hover"));
    }

    [Fact]
    public async Task ReadsLocalMamlForLoadedCmdletsAndFunctionsWithoutAutoloading()
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory("psa-hover-module-");
        var module = directory.CreateSubdirectory("PsaHoverModule");
        var marker = Path.Combine(module.FullName, "imported");
        var modulePath = Path.Combine(module.FullName, "PsaHoverModule.psm1");
        var oldModulePath = Environment.GetEnvironmentVariable("PSModulePath");
        try
        {
            await File.WriteAllTextAsync(modulePath, $$"""
                [IO.File]::WriteAllText('{{Escape(marker)}}', 'imported')
                function Get-PsaMamlFunction {
                    # .EXTERNALHELP PsaHoverModule-Help.xml
                    throw 'must not invoke the function'
                }
                function Get-PsaMissingHelp { throw 'must not invoke the function' }
                """, token);
            var culture = module.CreateSubdirectory("en-US");
            await File.WriteAllTextAsync(Path.Combine(culture.FullName, "PsaHoverModule-Help.xml"),
                Maml("Get-PsaMamlFunction"), token);

            var binaryModulePath = Path.Combine(module.FullName, "PsaHoverBinary.psd1");
            await File.WriteAllTextAsync(binaryModulePath, $$"""
                @{ ModuleVersion = '1.0'; RootModule = '{{Escape(typeof(GetPsaHoverMamlCmdlet).Assembly.Location)}}'
                   CmdletsToExport = @('Get-PsaMamlCmdlet'); FunctionsToExport = @(); AliasesToExport = @() }
                """, token);
            await File.WriteAllTextAsync(Path.Combine(culture.FullName, "PsaHoverBinary-Help.xml"),
                Maml("Get-PsaMamlCmdlet"), token);

            await using var session = new PowerShellSession("hover-local-maml");
            await RunAsync(session, $$"""
                $env:PSModulePath = '{{Escape(directory.FullName)}}' + [IO.Path]::PathSeparator + $env:PSModulePath
                if (-not (Get-Module -ListAvailable PsaHoverModule)) { throw 'Autoload fixture is not discoverable' }
                Set-Alias psa-unloaded PsaHoverModule\Get-PsaMamlFunction
                """);
            Assert.Null(await HoverAsync(session, "Get-Psa^MamlFunction"));
            Assert.Null(await HoverAsync(session, "PsaHoverModule\\Get-Psa^MamlFunction"));
            Assert.Null(await HoverAsync(session, "psa-un^loaded"));
            Assert.Null(await HoverAsync(session, $"using <# ignored #> module '{Escape(modulePath)}'\nGet-Psa^MamlFunction"));
            Assert.False(File.Exists(marker));

            await RunAsync(session, $"Import-Module '{Escape(modulePath)}'; Import-Module '{Escape(binaryModulePath)}'");
            Assert.True(File.Exists(marker));
            Assert.Equal(Synopsis, await HoverAsync(session, "PsaHoverModule\\Get-Psa^MamlFunction"));
            Assert.Equal(Synopsis, await HoverAsync(session, "psa-un^loaded"));
            Assert.Equal(Synopsis, await HoverAsync(session, "PsaHoverBinary\\Get-Psa^MamlCmdlet"));
            Assert.Null(await HoverAsync(session, "Get-Psa^MissingHelp"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PSModulePath", oldModulePath);
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ParserNeverReachesAssemblyResolutionElsewhereInTheDraft()
    {
        await using var session = new PowerShellSession("hover-parser");
        await RunAsync(session, Definition);
        var prefix = $"PsaAbsentHoverAssembly{Guid.NewGuid():N}";
        var callbacks = 0;
        Assembly? Resolve(AssemblyLoadContext _, AssemblyName assembly)
        {
            if (assembly.Name?.StartsWith(prefix, StringComparison.Ordinal) == true)
            {
                Interlocked.Increment(ref callbacks);
            }
            return null;
        }

        var context = AssemblyLoadContext.GetLoadContext(typeof(Parser).Assembly)!;
        context.Resolving += Resolve;
        try
        {
            _ = Parser.ParseInput($"[PsaAbsent.Type, {prefix}Control]", out _, out _);
            Assert.True(Interlocked.Exchange(ref callbacks, 0) > 0);
            Assert.Null(await HoverAsync(session, $"Get-Psa^Hover; [PsaAbsent.Type, {prefix}Draft]"));
            Assert.Equal(0, Volatile.Read(ref callbacks));
            Assert.Equal(Synopsis, await HoverAsync(session, "Get-Psa^Hover"));
        }
        finally
        {
            context.Resolving -= Resolve;
        }
    }

    [Fact]
    public async Task ReturnsWithoutWaitingForRunningOrStoppedPipelines()
    {
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("hover-busy");
        await RunAsync(session, Definition);
        var running = await session.ExecuteAsync(new ExecutionRequest("'started'; Start-Sleep -Seconds 30"), token);
        try
        {
            await ReadUntilAsync<OutputReceivedEvent>(running, token);
            Assert.Null(await HoverAsync(session, "Get-Psa^Hover").WaitAsync(TimeSpan.FromSeconds(2), token));
        }
        finally
        {
            await session.StopAsync(token);
            await foreach (var _ in running.ReadAllAsync(token)) { }
        }

        var stopped = await session.ExecuteAsync(new ExecutionRequest(PausedSignatureHelpIntegrationTests.ScriptPath,
            ExecutionKind.File, SourcePath: PausedSignatureHelpIntegrationTests.ScriptPath, StepAtEntry: true), token);
        try
        {
            await ReadUntilAsync<DebuggerStoppedEvent>(stopped, token);
            Assert.Null(await HoverAsync(session, "Get-Psa^Hover").WaitAsync(TimeSpan.FromSeconds(2), token));
        }
        finally
        {
            await session.StopAsync(token);
            await foreach (var _ in stopped.ReadAllAsync(token)) { }
        }
        Assert.Equal(Synopsis, await HoverAsync(session, "Get-Psa^Hover"));
    }

    private static string Maml(string name) => $$"""
        <helpItems schema="maml" xmlns="http://msh" xmlns:maml="http://schemas.microsoft.com/maml/2004/10"
                   xmlns:command="http://schemas.microsoft.com/maml/dev/command/2004/10">
          <command:command>
            <command:details><command:name>{{name}}</command:name>
              <maml:description><maml:para>{{Synopsis}}</maml:para></maml:description>
            </command:details>
            <maml:description><maml:para>Not the synopsis.</maml:para></maml:description>
          </command:command>
        </helpItems>
        """;

    private static string Escape(string path) => path.Replace("'", "''", StringComparison.Ordinal);

    private static Task<string?> HoverAsync(PowerShellSession session, string marked) =>
        session.GetEditorCommandSynopsisAsync(marked.Replace("^", ""), marked.IndexOf('^'), TestContext.Current.CancellationToken);

    private static async Task RunAsync(PowerShellSession session, string script)
    {
        var token = TestContext.Current.CancellationToken;
        var reader = await session.ExecuteAsync(new ExecutionRequest(script), token);
        await foreach (var item in reader.ReadAllAsync(token))
        {
            if (item is ExecutionCompletedEvent completed)
            {
                Assert.Empty(completed.Summary.Errors);
            }
        }
    }

    private static async Task ReadUntilAsync<T>(ChannelReader<SessionEvent> reader, CancellationToken token) where T : SessionEvent
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await foreach (var item in reader.ReadAllAsync(timeout.Token))
        {
            if (item is T)
            {
                return;
            }
        }
        Assert.Fail($"Pipeline ended before {typeof(T).Name}.");
    }
}

[Cmdlet(VerbsCommon.Get, "PsaMamlCmdlet")]
public sealed class GetPsaHoverMamlCmdlet : PSCmdlet
{
    protected override void ProcessRecord() => throw new InvalidOperationException("Hover must not invoke the cmdlet.");
}
