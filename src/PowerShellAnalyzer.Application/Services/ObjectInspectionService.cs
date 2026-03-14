using System.Collections;
using System.Management.Automation;
using System.Xml;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public sealed class ObjectInspectionService : IObjectInspectionService
{
    public ObjectInspectionSnapshot Inspect(object value, int maxDepth = 3, int maxChildren = 20)
    {
        ArgumentNullException.ThrowIfNull(value);

        var summaryEntries = BuildSummaryEntries(value, maxChildren);
        var tree = BuildTree(value, value.GetType().Name, depth: 0, maxDepth, maxChildren, new HashSet<object>(ReferenceEqualityComparer.Instance));
        var detailsText = SafeToString(value);

        return new ObjectInspectionSnapshot(detailsText, summaryEntries, tree);
    }

    private static IReadOnlyList<ObjectInspectionEntry> BuildSummaryEntries(object value, int maxChildren)
    {
        var entries = new List<ObjectInspectionEntry>();
        foreach (var property in GetPowerShellProperties(value).Take(maxChildren))
        {
            string text;

            try
            {
                text = SafeToString(property.Value);
            }
            catch (Exception exception)
            {
                text = $"<error: {exception.Message}>";
            }

            entries.Add(new ObjectInspectionEntry(property.Name, text));
        }

        return entries;
    }

    private static IReadOnlyList<ObjectInspectionNode> BuildTree(
        object? value,
        string name,
        int depth,
        int maxDepth,
        int maxChildren,
        HashSet<object> visited)
    {
        if (value is null)
        {
            return [new ObjectInspectionNode(name, "null", "<null>", [])];
        }

        var type = value.GetType();
        var displayValue = SafeToString(value);

        if (depth >= maxDepth || IsLeafValue(type))
        {
            return [new ObjectInspectionNode(name, type.Name, displayValue, [])];
        }

        if (!type.IsValueType)
        {
            if (!visited.Add(value))
            {
                return [new ObjectInspectionNode(name, type.Name, "<cycle>", [])];
            }
        }

        var children = new List<ObjectInspectionNode>();

        if (value is IDictionary dictionary)
        {
            foreach (DictionaryEntry entry in dictionary.Cast<DictionaryEntry>().Take(maxChildren))
            {
                children.AddRange(BuildTree(entry.Value, entry.Key?.ToString() ?? "<key>", depth + 1, maxDepth, maxChildren, visited));
            }
        }
        else if (value is not string && value is not XmlNode && value is IEnumerable enumerable)
        {
            var index = 0;
            foreach (var item in enumerable.Cast<object?>().Take(maxChildren))
            {
                children.AddRange(BuildTree(item, $"[{index}]", depth + 1, maxDepth, maxChildren, visited));
                index++;
            }
        }
        else
        {
            foreach (var property in GetPowerShellProperties(value).Take(maxChildren))
            {
                object? childValue;

                try
                {
                    childValue = property.Value;
                }
                catch (Exception exception)
                {
                    children.Add(new ObjectInspectionNode(property.Name, property.TypeNameOfValue ?? property.MemberType.ToString(), $"<error: {exception.Message}>", []));
                    continue;
                }

                children.AddRange(BuildTree(childValue, property.Name, depth + 1, maxDepth, maxChildren, visited));
            }
        }

        return [new ObjectInspectionNode(name, type.Name, displayValue, children)];
    }

    private static IEnumerable<PSPropertyInfo> GetPowerShellProperties(object value) =>
        PSObject.AsPSObject(value).Properties
            .Where(static property => property is not null && property.IsGettable);

    private static bool IsLeafValue(Type type) =>
        type.IsPrimitive ||
        type.IsEnum ||
        type == typeof(string) ||
        type == typeof(DateTime) ||
        type == typeof(DateTimeOffset) ||
        type == typeof(TimeSpan) ||
        type == typeof(Guid) ||
        type == typeof(decimal);

    private static string SafeToString(object? value)
    {
        try
        {
            return value?.ToString() ?? "<null>";
        }
        catch (Exception exception)
        {
            return $"<error: {exception.Message}>";
        }
    }
}
