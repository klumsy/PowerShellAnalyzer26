using System.ComponentModel;
using System.Management.Automation;
using System.Reflection;

namespace PowerShellAnalyzer.Application.Services;

internal static class ClrPropertyCategory
{
    private const BindingFlags SdkFields = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly Type PropertyType = typeof(PSProperty);
    private static readonly Type? ClrAdapter = PropertyType.Assembly.GetType("System.Management.Automation.DotNetAdapter");
    private static readonly Type? PropertyCache = ClrAdapter?.GetNestedType("PropertyCacheEntry", BindingFlags.NonPublic);
    private static readonly FieldInfo? Adapter = PropertyType.GetField("adapter", SdkFields);
    private static readonly FieldInfo? AdapterData = PropertyType.GetField("adapterData", SdkFields);
    private static readonly FieldInfo? Member = PropertyCache?.GetField("member", SdkFields);

    public static string? Capture(PSPropertyInfo property)
    {
        // PSProperty's public API doesn't expose its CLR origin. Use the bundled SDK's
        // descriptor only when its identity is known; a name lookup could mislabel an adapted property.
        try
        {
            if (property.GetType() != PropertyType || ClrAdapter is null || PropertyCache is null ||
                Adapter?.GetValue(property)?.GetType() != ClrAdapter ||
                AdapterData?.GetValue(property) is not { } cache || cache.GetType() != PropertyCache ||
                Member?.GetValue(cache) is not PropertyInfo member)
            {
                return null;
            }

            foreach (var attribute in member.GetCustomAttributesData())
            {
                // Do not invoke the attribute constructor, a derived attribute, or its localizer.
                if (attribute.AttributeType == typeof(CategoryAttribute) &&
                    attribute.ConstructorArguments is [{ Value: string label }] &&
                    !string.IsNullOrWhiteSpace(label))
                {
                    return label.Trim();
                }
            }
        }
        catch (Exception error) when (error is FormatException or TypeLoadException or IOException or NotSupportedException
            or MemberAccessException or TargetException)
        {
            // Missing or unreadable optional metadata must not interfere with property capture.
        }
        return null;
    }
}
