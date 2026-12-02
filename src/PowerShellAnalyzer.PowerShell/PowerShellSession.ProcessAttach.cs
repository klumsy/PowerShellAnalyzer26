using System.Management.Automation;
using System.Management.Automation.Runspaces;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private volatile Runspace? _activeProcessAttachBridge;
    private const string AttachProcessRunspace = """
        param([guid] $instance, [int] $nativeId)
        $targets = @(Microsoft.PowerShell.Utility\Get-Runspace -InstanceId $instance -ErrorAction Stop)
        if ($targets.Count -ne 1 -or $targets[0].Id -ne $nativeId -or $targets[0].Id -eq [runspace]::DefaultRunspace.Id -or
            $null -ne $targets[0].ConnectionInfo -or $targets[0].RunspaceStateInfo.State -ne 'Opened' -or $targets[0].IsRemoteDebuggerAttached) {
            throw 'The selected runspace is no longer attachable. Refresh Local Runspaces.'
        }
        Microsoft.PowerShell.Utility\Debug-Runspace -Runspace $targets[0] -BreakAll -Confirm:$false -WhatIf:$false -ErrorAction Stop
        """;

    private const string ReadProcessCallStack = """
        & { Microsoft.PowerShell.Utility\Get-PSCallStack |
            Microsoft.PowerShell.Utility\Select-Object -First 64 FunctionName, ScriptName, ScriptLineNumber }
        """;

    // Scope 0 is the debugger command itself. Scope 1 is the current stopped frame.
    private const string ReadProcessLocals = """
        Microsoft.PowerShell.Utility\Get-Variable -Scope 1 | Microsoft.PowerShell.Core\Where-Object {
            $_.GetType() -eq [psvariable] -or $_.GetType().FullName -ceq 'System.Management.Automation.LocalVariable'
        } | Microsoft.PowerShell.Utility\Select-Object -First 128 | Microsoft.PowerShell.Core\ForEach-Object {
            $value = $_.Value
            $scalar = $null -eq $value -or ($value -is [string] -and $value.Length -le 2048) -or $value -is [char] -or
                $value -is [bool] -or $value -is [byte] -or $value -is [sbyte] -or $value -is [short] -or $value -is [ushort] -or
                $value -is [int] -or $value -is [uint] -or $value -is [long] -or $value -is [ulong] -or $value -is [double] -or
                $value -is [float] -or $value -is [decimal] -or $value -is [datetime] -or $value -is [timespan] -or $value -is [guid]
            [pscustomobject]@{
                VariableName = $_.Name
                IsScalar = $scalar
                IsSensitive = $value -is [securestring] -or $value -is [pscredential]
                TypeName = if ($null -ne $value) { $value.psobject.TypeNames[0] } else { 'null' }
                Scalar = if ($scalar) { $value }
            }
        }
        """;

    private Runspace PrepareProcessAttach(System.Management.Automation.PowerShell invocation, LocalRunspaceAttachTarget target,
        CancellationToken cancellationToken)
    {
        var bridge = LocalPowerShellProcessTransport.Connect(target.HostProcess!, cancellationToken);
        try
        {
            bridge.Debugger.SetDebugMode(DebugModes.LocalScript | DebugModes.RemoteScript);
            bridge.Debugger.DebuggerStop += HandleDebuggerStop;
            invocation.Runspace = bridge;
            invocation.AddScript(AttachProcessRunspace, useLocalScope: true).AddArgument(target.InstanceId).AddArgument(target.NativeId);
            _activeProcessAttachBridge = bridge;
            return bridge;
        }
        catch
        {
            bridge.Dispose();
            throw;
        }
    }

    private DebugStopInfo BuildProcessAttachStop(DebuggerStopEventArgs args, Debugger debugger)
    {
        var position = args.InvocationInfo;
        var script = position.ScriptName ?? string.Empty;
        var lineNumber = position.ScriptLineNumber;
        List<DebugCallStackFrameInfo> frames;
        using (var projected = new PSDataCollection<PSObject>())
        {
            try
            {
                debugger.ProcessCommand(new PSCommand().AddScript(ProcessDebuggerSnapshot.BuildScript(HiddenDebuggerLocals), useLocalScope: true), projected);
                var snapshot = ProcessDebuggerSnapshot.ReadFrames(projected);
                var first = snapshot.FirstOrDefault(frame => frame.Line == lineNumber &&
                    string.Equals(frame.ScriptPath, script, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
                if (first is not null)
                {
                    frames = snapshot.Skip(first.Index).Select((frame, index) => frame with { Index = index }).ToList();
                    frames[0] = frames[0] with { Column = position.OffsetInLine };
                    return CreateStop(frames, 0, frames[0].Locals);
                }
            }
            catch (Exception error) when (error is RuntimeException or InvalidOperationException)
            {
                // Older or restricted targets may only provide the basic debugger projection.
            }
        }

        frames = [];
        using var output = new PSDataCollection<PSObject>();
        try
        {
            debugger.ProcessCommand(new PSCommand().AddScript(ReadProcessCallStack, useLocalScope: true), output);
            foreach (var item in output)
            {
                if (item.Properties["FunctionName"]?.Value is not string function || item.Properties["ScriptLineNumber"]?.Value is not int line)
                    continue;
                var path = item.Properties["ScriptName"]?.Value as string ?? string.Empty;
                frames.Add(new(frames.Count, function, path, line, 0, path.Length == 0 ? function : $"{path}:{line}", []));
            }
        }
        catch (Exception error) when (error is RuntimeException or InvalidOperationException)
        {
            // A target may disconnect while sending its stack. Keep only the reported stop location.
        }

        if (frames.Count == 0)
            frames.Add(new(0, position.InvocationName ?? string.Empty, script, lineNumber, position.OffsetInLine, script, []));

        var active = FindActiveFrameIndex(frames, args);
        var locals = ReadProcessAttachLocals(debugger);
        frames[active] = frames[active] with { Column = position.OffsetInLine, Locals = locals };
        return CreateStop(frames, active, locals);

        DebugStopInfo CreateStop(IReadOnlyList<DebugCallStackFrameInfo> stack, int index, IReadOnlyList<DebugVariableInfo> values) => new(
            script, lineNumber, position.OffsetInLine, stack[index].FunctionName, position.InvocationName ?? string.Empty,
            index, args.Breakpoints.Select(point => ToBreakpointInfo(point, includeWorkspaceMetadata: false)).ToArray(), stack, values)
        {
            IsAttachedRunspace = true,
            AttachedProcessId = (_activeProcessAttachBridge?.ConnectionInfo as NamedPipeConnectionInfo)?.ProcessId
        };
    }

    private static IReadOnlyList<DebugVariableInfo> ReadProcessAttachLocals(Debugger debugger)
    {
        using var output = new PSDataCollection<PSObject>();
        try
        {
            debugger.ProcessCommand(new PSCommand().AddScript(ReadProcessLocals, useLocalScope: true), output);
            var locals = new List<DebugVariableInfo>();
            foreach (var item in output)
            {
                if (item.Properties["VariableName"]?.Value is not string name || HiddenDebuggerLocals.Contains(name))
                    continue;
                if (item.Properties["IsScalar"]?.Value is true &&
                    DebuggerLocalPreview.TryGetScalarSnapshot(item.Properties["Scalar"]?.Value, out var scalar))
                    locals.Add(DebuggerLocalPreview.Capture(name, scalar));
                else
                    locals.Add(new(name, item.Properties["TypeName"]?.Value as string ?? "unknown",
                        item.Properties["IsSensitive"]?.Value is true ? "<redacted>" : "<type only>", null, IsTypeOnly: true));
            }
            return locals.OrderBy(static local => local.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception error) when (error is RuntimeException or InvalidOperationException)
        {
            return [];
        }
    }
}
