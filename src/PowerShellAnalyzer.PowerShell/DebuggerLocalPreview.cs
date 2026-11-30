using System.Globalization;
using System.Management.Automation;
using System.Text;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.PowerShell;

internal static class DebuggerLocalPreview
{
    internal const int MaximumArrayItems = 8;
    internal const int MaximumQuotedArrayItemLength = 32;

    public static DebugVariableInfo Capture(string name, object? rawValue)
    {
        var (typeName, display, summary) = DescribeValue(rawValue);
        return new DebugVariableInfo(name, typeName, display ?? "<type only>", rawValue, IsTypeOnly: display is null)
            { IsSummary = summary };
    }

    internal static (string TypeName, string? DisplayValue) Describe(object? rawValue)
    {
        var (typeName, display, _) = DescribeValue(rawValue);
        return (typeName, display);
    }

    internal static bool TryGetScalarSnapshot(object? rawValue, out object? scalar)
    {
        scalar = Unwrap(rawValue);
        if (FormatScalar(scalar) is not null)
        {
            return true;
        }
        scalar = null;
        return false;
    }

    private static (string TypeName, string? DisplayValue, bool IsSummary) DescribeValue(object? rawValue)
    {
        var value = Unwrap(rawValue);
        var type = value?.GetType();
        var typeName = type?.FullName ?? type?.Name ?? "null";
        if (value is Array array && type!.IsSZArray && IsPreviewElementType(type.GetElementType()))
        {
            return (typeName, FormatArray(array), true);
        }
        return (typeName, FormatScalar(value), false);
    }

    // BaseObject bypasses ETS members, including script properties and methods.
    private static object? Unwrap(object? rawValue) => rawValue is PSObject wrapper ? wrapper.BaseObject : rawValue;

    private static string? FormatScalar(object? value) => value switch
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

    private static bool IsPreviewElementType(Type? type) => type == typeof(object) || type == typeof(string) ||
        type == typeof(char) || type == typeof(bool) || type == typeof(byte) || type == typeof(sbyte) ||
        type == typeof(short) || type == typeof(ushort) || type == typeof(int) || type == typeof(uint) ||
        type == typeof(long) || type == typeof(ulong) || type == typeof(float) || type == typeof(double) ||
        type == typeof(decimal) || type == typeof(DateTime) || type == typeof(DateTimeOffset) ||
        type == typeof(TimeSpan) || type == typeof(Guid);

    private static string FormatArray(Array array)
    {
        var count = Math.Min(array.Length, MaximumArrayItems);
        var preview = new StringBuilder("[");
        for (var index = 0; index < count; index++)
        {
            if (index != 0)
            {
                preview.Append(", ");
            }
            // Only index the real array; don't traverse nested values or enumerate user objects.
            var item = Unwrap(array.GetValue(index));
            preview.Append(item switch
            {
                string text => QuoteArrayItem(text),
                char character => QuoteArrayItem(character.ToString()),
                _ => SensitiveOutputDisplay.GetMarker(item) ?? FormatScalar(item) ?? "<type only>"
            });
        }
        if (count != array.Length)
        {
            preview.Append(", ...");
        }
        return preview.Append("] (").Append(array.Length.ToString(CultureInfo.InvariantCulture))
            .Append(array.Length == 1 ? " item)" : " items)").ToString();
    }

    private static string QuoteArrayItem(string text)
    {
        var quoted = new StringBuilder("\"");
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            var part = character switch
            {
                '\\' => "\\\\",
                '"' => "\\\"",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ when char.IsControl(character) || char.IsSurrogate(character) ||
                    char.GetUnicodeCategory(character) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator =>
                    "\\u" + ((int)character).ToString("X4", CultureInfo.InvariantCulture),
                _ => character.ToString()
            };
            if (quoted.Length + part.Length + 1 > MaximumQuotedArrayItemLength)
            {
                return quoted.Append("\"...").ToString();
            }
            quoted.Append(part);
        }
        return quoted.Append('"').ToString();
    }
}
