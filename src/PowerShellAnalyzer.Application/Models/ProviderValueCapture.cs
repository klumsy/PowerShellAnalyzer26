namespace PowerShellAnalyzer.Application.Models;

public enum ProviderValueKind { Variable, Alias, Function, Environment }

public sealed record ProviderValueCapture(ResultSnapshot? Snapshot, string? Error)
{
    public static ProviderValueCapture Unavailable { get; } =
        new(null, "The runspace is no longer idle. Try again after execution finishes.");

    public static ProviderValueCapture Unsupported { get; } =
        new(null, "This provider item cannot be inspected directly. Use its Get-Item command instead.");

    public static ProviderValueKind? KindOf(string? path)
    {
        if (path is not { Length: > 0 and <= 32768 } ||
            path.IndexOf("::", StringComparison.Ordinal) is not (> 0 and var separator))
            return null;

        // Admit a single native name, not a drive, secondary qualifier or navigable path.
        var name = path.AsSpan(separator + 2);
        if (name.IsEmpty || name.SequenceEqual(".") || name.SequenceEqual("..") ||
            name.IndexOfAny(":/\\\0") >= 0)
            return null;

        var qualifier = path.AsSpan(0, separator);
        if (qualifier.Equals(@"Microsoft.PowerShell.Core\Variable", StringComparison.OrdinalIgnoreCase)) return ProviderValueKind.Variable;
        if (qualifier.Equals(@"Microsoft.PowerShell.Core\Alias", StringComparison.OrdinalIgnoreCase)) return ProviderValueKind.Alias;
        if (qualifier.Equals(@"Microsoft.PowerShell.Core\Function", StringComparison.OrdinalIgnoreCase)) return ProviderValueKind.Function;
        if (qualifier.Equals(@"Microsoft.PowerShell.Core\Environment", StringComparison.OrdinalIgnoreCase)) return ProviderValueKind.Environment;
        return null;
    }
}
