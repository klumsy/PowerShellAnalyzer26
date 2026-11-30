using System.Management.Automation;

namespace PowerShellAnalyzer.Application.Services;

public static class ResultPropertyReadPolicy
{
    public const string DeferredValue = "<inspect live>";

    // Background projections have no owning execution context. Do not run scripts, code
    // properties, aliases that can hide either, or subclasses of the direct note property.
    public static bool IsContextFree(PSPropertyInfo property) =>
        property is PSProperty || property.GetType() == typeof(PSNoteProperty);
}
