using System.Management.Automation;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public sealed class ObjectDisplayTextService : IObjectDisplayTextService
{
    private static readonly string[] PreferredIdentityProperties =
    [
        "Name",
        "DisplayName",
        "Label",
        "FullName",
        "Path",
        "PSPath",
        "Id",
        "Key",
        "Title",
        "Category",
        "Value"
    ];

    public string DescribePassiveIdentity(object? value)
    {
        if (value is null)
        {
            return "<null>";
        }

        var raw = value is PSObject wrapper ? wrapper.BaseObject : value;
        if (FormatPassiveValue(raw) is { } text)
        {
            return text;
        }

        if (raw is FileInfo file)
        {
            return file.Name;
        }
        if (raw is DirectoryInfo directory)
        {
            return directory.FullName;
        }

        if (value is PSObject bag && raw is PSCustomObject)
        {
            // A direct note already contains its value. Looking up an adapted property and
            // then calling ToString could run arbitrary code while rendering a picker.
            return DescribePassiveNotes(
                name => bag.Properties[name] is PSNoteProperty note && note.GetType() == typeof(PSNoteProperty)
                    ? FormatPassiveValue(note.Value) : null,
                () => bag.Properties.OfType<PSNoteProperty>().Where(note => note.GetType() == typeof(PSNoteProperty))
                    .Select(note => (note.Name, FormatPassiveValue(note.Value))));
        }

        return raw?.GetType().Name ?? "<null>";
    }

    internal static string DescribeCapturedNoteIdentity(IReadOnlyList<ObjectInspectionEntry> entries) =>
        DescribePassiveNotes(
            name => entries.FirstOrDefault(entry => entry.IsDirectNote && !entry.IsError &&
                string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase)) is { } note
                    ? FormatPassiveValue(note.RawValue) : null,
            () => entries.Where(entry => entry.IsDirectNote && !entry.IsError)
                .Select(note => (note.Name, FormatPassiveValue(note.RawValue))));

    private static string DescribePassiveNotes(Func<string, string?> find, Func<IEnumerable<(string Name, string? Text)>> summarize)
    {
        foreach (var name in PreferredIdentityProperties)
        {
            if (find(name) is { Length: > 0 } label)
            {
                return label;
            }
        }

        var summary = string.Join("; ", summarize().Where(note => !string.IsNullOrWhiteSpace(note.Text))
            .Take(2).Select(note => $"{note.Name}={note.Text}"));
        return summary.Length > 0 ? summary : nameof(PSCustomObject);
    }

    private static string? FormatPassiveValue(object? value)
    {
        if (SensitiveOutputDisplay.GetMarker(value) is { } marker)
        {
            return marker;
        }
        if (value is PSObject wrapper)
        {
            value = wrapper.BaseObject;
        }
        return value switch
        {
            string text => text,
            DateTime or DateTimeOffset or TimeSpan or Guid or decimal or Enum => FormatPropertyValue(value),
            not null when value.GetType().IsPrimitive => FormatPropertyValue(value),
            _ => null
        };
    }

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
        if (SensitiveOutputDisplay.GetMarker(value) is { } marker)
        {
            return marker;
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
            var value = propertyInfo.Value;
            return SensitiveOutputDisplay.GetMarker(value) ?? value?.ToString();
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
            return SensitiveOutputDisplay.GetMarker(value) ?? value?.ToString() ?? string.Empty;
        }
        catch (Exception exception)
        {
            return $"<error: {exception.Message}>";
        }
    }
}
