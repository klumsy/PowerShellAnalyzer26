using System.Management.Automation;
using System.Runtime.CompilerServices;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal sealed class DebuggerLocalChangeTracker
{
    private readonly ConditionalWeakTable<InvocationInfo, object> _invocations = new();
    private Debugger? _owner;
    private Dictionary<object, FrameSnapshot?>? _previousStop;
    private Dictionary<object, FrameSnapshot?>? _latestStop;

    public void Reset()
    {
        _owner = null;
        _previousStop = null;
        _latestStop = null;
        _invocations.Clear();
    }

    public void Annotate(Debugger owner, CallStackFrame[] stack, IReadOnlyList<DebugVariableInfo>[] frameLocals,
        bool[] verifiedScopes, bool newStop)
    {
        if (!ReferenceEquals(_owner, owner))
        {
            Reset();
            _owner = owner;
        }

        var frameKeys = new object[stack.Length];
        var frames = new Dictionary<object, FrameSnapshot?>();
        for (var index = 0; index < stack.Length; index++)
        {
            var frame = stack[index];
            var key = frameKeys[index] = _invocations.GetValue(frame.InvocationInfo, static _ => new object());
            if (frames.ContainsKey(key))
            {
                // The SDK need not supply a distinct identity for every kind of frame.
                frames[key] = null;
                continue;
            }
            if (!verifiedScopes[index])
            {
                frames.Add(key, null);
                continue;
            }

            var values = new Dictionary<string, ScalarValue?>(StringComparer.OrdinalIgnoreCase);
            foreach (var local in frameLocals[index])
            {
                values[local.Name] = local.IsTypeOnly || local.IsSummary ? null : new(local.TypeName, local.DisplayValue);
            }
            frames.Add(key, new(frame.ScriptName, values));
        }

        if (newStop)
        {
            _previousStop = _latestStop;
            _latestStop = frames;
        }

        if (_previousStop is null)
        {
            return;
        }

        for (var index = 0; index < stack.Length; index++)
        {
            var key = frameKeys[index];
            if (frames[key] is not { } current || !_previousStop.TryGetValue(key, out var previous) || previous is null ||
                previous.ScriptPath != current.ScriptPath)
            {
                continue;
            }

            var locals = frameLocals[index];
            DebugVariableInfo[]? annotated = null;
            for (var row = 0; row < locals.Count; row++)
            {
                var local = locals[row];
                if (local.IsTypeOnly || local.IsSummary)
                {
                    continue;
                }

                DebugVariableChange? change = null;
                if (!previous.Values.TryGetValue(local.Name, out var value))
                {
                    change = new(null, null);
                }
                else if (value is { } scalar && (scalar.Type != local.TypeName || scalar.Display != local.DisplayValue))
                {
                    change = new(scalar.Type, scalar.Display);
                }

                if (change is not null)
                {
                    annotated ??= locals.ToArray();
                    annotated[row] = local with { Change = change };
                }
            }
            if (annotated is not null)
            {
                frameLocals[index] = annotated;
            }
        }
    }

    private readonly record struct ScalarValue(string Type, string Display);
    private sealed record FrameSnapshot(string? ScriptPath, Dictionary<string, ScalarValue?> Values);
}
