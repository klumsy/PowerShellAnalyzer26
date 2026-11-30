using System.Collections;
using System.Collections.Specialized;
using System.Globalization;
using System.Management.Automation;
using System.Xml;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public sealed class ObjectInspectionService : IObjectInspectionService
{
    public ObjectInspectionSnapshot Inspect(object value, int maxDepth = 3, int maxChildren = 20,
        bool previewOnly = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        var projection = new Projection(maxDepth, maxChildren, previewOnly, cancellationToken);
        var target = PSObject.AsPSObject(value);
        var entries = projection.ReadProperties(target);
        var details = target.BaseObject is PSCustomObject
            ? DescribePropertyBag(entries)
            : DescribeValue(value, previewOnly);
        var tree = projection.BuildNode(value, target.BaseObject.GetType().Name, details, 0, entries);
        var typeName = target.TypeNames.FirstOrDefault() ?? target.BaseObject.GetType().FullName ?? tree.TypeName;
        var raw = !previewOnly && target.BaseObject is XmlNode xml ? xml.OuterXml : details;
        return new ObjectInspectionSnapshot(details, entries, [tree], typeName, raw, previewOnly);
    }

    private sealed class Projection(int maxDepth, int maxChildren, bool previewOnly, CancellationToken cancellationToken)
    {
        private readonly HashSet<object> _ancestors = new(ReferenceEqualityComparer.Instance);

        public IReadOnlyList<ObjectInspectionEntry> ReadProperties(PSObject target, int? limit = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // While another pipeline owns the session, only read direct ETS notes from property bags.
            if (previewOnly && target.BaseObject is not PSCustomObject)
            {
                return [];
            }

            var result = new List<ObjectInspectionEntry>();
            foreach (var property in target.Properties)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (result.Count == limit)
                {
                    break;
                }

                try
                {
                    if (previewOnly && property.GetType() != typeof(PSNoteProperty) || !property.IsGettable)
                    {
                        continue;
                    }
                    var raw = property.Value;
                    var unwrapped = raw is PSObject { BaseObject: not PSCustomObject } wrapper ? wrapper.BaseObject : raw;
                    var type = ResolveValueType(target, property, unwrapped);
                    result.Add(new ObjectInspectionEntry(property.Name, DescribeValue(raw, previewOnly),
                        raw, type, !previewOnly && property.IsSettable));
                }
                catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    result.Add(new ObjectInspectionEntry(property.Name, $"<error: {error.Message}>", IsError: true));
                }
            }

            return result.AsReadOnly();
        }

        public ObjectInspectionNode BuildNode(object? value, string name, string display, int depth,
            IReadOnlyList<ObjectInspectionEntry>? knownProperties = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (value is null)
            {
                return new(name, "null", "<null>", []);
            }

            var target = PSObject.AsPSObject(value);
            var raw = target.BaseObject;
            var type = raw.GetType();
            if (depth >= maxDepth || IsScalar(type))
            {
                return new(name, type.Name, display, []);
            }

            // All PSCustomObject wrappers share a base marker, so those use the wrapper as identity.
            var identity = raw is PSCustomObject ? target : raw;
            if (!_ancestors.Add(identity))
            {
                return new(name, type.Name, "<cycle>", []);
            }

            var children = new List<ObjectInspectionNode>();
            try
            {
                if (raw is IDictionary dictionary && (!previewOnly || type == typeof(Hashtable) || type == typeof(OrderedDictionary)))
                {
                    foreach (DictionaryEntry entry in dictionary.Cast<DictionaryEntry>().Take(maxChildren))
                    {
                        var key = DescribeValue(entry.Key, previewOnly);
                        children.Add(BuildNode(entry.Value, key, DescribeValue(entry.Value, previewOnly), depth + 1));
                    }
                }
                else if (raw is IEnumerable enumerable && raw is not XmlNode && (!previewOnly || raw is Array))
                {
                    foreach (var item in enumerable.Cast<object?>().Take(maxChildren))
                    {
                        children.Add(BuildNode(item, $"[{children.Count}]", DescribeValue(item, previewOnly), depth + 1));
                    }
                }
                else
                {
                    var properties = knownProperties ?? ReadProperties(target, maxChildren);
                    foreach (var entry in properties.Take(maxChildren))
                    {
                        children.Add(entry.IsError
                            ? new(entry.Name, entry.ValueType?.Name ?? string.Empty, entry.Value, [])
                            : BuildNode(entry.RawValue, entry.Name, entry.Value, depth + 1));
                    }
                }
            }
            catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                children.Add(new("(read failed)", string.Empty, $"<error: {error.Message}>", []));
            }
            finally
            {
                _ancestors.Remove(identity);
            }

            return new(name, type.Name, display, children.AsReadOnly());
        }
    }

    private static Type? ResolveValueType(PSObject target, PSPropertyInfo property, object? value)
    {
        if (property is PSProperty && property.IsSettable)
        {
            var declared = target.BaseObject.GetType().GetProperties().FirstOrDefault(member =>
                member.Name == property.Name && member.GetSetMethod() is not null && member.GetIndexParameters().Length == 0)?.PropertyType;
            if (declared is not null && declared != typeof(object))
            {
                return declared;
            }
        }

        return value?.GetType();
    }

    private static bool IsScalar(Type type) =>
        type.IsPrimitive || type.IsEnum || type == typeof(string) ||
        type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(TimeSpan) ||
        type == typeof(Guid) || type == typeof(decimal);

    private static string DescribePropertyBag(IReadOnlyList<ObjectInspectionEntry> entries) =>
        entries.Count == 0 ? "PSCustomObject" : $"@{{{string.Join("; ", entries.Take(4).Select(entry => $"{entry.Name}={entry.Value}"))}}}";

    private static string DescribeValue(object? value, bool previewOnly)
    {
        var raw = value is PSObject wrapper ? wrapper.BaseObject : value;
        if (raw is null)
        {
            return "<null>";
        }

        if (raw is PSCustomObject)
        {
            return "PSCustomObject";
        }

        if (raw is Array array)
        {
            return $"[{array.Length} items]";
        }

        if (previewOnly && !IsScalar(raw.GetType()))
        {
            return raw.GetType().Name;
        }

        try
        {
            return raw is IFormattable formattable
                ? formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty
                : raw.ToString() ?? string.Empty;
        }
        catch (Exception error)
        {
            return $"<error: {error.Message}>";
        }
    }
}
