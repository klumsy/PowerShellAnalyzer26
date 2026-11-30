using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private void MarkHostCallStackFrames(Debugger? attachedDebugger, CallStackFrame[] nativeFrames,
        List<DebugCallStackFrameInfo> frames)
    {
        if (attachedDebugger is not null || _activeExecutionWrapper is not { } wrapper)
        {
            return;
        }

        // The host submits one outer script and one dot-sourced body. Only their
        // contiguous frames at the base of the local stack can be infrastructure.
        for (var index = nativeFrames.Length - 1; index >= Math.Max(0, nativeFrames.Length - 2); index--)
        {
            var frame = nativeFrames[index];
            if (frame.FunctionName != "<ScriptBlock>" || !string.IsNullOrEmpty(frame.ScriptName) ||
                frame.Position is not { } position || position.StartScriptPosition.GetFullScript() != wrapper.Script ||
                (!wrapper.IsFileInvocation && position.StartOffset >= wrapper.BodyStart && position.StartOffset < wrapper.BodyEnd))
            {
                break;
            }

            frames[index] = frames[index] with { IsHostInfrastructure = true };
        }
    }
}
