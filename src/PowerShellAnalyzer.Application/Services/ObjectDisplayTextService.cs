using System.Management.Automation;
using PowerShellAnalyzer.Application.Abstractions;

namespace PowerShellAnalyzer.Application.Services;

public sealed class ObjectDisplayTextService : IObjectDisplayTextService
{
    private static readonly string[] PreferredIdentityProperties =
    [
        "Name",
        "DisplayName",
        "FullName",
        "Path",
        "PSPath",
        "Id",
        "Key",
        "Title",
        "Value"
    ];

    public string DescribeIdentity(object? value)
    {
        if (value is null)
        {
            return "<null>";
        }

        if (value is string text)
        {
            return text;
        }

        var psObject = PSObject.AsPSObject(value);
        var baseObject = psObject.BaseObject ?? value;
        var type = baseObject.GetType();

        if (TryGetMeaningfulString(baseObject, psObject, type, out var displayText))
        {
            return displayText;
        }

        if (TryGetDefaultDisplayPropertyValue(psObject, type, out displayText))
        {
            return displayText;
        }

        foreach (var propertyName in PreferredIdentityProperties)
        {
            if (TryGetPropertyValue(psObject, propertyName, type, out displayText))
            {
                return displayText;
            }
        }

        if (TryGetDefaultDisplayPropertySetValue(psObject, type, out displayText))
        {
            return displayText;
        }

        if (TryGetPropertySummary(psObject, type, out displayText))
        {
            return displayText;
        }

        return type.Name;
    }

    private static bool TryGetMeaningfulString(object baseObject, PSObject psObject, Type type, out string displayText)
    {
        var candidates = new[]
        {
            SafeToString(baseObject),
            ReferenceEquals(baseObject, psObject) ? string.Empty : SafeToString(psObject)
        };

        foreach (var candidate in candidates)
        {
            if (IsMeaningful(candidate, type, psObject))
            {
                displayText = candidate.Trim();
                return true;
            }
        }

        displayText = string.Empty;
        return false;
    }

    private static bool TryGetDefaultDisplayPropertyValue(PSObject psObject, Type type, out string displayText)
    {
        var standardMembers = psObject.Members["PSStandardMembers"] as PSMemberSet;
        var propertyName = GetMemberStringValue(standardMembers?.Members["DefaultDisplayProperty"]);
        if (!string.IsNullOrWhiteSpace(propertyName) &&
            TryGetPropertyValue(psObject, propertyName, type, out displayText))
        {
            return true;
        }

        displayText = string.Empty;
        return false;
    }

    private static bool TryGetDefaultDisplayPropertySetValue(PSObject psObject, Type type, out string displayText)
    {
        var standardMembers = psObject.Members["PSStandardMembers"] as PSMemberSet;
        if (standardMembers?.Members["DefaultDisplayPropertySet"] is not PSPropertySet propertySet)
        {
            displayText = string.Empty;
            return false;
        }

        var values = propertySet.ReferencedPropertyNames
            .Select(propertyName => TryGetPropertyValue(psObject, propertyName, type, out var text) ? text : null)
            .Where(static text => !string.IsNullOrWhiteSpace(text))
            .Take(3)
            .ToArray();

        if (values.Length == 0)
        {
            displayText = string.Empty;
            return false;
        }

        displayText = string.Join(" | ", values);
        return true;
    }

    private static bool TryGetPropertySummary(PSObject psObject, Type type, out string displayText)
    {
        var summaryParts = psObject.Properties
            .Where(static property => property is not null && property.IsGettable)
            .Where(static property => property.Name is not "PSComputerName" and not "RunspaceId")
            .Select(property =>
            {
                try
                {
                    var text = FormatPropertyValue(property.Value);
                    return IsMeaningful(text, type, psObject) ? $"{property.Name}={text}" : null;
                }
                catch
                {
                    return null;
                }
            })
            .Where(static text => !string.IsNullOrWhiteSpace(text))
            .Take(3)
            .ToArray();

        if (summaryParts.Length == 0)
        {
            displayText = string.Empty;
            return false;
        }

        displayText = string.Join("; ", summaryParts);
        return true;
    }

    private static bool TryGetPropertyValue(PSObject psObject, string propertyName, Type type, out string displayText)
    {
        var property = psObject.Properties[propertyName];
        if (property is null || !property.IsGettable)
        {
            displayText = string.Empty;
            return false;
        }

        try
        {
            var text = FormatPropertyValue(property.Value);
            if (!IsMeaningful(text, type, psObject))
            {
                displayText = string.Empty;
                return false;
            }

            displayText = text.Trim();
            return true;
        }
        catch
        {
            displayText = string.Empty;
            return false;
        }
    }

    private static string? GetMemberStringValue(PSMemberInfo? member)
    {
        if (member is PSPropertyInfo propertyInfo && propertyInfo.IsGettable)
        {
            return propertyInfo.Value?.ToString();
        }

        return null;
    }

    private static string FormatPropertyValue(object? value)
    {
        return value switch
        {
            null => string.Empty,
            string text => text,
            IEnumerable<object?> sequence => string.Join(", ", sequence.Take(3).Select(item => SafeToString(item))),
            _ => SafeToString(value)
        };
    }

    private static bool IsMeaningful(string? text, Type type, PSObject psObject)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (string.Equals(trimmed, type.Name, StringComparison.Ordinal) ||
            string.Equals(trimmed, type.FullName, StringComparison.Ordinal))
        {
            return false;
        }

        if (psObject.TypeNames.Any(typeName => string.Equals(trimmed, typeName, StringComparison.Ordinal)))
        {
            return false;
        }

        return true;
    }

    private static string SafeToString(object? value)
    {
        try
        {
            return value?.ToString() ?? string.Empty;
        }
        catch (Exception exception)
        {
            return $"<error: {exception.Message}>";
        }
    }
}
