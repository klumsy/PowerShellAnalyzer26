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
            Assert.Contains(stopped.Locals, local => local is { Name: "probeSecure", RawValue: null, IsTypeOnly: true, DisplayValue: "<redacted>" });
            Assert.Contains(stopped.Locals, local => local is { Name: "probeMap", RawValue: null, IsTypeOnly: true, DisplayValue: "<type only>" });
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
                $probeMap = @{ Relay = 'North' }
                [IO.File]::WriteAllText([IO.Path]::Combine($Root, 'ready'), 'running')
                while (-not [IO.File]::Exists([IO.Path]::Combine($Root, 'release'))) {
                    $probeValue++
                    Start-Sleep -Milliseconds 35
                    $probeValue++
                }
                [IO.File]::WriteAllText([IO.Path]::Combine($Root, 'done'), 'target finished')
            }
            Invoke-ProcessAttachFixture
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
