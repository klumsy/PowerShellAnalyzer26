using System.Collections;
using System.Management.Automation;
using Microsoft.PowerShell.Commands;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    public Task<ProviderValueCapture> TryCaptureProviderValueAsync(ProviderLocationContext context, string literalPath,
        CancellationToken cancellationToken = default) => ProviderValueCapture.KindOf(literalPath) is { } kind
        ? RunIdleProviderQueryAsync(context, ProviderValueCapture.Unavailable,
            () => RunWithoutBreakpoints(() => CaptureProviderValue(literalPath, kind, cancellationToken)),
            _ => MissingProviderValue, cancellationToken)
        : Task.FromResult(ProviderValueCapture.Unsupported);

    private static readonly ProviderValueCapture MissingProviderValue =
        new(null, "PowerShell could not read the exact provider item. It may have been removed or changed.");

    private ProviderValueCapture CaptureProviderValue(string path, ProviderValueKind kind, CancellationToken token)
    {
        var expectedType = kind switch
        {
            ProviderValueKind.Variable => typeof(VariableProvider),
            ProviderValueKind.Alias => typeof(AliasProvider),
            ProviderValueKind.Function => typeof(FunctionProvider),
            ProviderValueKind.Environment => typeof(EnvironmentProvider),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        var separator = path.IndexOf("::", StringComparison.Ordinal);
        var qualifier = path[..separator];
        var name = path[(separator + 2)..];
        var session = _runspace.SessionStateProxy;
        var providers = session.Provider.Get(qualifier);
        if (providers.Count != 1 || providers[0].ImplementingType != expectedType)
            return ProviderValueCapture.Unsupported;

        var records = session.InvokeProvider.Item.Get([path], force: true, literalPath: true);
        var comparison = kind == ProviderValueKind.Environment && !OperatingSystem.IsWindows()
            ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        if (records.Count != 1 || records[0] is not { } record ||
            ReadNote(record, "PSProvider") is not ProviderInfo provider || provider.ImplementingType != expectedType ||
            ReadNote(record, "PSPath") is not string resolved ||
            !resolved.StartsWith(qualifier + "::", StringComparison.OrdinalIgnoreCase) ||
            !resolved.AsSpan(separator + 2).Equals(name, comparison))
            return MissingProviderValue;

        object? value;
        var label = "Value";
        switch (record.BaseObject)
        {
            case PSVariable variable when kind == ProviderValueKind.Variable && variable.GetType() == typeof(PSVariable):
                // PSVariable.Value is virtual; do not read engine-backed or user-defined overrides.
                value = variable.Value;
                break;
            case AliasInfo alias when kind == ProviderValueKind.Alias && alias.GetType() == typeof(AliasInfo):
                label = "Target";
                value = alias.Definition;
                break;
            case FunctionInfo function when kind == ProviderValueKind.Function &&
                (function.GetType() == typeof(FunctionInfo) || function.GetType() == typeof(FilterInfo)):
                label = "Definition";
                value = function.Definition;
                break;
            case DictionaryEntry { Value: string text } when kind == ProviderValueKind.Environment:
                value = text;
                break;
            default:
                return ProviderValueCapture.Unsupported;
        }

        var snapshot = ResultSnapshotProjection.Capture([value], 1, token);
        if (snapshot.Roots.Count == 1)
            snapshot = snapshot with { Roots = [snapshot.Roots[0] with { Name = label }] };
        return new(snapshot, null);
    }
}
