using System.Globalization;
using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

internal static class DebuggerLocalPreview
{
    public static DebugVariableInfo Capture(string name, object? rawValue)
    {
        var (typeName, display) = Describe(rawValue);
        return new DebugVariableInfo(name, typeName, display ?? "<type only>", rawValue, IsTypeOnly: display is null);
    }

    internal static (string TypeName, string? DisplayValue) Describe(object? rawValue)
    {
        // BaseObject bypasses ETS members, including script properties and methods.
        var value = rawValue is PSObject wrapper ? wrapper.BaseObject : rawValue;
        var type = value?.GetType();
        var typeName = type?.FullName ?? type?.Name ?? "null";
        var display = value switch
        {
            null => "<null>",
            string text => text,
            char character => character.ToString(),
            bool boolean => boolean.ToString(),
            byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal
                => ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture),
            DateTime date => date.ToString("O", CultureInfo.InvariantCulture),
            DateTimeOffset date => date.ToString("O", CultureInfo.InvariantCulture),
            TimeSpan duration => duration.ToString("c", CultureInfo.InvariantCulture),
            Guid id => id.ToString("D"),
            _ => null
        };

        return (typeName, display);
    }
}
