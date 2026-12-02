using System.Management.Automation;
using Microsoft.PowerShell.Commands;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private static readonly DebuggerLocalEditResult RetiredLocalEdit = new(false,
        "The paused value is no longer current. Reopen it from Locals.");

    private static readonly CmdletInfo s_getDebuggerScopeVariableCommand = new("Get-Variable", typeof(GetVariableCommand));
    private Dictionary<DebugVariableInfo, DebuggerLocalEditSlot>? _debuggerLocalEditSlots;

    private static readonly HashSet<string> AutomaticEditableScopeExclusions = new(StringComparer.OrdinalIgnoreCase)
    {
        "_", "PSItem", "this", "foreach", "switch", "PSCmdlet"
    };

    private static bool IsTupleDebuggerLocal(PSVariable variable)
    {
        var type = variable.GetType();
        return type.Assembly == typeof(PSVariable).Assembly && type.FullName == "System.Management.Automation.LocalVariable";
    }

    // Dot-sourced functions can borrow a caller's storage even when their invocation matches.
    private static bool OwnsEditableLocalScope(CallStackFrame frame) =>
        frame.InvocationInfo is { MyCommand: FunctionInfo, InvocationName: { Length: > 0 } name } && name != ".";

    private static IReadOnlyList<DebugVariableInfo> CaptureEditableDebuggerLocals(PSVariable[] scope,
        IReadOnlyList<DebugVariableInfo> locals, Dictionary<DebugVariableInfo, DebuggerLocalEditSlot> slots)
    {
        var variables = scope.ToDictionary(variable => variable.Name, StringComparer.OrdinalIgnoreCase);
        return locals.Select(local =>
        {
            if (!variables.TryGetValue(local.Name, out var variable) || !IsUnrestrictedLocal(variable))
                return local;
            var scalar = CanEditDebuggerLocal(variable, local);
            var collection = CaptureDebuggerLocalCollection(variable, local);
            if (!scalar && collection is null) return local;
            var editable = local with { CanSetValue = scalar, CanEditCollection = collection is not null };
            slots.Add(editable, new(variable, collection));
            return editable;
        }).ToArray();
    }

    private static bool CanEditDebuggerLocal(PSVariable variable, DebugVariableInfo local) =>
        variable.GetType() == typeof(PSVariable) && IsUnrestrictedLocal(variable) &&
        local.RawValue is { } raw && IsCollectionScalar(raw.GetType()) &&
        TryParseCollectionItem(local.DisplayValue, raw.GetType(), out var roundTrip) && SameCollectionValue(raw, roundTrip);

    private static bool IsUnrestrictedLocal(PSVariable variable) =>
        IsStoredDebuggerVariable(variable) && variable.Options == ScopedItemOptions.None &&
        variable.Attributes.Count == 0 && !AutomaticEditableScopeExclusions.Contains(variable.Name);

    public Task<DebuggerLocalEditResult> SetDebuggerLocalValueAsync(DebugStopInfo stop, int frameIndex,
        DebugVariableInfo local, string text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (stop.StopId == 0 || stop.IsAttachedRunspace || frameIndex != 0 || !local.CanSetValue ||
            local.RawValue is not { } raw || !IsCollectionScalar(raw.GetType()))
        {
            return Task.FromResult(RetiredLocalEdit);
        }

        if (!TryParseCollectionItem(text, raw.GetType(), out var value))
        {
            return Task.FromResult(new DebuggerLocalEditResult(false, $"Enter a valid {raw.GetType().Name} literal."));
        }

        return TryQueueDebuggerOperation(() => SetDebuggerLocalWhileStopped(stop, local, value!), cancellationToken,
            invalidatesSignatures: true, expectedStopId: stop.StopId, onRetired: static () => RetiredLocalEdit)
            ?? Task.FromResult(RetiredLocalEdit);
    }

    private DebuggerLocalEditResult SetDebuggerLocalWhileStopped(DebugStopInfo stop, DebugVariableInfo local, object value)
    {
        if (!TryClaimInspectorStop(stop) || _currentDebugStopInfo is not { ActiveFrameIndex: 0 } snapshot ||
            _debuggerLocalEditSlots is not { } slots || !slots.TryGetValue(local, out var slot) ||
            _runspace.Debugger.GetCallStack().FirstOrDefault() is not { } currentFrame ||
            !OwnsEditableLocalScope(currentFrame))
        {
            return RetiredLocalEdit;
        }

        var variable = slot.Variable;
        return RunPrivateInspectorOperation(() =>
        {
            // Scope and object identity must both match. A removed-and-recreated variable is not this row.
            if (GetVerifiedDebuggerScope(1, currentFrame)?.Any(candidate => ReferenceEquals(candidate, variable)) != true ||
                !CanEditDebuggerLocal(variable, local) || !SameCollectionValue(local.RawValue, variable.Value))
            {
                return RetiredLocalEdit;
            }

            if (SameCollectionValue(local.RawValue, value))
            {
                return new DebuggerLocalEditResult(true);
            }

            RetireInspectorCollectionDrafts();
            try
            {
                variable.Value = value;
            }
            catch (RuntimeException error)
            {
                return new DebuggerLocalEditResult(false, error.Message);
            }

            return new DebuggerLocalEditResult(true, RefreshedStop: BuildCurrentDebugStopInfo());
        });
    }

    private sealed record DebuggerLocalEditSlot(PSVariable Variable, CollectionEditState? Collection);
}
