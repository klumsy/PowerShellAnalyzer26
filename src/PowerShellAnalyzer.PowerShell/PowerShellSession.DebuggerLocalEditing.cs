using System.Globalization;
using System.Management.Automation;
using System.Reflection;
using Microsoft.PowerShell.Commands;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private static readonly DebuggerLocalEditResult RetiredLocalEdit = new(false,
        "The paused value is no longer current. Reopen it from Locals.");

    private static readonly CmdletInfo s_getDebuggerScopeVariableCommand = new("Get-Variable", typeof(GetVariableCommand));
    private static readonly Type? TupleLocalType = typeof(PSVariable).Assembly.GetType("System.Management.Automation.LocalVariable");
    private const BindingFlags TupleFieldBinding = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
    private static readonly FieldInfo? LocalTupleField = TupleLocalType?.GetField("_tuple", TupleFieldBinding);
    private static readonly FieldInfo? LocalTupleIndexField = TupleLocalType?.GetField("_tupleSlot", TupleFieldBinding);
    private Dictionary<DebugVariableInfo, DebuggerLocalEditSlot>? _debuggerLocalEditSlots;

    private static readonly HashSet<string> AutomaticEditableScopeExclusions = new(StringComparer.OrdinalIgnoreCase)
    {
        "_", "PSItem", "this", "foreach", "switch", "PSCmdlet", "input", "args", "PSBoundParameters"
    };

    private static bool IsTupleDebuggerLocal(PSVariable variable) => variable.GetType() == TupleLocalType;

    // Dot-sourced functions can borrow a caller's storage even when their invocation matches.
    private static bool OwnsEditableLocalScope(CallStackFrame frame)
    {
        if (frame.InvocationInfo is not { MyCommand: { } command, InvocationName: { Length: > 0 } name } || name == ".")
            return false;
        if (command is FunctionInfo) return true;
        if (frame.ScriptName is not { Length: > 0 } file || !Path.IsPathFullyQualified(file) ||
            !string.Equals(Path.GetExtension(file), ".ps1", StringComparison.OrdinalIgnoreCase))
            return false;
        // Executing a captured file with & uses ScriptInfo rather than ExternalScriptInfo.
        // Do not grant writes to an anonymous or NoNewScope script block.
        return command is ExternalScriptInfo || command is ScriptInfo && name == "&";
    }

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

    private static IReadOnlyList<DebugVariableInfo> CaptureOwnedEditableLocals(PSVariable[] scope,
        IReadOnlyList<DebugVariableInfo> locals, IReadOnlyList<DebugVariableInfo> snapshots,
        Dictionary<DebugVariableInfo, DebuggerLocalEditSlot> slots)
    {
        var variables = scope.ToDictionary(variable => variable.Name, StringComparer.OrdinalIgnoreCase);
        return snapshots.Select((snapshot, index) =>
        {
            if (!variables.TryGetValue(snapshot.Name, out var variable) || !CanEditDebuggerLocal(variable, locals[index]))
                return snapshot;

            var editable = snapshot with { CanSetValue = true };
            slots.Add(editable, new(variable, null));
            return editable;
        }).ToArray();
    }

    private static bool CanEditDebuggerLocal(PSVariable variable, DebugVariableInfo local) =>
        IsUnrestrictedLocal(variable) && HasEditableLocalIdentity(variable) &&
        local.RawValue is { } raw && IsDebuggerEditableScalar(raw.GetType()) &&
        TryParseDebuggerScalar(local.DisplayValue, raw.GetType(), out var roundTrip) && SameEditableScalar(raw, roundTrip);

    private static bool IsUnrestrictedLocal(PSVariable variable) =>
        IsStoredDebuggerVariable(variable) && variable.Options == ScopedItemOptions.None &&
        variable.Attributes.Count == 0 && !AutomaticEditableScopeExclusions.Contains(variable.Name);

    private static bool HasEditableLocalIdentity(PSVariable variable) =>
        variable.GetType() == typeof(PSVariable) || TupleIdentity(variable) is not null;

    private static bool SameEditableLocal(PSVariable original, PSVariable candidate)
    {
        if (ReferenceEquals(original, candidate)) return true;
        // Get-Variable creates new wrappers for tuple-backed locals. Match the tuple and slot,
        // never just the name. Unknown SDK layouts leave these locals read-only.
        return TupleIdentity(original) is { } before && TupleIdentity(candidate) is { } now &&
            ReferenceEquals(before.Tuple, now.Tuple) && before.Index == now.Index;
    }

    private static (object Tuple, int Index)? TupleIdentity(PSVariable variable) =>
        IsTupleDebuggerLocal(variable) && LocalTupleField?.FieldType.FullName == "System.Management.Automation.MutableTuple" &&
        LocalTupleField.GetValue(variable) is { } tuple && LocalTupleIndexField?.GetValue(variable) is int index
            ? (tuple, index) : null;

    private static bool IsDebuggerEditableScalar(Type type) =>
        IsCollectionScalar(type) || type == typeof(DateTime) || type == typeof(DateTimeOffset) ||
        type == typeof(TimeSpan) || type == typeof(Guid);

    private static bool SameEditableScalar(object? left, object? right) => (left, right) switch
    {
        (DateTime a, DateTime b) => a.Kind == b.Kind && a.Ticks == b.Ticks,
        (DateTimeOffset a, DateTimeOffset b) => a.EqualsExact(b),
        _ => SameCollectionValue(left, right)
    };

    private static bool TryParseDebuggerScalar(string text, Type type, out object? value)
    {
        if (IsCollectionScalar(type)) return TryParseCollectionItem(text, type, out value);
        value = null;
        if (text.Length > MaxEditableCollectionTextLength) return false;
        var culture = CultureInfo.InvariantCulture;
        if (type == typeof(DateTime) && DateTime.TryParseExact(text, "O", culture, DateTimeStyles.RoundtripKind, out var date))
            value = date;
        if (type == typeof(DateTimeOffset) && DateTimeOffset.TryParseExact(text, "O", culture, DateTimeStyles.None, out var offset))
            value = offset;
        if (type == typeof(TimeSpan) && TimeSpan.TryParseExact(text, "c", culture, out var duration))
            value = duration;
        if (type == typeof(Guid) && Guid.TryParseExact(text, "D", out var guid))
            value = guid;
        return value is not null;
    }

    private bool TryClaimEditableDebuggerLocal(DebugStopInfo stop, DebugVariableInfo local, out DebuggerLocalEditSlot slot,
        out CallStackFrame frame)
    {
        if (TryClaimInspectorStop(stop) && _currentDebugStopInfo is { ActiveFrameIndex: 0, IsAttachedRunspace: false } &&
            _debuggerLocalEditSlots?.TryGetValue(local, out var current) == true &&
            _runspace.Debugger.GetCallStack().FirstOrDefault() is { } active && OwnsEditableLocalScope(active))
        {
            slot = current;
            frame = active;
            return true;
        }
        slot = null!;
        frame = null!;
        return false;
    }

    public Task<DebuggerLocalEditResult> SetDebuggerLocalValueAsync(DebugStopInfo stop, int frameIndex,
        DebugVariableInfo local, string text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (stop.StopId == 0 || stop.IsAttachedRunspace || frameIndex != 0 || !local.CanSetValue ||
            local.RawValue is not { } raw || !IsDebuggerEditableScalar(raw.GetType()))
        {
            return Task.FromResult(RetiredLocalEdit);
        }

        if (!TryParseDebuggerScalar(text, raw.GetType(), out var value))
        {
            return Task.FromResult(new DebuggerLocalEditResult(false, $"Enter a valid {raw.GetType().Name} literal."));
        }

        return TryQueueDebuggerOperation(() => SetDebuggerLocalWhileStopped(stop, local, value!, cancellationToken), cancellationToken,
            invalidatesSignatures: true, expectedStopId: stop.StopId, onRetired: static () => RetiredLocalEdit)
            ?? Task.FromResult(RetiredLocalEdit);
    }

    private DebuggerLocalEditResult SetDebuggerLocalWhileStopped(DebugStopInfo stop, DebugVariableInfo local, object value,
        CancellationToken cancellationToken)
    {
        if (!TryClaimEditableDebuggerLocal(stop, local, out var slot, out var currentFrame) || !local.CanSetValue)
        {
            return RetiredLocalEdit;
        }

        return RunPrivateInspectorOperation(() =>
        {
            var variable = GetVerifiedDebuggerScope(1, currentFrame)?.FirstOrDefault(candidate =>
                candidate.Name.Equals(local.Name, StringComparison.OrdinalIgnoreCase) &&
                SameEditableLocal(slot.Variable, candidate) && CanEditDebuggerLocal(candidate, local) &&
                SameEditableScalar(local.RawValue, candidate.Value));
            cancellationToken.ThrowIfCancellationRequested();
            if (variable is null || !TryClaimInspectorStop(stop))
            {
                return RetiredLocalEdit;
            }

            if (SameEditableScalar(local.RawValue, value))
            {
                return new DebuggerLocalEditResult(true);
            }

            RetireInspectorCollectionDrafts();
            try
            {
                variable.Value = value;
            }
            catch (Exception error) when (error is RuntimeException or InvalidCastException)
            {
                return new DebuggerLocalEditResult(false, error.Message);
            }

            return new DebuggerLocalEditResult(true, RefreshedStop: BuildCurrentDebugStopInfo());
        });
    }

    private sealed record DebuggerLocalEditSlot(PSVariable Variable, CollectionEditState? Collection);
}
