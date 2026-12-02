using System.Management.Automation.Language;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class PausedSignatureHelpIntegrationTests
{
    internal static readonly string ScriptPath = TestPaths.GetFixturePath("paused-signature-scope.ps1");
    internal const int StopLine = 21;
    internal const string AliasDraft = "psa-frame-signature -LeafId 42";

    [Fact]
    public async Task DotNetSignatureReadsOnlyTheVerifiedActiveStopAndNeverEvaluatesArguments()
    {
        using var timeout = CreateTimeout();
        var token = timeout.Token;
        await using var session = new PowerShellSession("paused-method-signature");
        await RunAsync(session, "$global:psaMethodText = 'north'; $global:psaMethodEffects = 0", token);
        var reader = await StartAsync(session, token);
        var first = await ReadStopAsync(reader, token);
        var draft = "$psaMethodText.Substring($($global:psaMethodEffects++; 1), ";
        var help = Assert.IsType<CommandSignatureHelp>(await DescribeAsync(session, first, draft, token));
        Assert.True(help.IsDotNetMethod);
        Assert.Equal(CommandSignatureSource.DebuggerFrame, help.Source);
        Assert.Equal("length", help.Signatures[help.SelectedIndex].ActiveParameter);
        var literal = Assert.IsType<CommandSignatureHelp>(await DescribeAsync(session, first, "[Math]::Max(17.5, ", token));
        var overload = literal.Signatures[literal.SelectedIndex];
        Assert.Equal(CommandSignatureSource.DebuggerFrame, literal.Source);
        Assert.Equal(("val2", "double"), (overload.ActiveParameter, overload.Parameters[1].TypeName));
        const string interpolation = "\"Station: $($psaMethodText.Substring($($global:psaMethodEffects++; 1), ";
        var nested = Assert.IsType<CommandSignatureHelp>(await DescribeAsync(session, first, interpolation, token));
        Assert.Equal(CommandSignatureSource.DebuggerFrame, nested.Source);
        Assert.Equal(("Substring", "length"), (nested.CommandName, nested.Signatures[nested.SelectedIndex].ActiveParameter));
        Assert.False(reader.TryPeek(out _));
        var witness = await session.TryEvaluatePausedWatchAsync(first.StopId, "$global:psaMethodEffects", 0,
            DebuggerWatchEvaluationMode.Automatic, token);
        Assert.Equal(0, Assert.Single(Assert.IsType<DebuggerWatchResult>(witness).OutputObjects));
        Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, first.StopId, token));
        var second = await ReadStopAsync(reader, token);
        Assert.Null(await DescribeAsync(session, first, draft, token));
        Assert.NotNull(await DescribeAsync(session, second, draft, token));
        Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Stop, second.StopId, token));
        await foreach (var _ in reader.ReadAllAsync(token)) { }
    }

    [Fact]
    public async Task ResolvesLoadedLeafScopeWithoutRunningArgumentsOrImportingCommands()
    {
        using var timeout = CreateTimeout();
        var token = timeout.Token;
        var directory = Directory.CreateTempSubdirectory("psa-paused-signature-");
        var module = directory.CreateSubdirectory("PsaPausedUnloaded");
        var importMarker = Path.Combine(directory.FullName, "imported");
        var moduleFile = Path.Combine(module.FullName, "PsaPausedUnloaded.psm1");
        var oldModulePath = Environment.GetEnvironmentVariable("PSModulePath");
        try
        {
            await File.WriteAllTextAsync(moduleFile, $$"""
                [System.IO.File]::WriteAllText('{{Escape(importMarker)}}', 'imported')
                function Get-PsaPausedUnloaded { param($Name) }
                """, token);
            await using var session = new PowerShellSession("paused-signature");
            await RunAsync(session, $$"""
                Import-Module Microsoft.PowerShell.Management
                $global:psaSignatureEffects = 0
                function Get-PsaDynamicSignature {
                    param($Name)
                    dynamicparam { $global:psaSignatureEffects++; throw 'dynamic metadata evaluated' }
                }
                class PsaPausedSignatureAttribute : System.Management.Automation.ArgumentTransformationAttribute {
                    PsaPausedSignatureAttribute() { $global:psaSignatureEffects++ }
                    [object] Transform([System.Management.Automation.EngineIntrinsics]$engine, [object]$inputData) {
                        $global:psaSignatureEffects++
                        return $inputData
                    }
                }
                function Get-PsaAttributeSignature { param([PsaPausedSignature()][string]$Name) }
                Register-ArgumentCompleter -CommandName Get-PsaFrameSignature -ParameterName LeafId -ScriptBlock {
                    $global:psaSignatureEffects++
                }
                New-Module -Name PsaPausedLoaded {
                    function Get-PsaPausedLoaded { param([string]$ModuleName) }
                    Export-ModuleMember -Function Get-PsaPausedLoaded
                } | Import-Module
                $signatureHook = [System.EventHandler[System.Management.Automation.CommandLookupEventArgs]]{
                    param($sender, $lookup)
                    if ($lookup.CommandName -match 'Get-Psa(FrameSignature|PausedUnloaded|HookControl)') {
                        $global:psaSignatureEffects++
                    }
                }
                $ExecutionContext.InvokeCommand.PreCommandLookupAction = $signatureHook
                $ExecutionContext.InvokeCommand.PostCommandLookupAction = $signatureHook
                $ExecutionContext.InvokeCommand.CommandNotFoundAction = $signatureHook
                function Get-PsaHookControl { 'explicit invocation' }
                function Get-Command { throw 'must not invoke discovery' }
                Set-Alias psa-cycle-one psa-cycle-two
                Set-Alias psa-cycle-two psa-cycle-one
                Set-Alias psa-unloaded PsaPausedUnloaded\Get-PsaPausedUnloaded
                $env:PSModulePath = '{{Escape(directory.FullName)}}' + [IO.Path]::PathSeparator + $env:PSModulePath
                """, token);
            var reader = await StartAsync(session, token);
            var first = await ReadStopAsync(reader, token);
            Assert.Equal("Invoke-PsaSignatureLeaf", first.CallStack[0].FunctionName);
            var help = Assert.IsType<CommandSignatureHelp>(await DescribeAsync(session, first, AliasDraft, token));
            Assert.Equal(CommandSignatureSource.DebuggerFrame, help.Source);
            Assert.Equal("Get-PsaFrameSignature", help.CommandName);
            Assert.Equal("psa-frame-signature", help.InvocationName);
            var selected = Assert.Single(help.Signatures);
            Assert.Equal(("ById", "LeafId"), (selected.Name, selected.ActiveParameter));
            Assert.DoesNotContain(selected.Parameters, parameter => parameter.Name is "CallerOnly" or "ScriptOnly");

            const string argumentDraft = "Get-PsaFrameSignature -LeafName $($global:psaSignatureEffects++; 'draft'); continue";
            var argument = Assert.IsType<CommandSignatureHelp>(await session.GetPausedCommandSignatureHelpAsync(first,
                argumentDraft, argumentDraft.IndexOf("$(", StringComparison.Ordinal) - 1, token));
            Assert.Equal("LeafName", Assert.Single(argument.Signatures).ActiveParameter);
            var native = Assert.IsType<CommandSignatureHelp>(await DescribeAsync(session, first,
                "Microsoft.PowerShell.Management\\Get-Process -Id 42", token));
            Assert.Equal(CommandSignatureSource.DebuggerFrame, native.Source);
            Assert.All(native.Signatures, set => Assert.Equal("Id", set.ActiveParameter));
            var loadedModule = Assert.IsType<CommandSignatureHelp>(await DescribeAsync(session, first,
                "PsaPausedLoaded\\Get-PsaPausedLoaded -ModuleName 'example'", token));
            Assert.Equal("PsaPausedLoaded", loadedModule.ModuleName);
            Assert.Equal("ModuleName", Assert.Single(loadedModule.Signatures).ActiveParameter);

            foreach (var draft in new[] { "Get-PsaDynamicSignature -Name ", "Get-PsaAttributeSignature -Name ", "psa-cycle-one ",
                "Get-PsaPausedUnloaded ", "PsaPausedUnloaded\\Get-PsaPausedUnloaded ", "psa-unloaded ",
                $"using <# ignored #> module '{Escape(moduleFile)}'\nGet-PsaFrameSignature " })
            {
                Assert.Null(await DescribeAsync(session, first, draft, token));
            }
            Assert.False(File.Exists(importMarker));
            Assert.False(reader.TryPeek(out _));
            var effects = await session.ExecuteDebuggerCommandAsync("$global:psaSignatureEffects", cancellationToken: token);
            Assert.Empty(effects.Errors);
            Assert.Equal(0, Assert.Single(effects.OutputObjects));
            var control = await session.ExecuteDebuggerCommandAsync("Get-PsaHookControl; $global:psaSignatureEffects", cancellationToken: token);
            Assert.Empty(control.Errors);
            Assert.Contains("explicit invocation", control.OutputObjects);
            Assert.True(Assert.IsType<int>(control.OutputObjects.Last()) > 0);

            await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, token);
            var second = await ReadStopAsync(reader, token);
            Assert.Equal(first.Line, second.Line);
            Assert.Null(await DescribeAsync(session, first, AliasDraft, token));
            Assert.NotNull(await DescribeAsync(session, second, AliasDraft, token));
            await session.ResumeDebuggerAsync(DebugResumeActionKind.Stop, token);
            await foreach (var _ in reader.ReadAllAsync(token)) { }
        }
        finally
        {
            Environment.SetEnvironmentVariable("PSModulePath", oldModulePath);
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task PausedInputDoesNotReachAssemblyResolutionOutsideTheCaretCommand()
    {
        using var timeout = CreateTimeout();
        var token = timeout.Token;
        await using var session = new PowerShellSession("paused-signature-parser");
        var reader = await StartAsync(session, token);
        var stop = await ReadStopAsync(reader, token);
        var callbackPrefix = $"PsaAbsentSignatureAssembly{Guid.NewGuid():N}";
        var callbacks = 0;
        Assembly? Resolve(AssemblyLoadContext _, AssemblyName assembly)
        {
            if (assembly.Name?.StartsWith(callbackPrefix, StringComparison.Ordinal) == true)
            {
                Interlocked.Increment(ref callbacks);
            }
            return null;
        }

        var context = AssemblyLoadContext.GetLoadContext(typeof(Parser).Assembly)!;
        context.Resolving += Resolve;
        try
        {
            _ = Parser.ParseInput($"[PsaAbsent.Type, {callbackPrefix}Control]", out _, out _);
            Assert.True(Interlocked.Exchange(ref callbacks, 0) > 0);
            var draft = $"{AliasDraft}; [PsaAbsent.Type, {callbackPrefix}Draft]";
            Assert.Null(await session.GetPausedCommandSignatureHelpAsync(stop, draft, AliasDraft.Length, token));
            Assert.Equal(0, Volatile.Read(ref callbacks));
            Assert.NotNull(await DescribeAsync(session, stop, AliasDraft, token));
        }
        finally
        {
            context.Resolving -= Resolve;
        }

        Assert.False(reader.TryPeek(out _));
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Stop, token);
        await foreach (var _ in reader.ReadAllAsync(token)) { }
    }

    [Fact]
    public async Task SkipsQueuedHelpAfterSameStopMutationAndRejectsForeignOrResumedStops()
    {
        using var timeout = CreateTimeout();
        var token = timeout.Token;
        using var gate = new PausedCompletionGate();
        await using var session = new PowerShellSession("paused-signature-race");
        await using var foreign = new PowerShellSession("another-signature-session");
        await RunAsync(session, gate.Script, token);
        var reader = await StartAsync(session, token);
        var stop = await ReadStopAsync(reader, token);
        Assert.Null(await DescribeAsync(foreign, stop, AliasDraft, token));

        var expansion = session.CompletePausedDebuggerAsync(stop, PausedCompletionGate.Draft, PausedCompletionGate.Draft.Length, token);
        Task<CommandSignatureHelp?> pending;
        Task<ExecutionSummary> mutation;
        try
        {
            await gate.WaitUntilEnteredAsync(token);
            pending = DescribeAsync(session, stop, AliasDraft, token);
            Assert.False(pending.IsCompleted);
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            var cancelled = DescribeAsync(session, stop, AliasDraft, cancellation.Token);
            await cancellation.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
            mutation = session.ExecuteDebuggerCommandAsync(
                "Set-Alias -Name psa-frame-signature -Value Get-PsaReplacementSignature -Scope 1", cancellationToken: token);
        }
        finally
        {
            gate.Release();
        }

        await expansion;
        Assert.Null(await pending);
        Assert.Empty((await mutation).Errors);
        var refreshed = Assert.IsType<CommandSignatureHelp>(await DescribeAsync(session, stop,
            "psa-frame-signature -Replacement 11", token));
        Assert.Equal("Get-PsaReplacementSignature", refreshed.CommandName);
        Assert.Equal("Replacement", Assert.Single(refreshed.Signatures).ActiveParameter);

        await session.ResumeDebuggerAsync(DebugResumeActionKind.Stop, token);
        Assert.Null(await DescribeAsync(session, stop, AliasDraft, token));
        await foreach (var _ in reader.ReadAllAsync(token)) { }
    }

    [Fact]
    public async Task StaleWatchesDoNotRunOrInvalidateSignatureHelpAtTheNextNativeStop()
    {
        using var timeout = CreateTimeout();
        var token = timeout.Token;
        using var gate = new PausedCompletionGate();
        await using var session = new PowerShellSession("exact-stop-watch");
        await RunAsync(session, gate.Script + "\n$global:psaExactWatchMutation = 0", token);
        var reader = await StartAsync(session, token);
        var first = await ReadStopAsync(reader, token);
        Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, first.StopId, token));
        var second = await ReadStopAsync(reader, token);
        Assert.True(second.StopId > first.StopId);
        Assert.Equal(first.Line, second.Line);

        const string sentinel = "$global:psaExactWatchMutation";
        const string mutation = "($global:psaExactWatchMutation = 7)";
        var blocker = session.CompletePausedDebuggerAsync(second, PausedCompletionGate.Draft, PausedCompletionGate.Draft.Length, token);
        Task<CommandSignatureHelp?> pendingHelp;
        try
        {
            await gate.WaitUntilEnteredAsync(token);
            pendingHelp = DescribeAsync(session, second, AliasDraft, token);
            Assert.False(pendingHelp.IsCompleted);
            Assert.Null(await session.TryEvaluatePausedWatchAsync(first.StopId, mutation, 0,
                DebuggerWatchEvaluationMode.Explicit, token));
            Assert.Null(await session.TryEvaluatePausedWatchAsync(first.StopId, sentinel, 0,
                DebuggerWatchEvaluationMode.Automatic, token));
            Assert.Null(await session.TryEvaluatePausedWatchAsync(0, mutation, 0, DebuggerWatchEvaluationMode.Explicit, token));
        }
        finally
        {
            gate.Release();
        }

        await blocker;
        Assert.NotNull(await pendingHelp);
        var untouched = Assert.IsType<DebuggerWatchResult>(await session.TryEvaluatePausedWatchAsync(
            second.StopId, sentinel, 0, DebuggerWatchEvaluationMode.Automatic, token));
        Assert.Equal(0, Assert.Single(untouched.OutputObjects));

        var applied = Assert.IsType<DebuggerWatchResult>(await session.TryEvaluatePausedWatchAsync(
            second.StopId, mutation, 0, DebuggerWatchEvaluationMode.Explicit, token));
        Assert.Empty(applied.Errors);
        Assert.Equal(7, Assert.Single(applied.OutputObjects));
        Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, second.StopId, token));
        await foreach (var item in reader.ReadAllAsync(token))
        {
            Assert.IsNotType<DebuggerStoppedEvent>(item);
            Assert.IsNotType<ErrorReceivedEvent>(item);
        }
    }

    private static Task<CommandSignatureHelp?> DescribeAsync(PowerShellSession session, DebugStopInfo stop, string draft,
        CancellationToken token) => session.GetPausedCommandSignatureHelpAsync(stop, draft, draft.Length, token);

    private static async Task<ChannelReader<SessionEvent>> StartAsync(PowerShellSession session, CancellationToken token)
    {
        Assert.NotNull(await session.ToggleLineBreakpointAsync(ScriptPath, StopLine, cancellationToken: token));
        return await session.ExecuteAsync(new ExecutionRequest($"& '{Escape(ScriptPath)}'", ExecutionKind.File,
            SourcePath: ScriptPath), token);
    }

    private static async Task<DebugStopInfo> ReadStopAsync(ChannelReader<SessionEvent> reader, CancellationToken token)
    {
        await foreach (var item in reader.ReadAllAsync(token))
        {
            Assert.False(item is ErrorReceivedEvent, $"Unexpected error: {item}");
            if (item is DebuggerStoppedEvent stopped)
            {
                Assert.Equal(StopLine, stopped.StopInfo.Line);
                return stopped.StopInfo;
            }
        }
        throw new InvalidOperationException("Execution did not reach the signature fixture stop.");
    }

    private static async Task RunAsync(PowerShellSession session, string script, CancellationToken token)
    {
        var reader = await session.ExecuteAsync(new ExecutionRequest(script), token);
        await foreach (var item in reader.ReadAllAsync(token))
        {
            Assert.False(item is ErrorReceivedEvent, $"Unexpected setup error: {item}");
        }
    }

    private static string Escape(string text) => text.Replace("'", "''", StringComparison.Ordinal);

    private static CancellationTokenSource CreateTimeout()
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        return timeout;
    }
}
