using System.Management.Automation;
using System.Management.Automation.Runspaces;
using EnginePowerShell = System.Management.Automation.PowerShell;

namespace PowerShellAnalyzer.Tests;

internal sealed class AttachedRunspaceFixture : IDisposable
{
    private readonly Runspace _child = RunspaceFactory.CreateRunspace(InitialSessionState.CreateDefault2());
    private readonly EnginePowerShell _pipeline = EnginePowerShell.Create();

    public AttachedRunspaceFixture()
    {
        _child.Open();
        _child.Debugger.SetDebugMode(DebugModes.LocalScript);
        _pipeline.Runspace = _child;
        _pipeline.AddCommand(ScriptPath).AddArgument(AttachGate).AddArgument(TailGate).AddArgument(ConsoleGate);
        Invocation = _pipeline.InvokeAsync<PSObject, PSObject>(null, Output);
    }

    public string ScriptPath { get; } = TestPaths.GetFixturePath("attach-child-runspace.ps1");
    public Guid InstanceId => _child.InstanceId;
    public int NativeId => _child.Id;
    public string Name
    {
        get => _child.Name;
        set => _child.Name = value;
    }
    public string AttachCommand => CreateAttachCommand(breakAll: true);
    public string CreateAttachCommand(bool breakAll) =>
        $"Microsoft.PowerShell.Utility\\Debug-Runspace -InstanceId '{_child.InstanceId:D}' {(breakAll ? "-BreakAll " : "")}-Confirm:$false";

    public void ObserveDebuggerStops(Action observe) => _child.Debugger.DebuggerStop += (_, e) =>
    {
        observe();
        e.ResumeAction = DebuggerResumeAction.Continue;
    };
    public InvocationGate AttachGate { get; } = new();
    public InvocationGate TailGate { get; } = new();
    public InvocationGate ConsoleGate { get; } = new();
    public PSDataCollection<PSObject> Output { get; } = new();
    public Task Invocation { get; }
    public bool IsAttached => _child.IsRemoteDebuggerAttached;
    public int NativeBreakpointCount => _child.Debugger.GetBreakpoints().Count;
    public RunspaceAvailability Availability => _child.RunspaceAvailability;

    public async Task WaitForAttachAsync(CancellationToken token)
    {
        while (!IsAttached)
        {
            await Task.Delay(10, token);
        }
    }

    public async Task WaitForInvocationEndAsync(CancellationToken token)
    {
        try
        {
            await Invocation.WaitAsync(token);
        }
        catch (PipelineStoppedException)
        {
        }
    }

    public void ReleaseGates()
    {
        AttachGate.Release();
        TailGate.Release();
        ConsoleGate.Release();
    }

    public void Dispose()
    {
        ReleaseGates();
        _pipeline.Dispose();
        _child.Dispose();
        Output.Dispose();
        AttachGate.Dispose();
        TailGate.Dispose();
        ConsoleGate.Dispose();
    }

    public sealed class InvocationGate : IDisposable
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim _release = new();

        public bool HasEntered => _entered.Task.IsCompleted;
        public Task WaitForEntryAsync(CancellationToken token) => _entered.Task.WaitAsync(token);

        // Signal and block within a single PowerShell sequence point.
        public void Enter()
        {
            Signal();
            if (!_release.Wait(TimeSpan.FromSeconds(25)))
            {
                throw new TimeoutException("Runspace attach fixture barrier was not released.");
            }
        }

        public void Signal() => _entered.TrySetResult();

        public void Release() => _release.Set();
        public void Dispose() => _release.Dispose();
    }
}
