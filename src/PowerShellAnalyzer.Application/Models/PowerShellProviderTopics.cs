namespace PowerShellAnalyzer.Application.Models;

public static class PowerShellProviderTopics
{
    public const string Prefix = "provider:";

    public static string? CreateQuery(string name, string? module = null) => IsIdentifier(name) &&
        (string.IsNullOrEmpty(module) || IsIdentifier(module))
        ? Prefix + (string.IsNullOrEmpty(module) ? name : $"{module}\\{name}") : null;

    public static string? ReadLookup(string query)
    {
        if (!query.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var lookup = query[Prefix.Length..].Trim();
        var parts = lookup.Split('\\');
        return parts.Length is 1 or 2 && parts.All(IsIdentifier) ? lookup : null;
    }

    public static (string Topic, string Uri)? Reference(string name, string? module)
    {
        var owner = (name.ToUpperInvariant(), module?.ToUpperInvariant()) switch
        {
            ("ALIAS" or "ENVIRONMENT" or "FILESYSTEM" or "FUNCTION" or "VARIABLE" or "REGISTRY", "MICROSOFT.POWERSHELL.CORE")
                => "microsoft.powershell.core",
            ("CERTIFICATE", "MICROSOFT.POWERSHELL.SECURITY") => "microsoft.powershell.security",
            ("WSMAN", "MICROSOFT.WSMAN.MANAGEMENT") => "microsoft.wsman.management",
            _ => null
        };
        if (owner is null) return null;
        var topic = $"about_{name}_provider";
        return (topic, $"https://learn.microsoft.com/powershell/module/{owner}/about/{topic.ToLowerInvariant()}");
    }

    private static bool IsIdentifier(string value) => value.Length is > 0 and <= 128 && char.IsLetterOrDigit(value[0]) &&
        value.All(character => char.IsLetterOrDigit(character) || character is '_' or '-' or '.');
}
