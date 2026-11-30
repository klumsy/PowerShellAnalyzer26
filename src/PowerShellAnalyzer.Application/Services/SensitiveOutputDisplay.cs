using System.Management.Automation;
using System.Security;

namespace PowerShellAnalyzer.Application.Services;

public static class SensitiveOutputDisplay
{
    public static string? GetMarker(object? value) => (value is PSObject wrapped ? wrapped.BaseObject : value) switch
    {
        PSCredential => "<credential>",
        SecureString => "<secure value>",
        _ => null
    };
}
