using System.Diagnostics;
using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ProcessRunspaceAttachIntegrationTests
{
    [Theory]
    [InlineData("detach")]
    [InlineData("stop at breakpoint")]
    [InlineData("stop while running")]
    public async Task ExactExternalTargetStopsStepsAndDetachesWithoutStoppingTheProcess(string leave)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var token = deadline.Token;
        await using var target = new ProcessAttachFixture();
        await using var manager = new PowerShellSessionManager(new ObjectInspectionService());
        await using var controller = new PowerShellSession("process-controller");
        try
        {
            await target.WaitForReadyAsync(token);
            var process = Assert.Single(await manager.DiscoverLocalPowerShellProcessesAsync(token), row => row.ProcessId == target.ProcessId);
            var runspace = Assert.Single(await manager.DiscoverProcessRunspacesAsync(process, token));
            Assert.True(runspace.CanAttach);
            Assert.Equal(process, runspace.HostProcess);
            var request = CreateRequest(runspace);
            var stream = await controller.ExecuteAsync(request, token);
            var stopped = await ReadStopAsync(stream, token);
            Assert.True(stopped.IsAttachedRunspace);
            Assert.Equal(target.ProcessId, stopped.AttachedProcessId);
            Assert.Equal(target.ScriptPath, stopped.ScriptPath);
            Assert.Contains(stopped.CallStack, frame => frame.FunctionName == "Invoke-ProcessAttachFixture");
            var captured = Assert.Single(stopped.Locals, local => local.Name == "probeValue");
            Assert.IsType<int>(captured.RawValue);
            Assert.False(captured.CanSetValue);
            Assert.Equal("late local", Assert.Single(stopped.Locals, local => local.Name == "probeDynamic").RawValue);
            Assert.Equal(4.5m, Assert.Single(stopped.Locals, local => local.Name == "probeDecimal").RawValue);
            Assert.Contains(stopped.Locals, local => local is { Name: "probeSecure", RawValue: null, IsTypeOnly: true, DisplayValue: "<redacted>" });
            var map = Assert.Single(stopped.Locals, local => local.Name == "probeMap");
            Assert.Null(map.RawValue);
            Assert.False(map.CanSetValue);
            Assert.False(map.CanEditCollection);
            Assert.Null(await controller.OpenDebuggerLocalCollectionAsync(stopped, stopped.ActiveFrameIndex, map, token));
            Assert.Equal("North", Assert.Single(map.CapturedStructure!.Members, member => member.Name == "['Relay']").Value);
            var caller = Assert.Single(stopped.CallStack, frame => frame.FunctionName == "Invoke-AttachCaller");
            var callerMap = Assert.Single(caller.Locals, local => local.Name == "probeMap");
            Assert.Equal("Control", Assert.Single(callerMap.CapturedStructure!.Members, member => member.Name == "['Relay']").Value);
            Assert.DoesNotContain(caller.Locals, local => local.Name == "probeValue");
            var details = Assert.Single(map.CapturedStructure.Members, member => member.Name == "['Details']");
            Assert.Equal("<redacted>", Assert.Single(details.Children, member => member.Name == "Credential").Value);
            Assert.Equal("Not read", Assert.Single(details.Children, member => member.Name == "Probe").Value);
            var observations = Assert.Single(details.Children, member => member.Name == "Observations");
            Assert.Equal("4.75", Assert.Single(observations.Children, member => member.Name == "[0]").Value);
            Assert.Equal("<type only>", Assert.Single(observations.Children, member => member.Name == "[1]").Value);
            Assert.Equal("<cycle>", Assert.Single(map.CapturedStructure.Members, member => member.Name == "['Self']").Value);
            Assert.DoesNotContain(map.CapturedStructure.Members, member => member.WatchSuffix is not null);
            var large = Assert.Single(stopped.Locals, local => local.Name == "probeLarge").CapturedStructure!;
            Assert.Contains("capture limit", large.Summary);
            Assert.Equal(DebuggerLocalStructureCapture.MaxMembersPerBranch, large.Members.Count);
            Assert.False(File.Exists(target.PassiveProbePath));
            var result = await controller.ExecuteDebuggerCommandAsync("$probeValue", stopped.ActiveFrameIndex, token).WaitAsync(token);
            Assert.Empty(result.Errors);
            Assert.IsType<int>(Assert.Single(result.OutputObjects));
            Assert.Null(controller.NativeRunspace.SessionStateProxy.PSVariable.Get("probeValue"));
            Assert.True(await controller.TryResumeDebuggerAsync(DebugResumeActionKind.StepOver, stopped.StopId, token));
            var stepped = await ReadStopAsync(stream, token);
            Assert.NotEqual(stopped.StopId, stepped.StopId);
            Assert.False(await controller.TryDetachDebuggerAsync(stopped, token));
            switch (leave)
            {
                case "stop while running":
                    Assert.True(await controller.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, stepped.StopId, token));
                    await foreach (var entry in stream.ReadAllAsync(token))
                    {
                        Assert.IsNotType<ExecutionCompletedEvent>(entry);
                        if (entry is DebuggerResumedEvent) break;
                    }
                    await controller.StopAsync(token).WaitAsync(token);
                    break;
                case "stop at breakpoint":
                    Assert.True(await controller.TryResumeDebuggerAsync(DebugResumeActionKind.Stop, stepped.StopId, token).WaitAsync(token));
                    break;
                default:
                    Assert.True(await controller.TryDetachDebuggerAsync(stepped, token).WaitAsync(token));
                    break;
            }
            var complete = await ReadCompletionAsync(stream, token);
            Assert.Empty(complete.Summary.Errors);
            Assert.False(target.HasExited);
            await target.FinishAsync(token);
        }
        finally
        {
            target.Release();
            await controller.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task StaleProcessAndRunspaceIdentitiesCannotAttach()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(18));
        var token = deadline.Token;
        await using var target = new ProcessAttachFixture();
        await using var manager = new PowerShellSessionManager(new ObjectInspectionService());
        await using var controller = new PowerShellSession("stale-process-controller");
        await target.WaitForReadyAsync(token);
        var process = Assert.Single(await manager.DiscoverLocalPowerShellProcessesAsync(token), row => row.ProcessId == target.ProcessId);
        var runspace = Assert.Single(await manager.DiscoverProcessRunspacesAsync(process, token));
        var request = CreateRequest(runspace);
        var identity = request.LocalRunspaceAttach!;
        var wrongStart = request with { LocalRunspaceAttach = identity with { HostProcess = process with { StartTimeUtcTicks = process.StartTimeUtcTicks - 1 } } };
        var wrongRunspace = request with { LocalRunspaceAttach = identity with { NativeId = identity.NativeId + 1 } };
        var rejectedHost = await ReadCompletionAsync(await controller.ExecuteAsync(wrongStart, token), token);
        Assert.Contains(rejectedHost.Summary.Errors, error => error.Contains("process has exited or changed", StringComparison.Ordinal));
        var rejectedRunspace = await ReadCompletionAsync(await controller.ExecuteAsync(wrongRunspace, token), token);
        Assert.Contains(rejectedRunspace.Summary.Errors, error => error.Contains("no longer attachable", StringComparison.Ordinal));
        await target.FinishAsync(token);
    }

    private static ExecutionRequest CreateRequest(LocalRunspaceInfo runspace) => new("throw 'display text must not run'", AddToHistory: false)
    {
        LocalRunspaceAttach = new(runspace.InstanceId, runspace.NativeId) { HostProcess = runspace.HostProcess }
    };

    private static async Task<DebugStopInfo> ReadStopAsync(ChannelReader<SessionEvent> events, CancellationToken token)
    {
        await foreach (var item in events.ReadAllAsync(token))
        {
            if (item is DebuggerStoppedEvent stop) return stop.StopInfo;
            if (item is ExecutionCompletedEvent finished)
                throw new InvalidOperationException("Attach finished without a stop: " + string.Join("; ", finished.Summary.Errors));
        }
        throw new InvalidOperationException("Attach ended without a stop.");
    }

    private static async Task<ExecutionCompletedEvent> ReadCompletionAsync(ChannelReader<SessionEvent> events, CancellationToken token)
    {
        await foreach (var item in events.ReadAllAsync(token))
        {
            Assert.IsNotType<DebuggerStoppedEvent>(item);
            if (item is ExecutionCompletedEvent complete) return complete;
        }
        throw new InvalidOperationException("Attach ended without completion.");
    }
}

internal sealed class ProcessAttachFixture : IAsyncDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("psa-process-attach-").FullName;
    private readonly Process _process;
    private readonly Task<string> _stderr;

    public ProcessAttachFixture()
    {
        File.WriteAllText(ScriptPath, """
            param([string] $Root)
            function Invoke-ProcessAttachFixture {
                $probeValue = 100
                $probeSecure = [securestring]::new()
                $probeCredential = [pscredential]::new('private test name', $probeSecure)
                $opaque = [System.IO.DirectoryInfo]::new($Root)
                Microsoft.PowerShell.Utility\Add-Member -InputObject $opaque -MemberType ScriptMethod -Name GetType -Value {
                    [IO.File]::WriteAllText([IO.Path]::Combine($Root, 'getter-ran'), 'GetType ran')
                    throw 'The passive debugger executed a user method'
                } -Force
                $bag = [pscustomobject]@{ Observations = @(4.75, $opaque); Credential = $probeCredential }
                Microsoft.PowerShell.Utility\Add-Member -InputObject $bag -MemberType ScriptProperty -Name Probe -Value {
                    [IO.File]::WriteAllText([IO.Path]::Combine($Root, 'getter-ran'), 'getter ran')
                    throw 'The passive debugger executed a user getter'
                }
                $probeMap = [ordered]@{ Relay = 'North'; Details = $bag }
                $probeMap['Self'] = $probeMap
                $probeLarge = @(1..100)
                $probeDecimal = [decimal] 4.5
                Microsoft.PowerShell.Utility\Set-Variable -Name probeDynamic -Value 'late local' -Scope Local
                [IO.File]::WriteAllText([IO.Path]::Combine($Root, 'ready'), 'running')
                while (-not [IO.File]::Exists([IO.Path]::Combine($Root, 'release'))) {
                    $probeValue++
                    Start-Sleep -Milliseconds 35
                    $probeValue++
                }
                [IO.File]::WriteAllText([IO.Path]::Combine($Root, 'done'), 'target finished')
            }
            function Invoke-AttachCaller {
                $probeMap = @{ Relay = 'Control' }
                Invoke-ProcessAttachFixture
            }
            Invoke-AttachCaller
            """);
        var options = new ProcessStartInfo("pwsh") { UseShellExecute = false, RedirectStandardError = true };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-File", ScriptPath, _root })
            options.ArgumentList.Add(argument);
        _process = Process.Start(options)!;
        _stderr = _process.StandardError.ReadToEndAsync();
    }

    public int ProcessId => _process.Id;
    public bool HasExited => _process.HasExited;
    public string ScriptPath => Path.Combine(_root, "target.ps1");
    public string PassiveProbePath => Path.Combine(_root, "getter-ran");

    public async Task WaitForReadyAsync(CancellationToken token)
    {
        while (!File.Exists(Path.Combine(_root, "ready")))
        {
            if (HasExited) throw new InvalidOperationException(await _stderr.WaitAsync(token));
            await Task.Delay(25, token);
        }
    }

    public void Release() => File.WriteAllText(Path.Combine(_root, "release"), "continue");

    public async Task FinishAsync(CancellationToken token)
    {
        Release();
        await _process.WaitForExitAsync(token);
        Assert.True(_process.ExitCode == 0, await _stderr.WaitAsync(token));
        Assert.Equal("target finished", await File.ReadAllTextAsync(Path.Combine(_root, "done"), token));
    }

    public async ValueTask DisposeAsync()
    {
        if (!HasExited)
        {
            try { _process.Kill(); }
            catch (InvalidOperationException) { }
            await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
        _process.Dispose();
        Directory.Delete(_root, recursive: true);
    }
}
