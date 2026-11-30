using System.Collections;
using System.Globalization;
using System.Management.Automation;
using System.Xml;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.ViewModels;

internal static class ResultHierarchyProjection
{
    private const int MaxDepth = 4;
    private const int MaxChildren = 24;
    private static readonly ObjectDisplayTextService PassiveLabels = new();

    public static HierarchicalResultNodeViewModel Project(int outputIndex, object? value)
    {
        var name = IndexName(outputIndex);
        try
        {
            return ProjectNode(name, value, depth: 0, ancestors: null, ResultHierarchyRowShape.Sequence);
        }
        catch (Exception error)
        {
            return new(name, value?.GetType().Name ?? "null", $"<error: {error.Message}>", value);
        }
    }

    private static HierarchicalResultNodeViewModel ProjectNode(
        string name, object? value, int depth, Ancestor? ancestors, ResultHierarchyRowShape rowShape)
    {
        if (value is null)
        {
            return new(name, "null", "<null>", shape: rowShape);
        }

        var shape = value is PSObject wrapper ? wrapper.BaseObject : value;
        var type = shape.GetType();
        var identity = shape is PSCustomObject ? value : shape;
        for (var parent = ancestors; parent is not null; parent = parent.Parent)
        {
            if (ReferenceEquals(parent.Value, identity))
            {
                return new(name, type.Name, "<cycle>", value, shape: rowShape);
            }
        }

        var branch = type.IsValueType ? ancestors : new Ancestor(identity, ancestors);
        HierarchicalResultNodeViewModel Child(string childName, object? childValue, ResultHierarchyRowShape shape) =>
            ProjectNode(childName, childValue, depth + 1, branch, shape);

        var canExpand = depth < MaxDepth;
        if (shape is IDictionary dictionary)
        {
            var count = dictionary.Count;
            return new(name, type.Name, DescribeCount(count), value,
                canExpand && count > 0 ? () => ReadChildren(DictionaryChildren(), ResultHierarchyRowShape.Dictionary) : null,
                shape: rowShape);

            IEnumerable<HierarchicalResultNodeViewModel> DictionaryChildren()
            {
                // IDictionary's enumerator yields DictionaryEntry even for generic Dictionary<TKey, TValue>.
                foreach (DictionaryEntry entry in dictionary)
                {
                    yield return Child(entry.Key?.ToString() ?? "<key>", entry.Value, ResultHierarchyRowShape.Dictionary);
                }
            }
        }

        if (shape is IEnumerable sequence and not string and not XmlNode)
        {
            var count = (shape as ICollection)?.Count;
            return new(name, type.Name, count is int size ? DescribeCount(size) : "[Collection]", value,
                canExpand && count != 0
                    ? () => ReadChildren(sequence.Cast<object?>().Select((item, index) =>
                        Child(IndexName(index), item, ResultHierarchyRowShape.Sequence)), ResultHierarchyRowShape.Sequence)
                    : null, shape: rowShape);
        }

        var contents = SafeDisplay(value);
        if (!canExpand || IsLeaf(type))
        {
            return new(name, type.Name, contents, value, shape: rowShape);
        }

        var properties = PSObject.AsPSObject(value).Properties
            .Where(static property => !ResultPropertyReadPolicy.IsContextFree(property) || property.IsGettable)
            .Take(MaxChildren + 1)
            .ToArray();
        return new(name, type.Name, contents, value,
            properties.Length > 0 ? () => ReadChildren(properties.Select(ReadProperty), ResultHierarchyRowShape.Properties) : null,
            shape: rowShape);

        HierarchicalResultNodeViewModel ReadProperty(PSPropertyInfo property)
        {
            if (!ResultPropertyReadPolicy.IsContextFree(property))
            {
                return new(property.Name, property.MemberType.ToString(), ResultPropertyReadPolicy.DeferredValue,
                    shape: ResultHierarchyRowShape.Properties);
            }

            try
            {
                return Child(property.Name, property.Value, ResultHierarchyRowShape.Properties);
            }
            catch (Exception exception)
            {
                return new(property.Name, property.MemberType.ToString(), $"<error: {exception.Message}>",
                    shape: ResultHierarchyRowShape.Properties);
            }
        }
    }

    private static IReadOnlyList<HierarchicalResultNodeViewModel> ReadChildren(
        IEnumerable<HierarchicalResultNodeViewModel> children, ResultHierarchyRowShape shape)
    {
        var rows = new List<HierarchicalResultNodeViewModel>();
        try
        {
            foreach (var row in children)
            {
                if (rows.Count == MaxChildren)
                {
                    rows.Add(new("...", string.Empty, "More items not shown", shape: shape));
                    break;
                }

                rows.Add(row);
            }
        }
        catch (Exception exception)
        {
            rows.Add(new("...", string.Empty, $"<error: {exception.Message}>", shape: shape));
        }

        return rows;
    }

    private static string IndexName(int index) => index.ToString(CultureInfo.InvariantCulture);

    private static string DescribeCount(int count) => $"[{count} item{(count == 1 ? string.Empty : "s")}]";

    private static string SafeDisplay(object value)
    {
        try
        {
            return value is PSObject { BaseObject: PSCustomObject } ? PassiveLabels.DescribePassiveIdentity(value)
                : value.ToString() ?? "<null>";
        }
        catch (Exception exception)
        {
            return $"<error: {exception.Message}>";
        }
    }

    private static bool IsLeaf(Type type) => type.IsPrimitive || type.IsEnum || type == typeof(string) ||
        type == typeof(decimal) || type == typeof(DateTime) || type == typeof(DateTimeOffset) ||
        type == typeof(TimeSpan) || type == typeof(Guid);

    private sealed record Ancestor(object Value, Ancestor? Parent);
}
