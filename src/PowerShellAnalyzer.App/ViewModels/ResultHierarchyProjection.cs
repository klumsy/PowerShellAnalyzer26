using System.Collections;
using System.Globalization;
using System.Management.Automation;
using System.Xml;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.ViewModels;

internal static class ResultHierarchyProjection
{
    private const int PageSize = 24;
    private static readonly ObjectDisplayTextService PassiveLabels = new();

    public static HierarchicalResultNodeViewModel Project(int outputIndex, object? value)
    {
        var name = IndexName(outputIndex);
        try
        {
            return ProjectNode(name, value, ancestors: null, ResultHierarchyRowShape.Sequence);
        }
        catch (Exception error)
        {
            return new(name, value?.GetType().Name ?? "null", $"<error: {error.Message}>", value);
        }
    }

    internal static HierarchicalResultNodeViewModel ProjectConfirmedSlot(string name, string typeName, string contents,
        object? value, ResultHierarchyRowShape rowShape)
    {
        var raw = value is PSObject wrapper ? wrapper.BaseObject : value;
        var node = raw is PSCustomObject or Array || raw is IDictionary dictionary && IsDictionaryNoteShape(dictionary.GetType())
            ? ProjectNode(name, value, ancestors: null, rowShape)
            : new(name, raw?.GetType().Name ?? typeName, contents, value, shape: rowShape);
        node.IsStringDictionaryKey = rowShape == ResultHierarchyRowShape.Dictionary;
        return node;
    }

    private static HierarchicalResultNodeViewModel ProjectNode(
        string name, object? value, Ancestor? ancestors, ResultHierarchyRowShape rowShape)
    {
        if (value is null)
        {
            return new(name, "null", "<null>", shape: rowShape);
        }

        var shape = value is PSObject wrapper ? wrapper.BaseObject : value;
        var type = shape.GetType();
        if (SensitiveOutputDisplay.GetMarker(value) is { } marker)
        {
            return new(name, type.Name, marker, value, shape: rowShape);
        }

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
            ProjectNode(childName, childValue, branch, shape);

        if (shape is IDictionary dictionary)
        {
            var count = dictionary.Count;
            return new(name, type.Name, DescribeCount(count), value,
                count > 0 ? new PageReader(dictionary.GetEnumerator, (item, _) =>
                {
                    var entry = (DictionaryEntry)item!;
                    var key = entry.Key is { } rawKey
                        ? SensitiveOutputDisplay.GetMarker(rawKey) ?? rawKey.ToString() ?? "<key>"
                        : "<key>";
                    var child = Child(key, entry.Value, ResultHierarchyRowShape.Dictionary);
                    child.IsStringDictionaryKey = entry.Key is string;
                    return child;
                }, ResultHierarchyRowShape.Dictionary, IsPageableCollection(type)).Read : null,
                shape: rowShape);
        }

        if (shape is IEnumerable sequence and not string and not XmlNode)
        {
            var count = (shape as ICollection)?.Count;
            return new(name, type.Name, count is int size ? DescribeCount(size) : "[Collection]", value,
                count != 0
                    ? new PageReader(sequence.GetEnumerator, (item, index) => Child(IndexName(index), item, ResultHierarchyRowShape.Sequence),
                        ResultHierarchyRowShape.Sequence, IsPageableCollection(type)).Read
                    : null, shape: rowShape);
        }

        var contents = SafeDisplay(value);
        if (IsLeaf(type))
        {
            return new(name, type.Name, contents, value, shape: rowShape);
        }

        var properties = PSObject.AsPSObject(value).Properties
            .Where(static property => !ResultPropertyReadPolicy.IsContextFree(property) || property.IsGettable);
        return new(name, type.Name, contents, value,
            properties.Any() ? new PageReader(properties.GetEnumerator, (item, _) => ReadProperty((PSPropertyInfo)item!),
                ResultHierarchyRowShape.Properties, resumable: true).Read : null,
            shape: rowShape) { HasPassiveObjectCaption = shape is PSCustomObject };

        HierarchicalResultNodeViewModel ReadProperty(PSPropertyInfo property)
        {
            if (!ResultPropertyReadPolicy.IsContextFree(property))
            {
                return new(property.Name, property.MemberType.ToString(), ResultPropertyReadPolicy.DeferredValue,
                    shape: ResultHierarchyRowShape.Properties);
            }

            try
            {
                var child = Child(property.Name, property.Value, ResultHierarchyRowShape.Properties);
                if (property.GetType() == typeof(PSNoteProperty))
                {
                    child.CapturedScalarNoteType = GetScalarType(child.RawValue);
                    var stored = child.RawValue is PSObject wrapper ? wrapper.BaseObject : child.RawValue;
                    child.IsCapturedSequenceNote = stored is Array array && array.GetType().IsSZArray ||
                        stored is IList list && KnownClrList.GetElementType(list.GetType()) is not null;
                    child.IsCapturedDictionaryNote = stored is IDictionary && IsDictionaryNoteShape(stored.GetType());
                }
                return child;
            }
            catch (Exception exception)
            {
                return new(property.Name, property.MemberType.ToString(), $"<error: {exception.Message}>",
                    shape: ResultHierarchyRowShape.Properties);
            }
        }
    }

    private static bool IsDictionaryNoteShape(Type type) =>
        type == typeof(Hashtable) || type == typeof(System.Collections.Specialized.OrderedDictionary) ||
        type.IsGenericType && type.GetGenericTypeDefinition() is var definition &&
        (definition == typeof(Dictionary<,>) || definition == typeof(OrderedDictionary<,>));

    private static bool IsPageableCollection(Type type)
    {
        if (type.IsArray || type == typeof(ArrayList) || type == typeof(Hashtable) ||
            type == typeof(System.Collections.Specialized.OrderedDictionary) || type == typeof(SortedList))
        {
            return true;
        }

        return type.IsGenericType && type.GetGenericTypeDefinition() is var definition &&
            (definition == typeof(List<>) || definition == typeof(Dictionary<,>) || definition == typeof(OrderedDictionary<,>) ||
             definition == typeof(SortedDictionary<,>) || definition == typeof(SortedList<,>));
    }

    private sealed class PageReader(Func<IEnumerator> start, Func<object?, int, HierarchicalResultNodeViewModel> project,
        ResultHierarchyRowShape shape, bool resumable)
    {
        private IEnumerator? _cursor;
        private int _index;

        public IReadOnlyList<HierarchicalResultNodeViewModel> Read(CancellationToken lifetime)
        {
            var rows = new List<HierarchicalResultNodeViewModel>(PageSize + 1);
            var retain = false;
            try
            {
                lifetime.ThrowIfCancellationRequested();
                var hasNext = true;
                if (_cursor is null)
                {
                    _cursor = start();
                    hasNext = _cursor.MoveNext();
                }

                while (hasNext && rows.Count < PageSize)
                {
                    lifetime.ThrowIfCancellationRequested();
                    rows.Add(project(_cursor.Current, _index++));
                    lifetime.ThrowIfCancellationRequested();
                    hasNext = _cursor.MoveNext();
                }

                if (hasNext)
                {
                    // Look ahead by one without projecting its value. Only known managed
                    // enumerators are retained; arbitrary enumerables get one bounded preview.
                    retain = resumable;
                    rows.Add(retain ? HierarchicalResultNodeViewModel.Continuation(shape, Read) :
                        new("...", string.Empty, "Preview limited to 24 items for this enumerable", isPlaceholder: true, shape: shape));
                }
            }
            catch (Exception error) when (error is not OperationCanceledException || !lifetime.IsCancellationRequested)
            {
                if (resumable && error is InvalidOperationException)
                {
                    // A versioned collection can invalidate the saved cursor between pages.
                    // Do not publish the previously looked-ahead item or a partial page.
                    rows.Clear();
                }
                rows.Add(new("...", string.Empty, $"<error: {error.Message}>", isPlaceholder: true, shape: shape));
            }
            finally
            {
                if (!retain)
                {
                    var released = _cursor;
                    _cursor = null;
                    (released as IDisposable)?.Dispose();
                }
            }

            return rows;
        }
    }

    private static string IndexName(int index) => index.ToString(CultureInfo.InvariantCulture);

    internal static string DescribeCount(int count) => $"[{count} item{(count == 1 ? string.Empty : "s")}]";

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

    internal static Type? GetScalarType(object? value)
    {
        var type = (value is PSObject wrapper ? wrapper.BaseObject : value)?.GetType();
        return type is not null && IsLeaf(type) ? type : null;
    }

    private static bool IsLeaf(Type type) => type.IsPrimitive || type.IsEnum || type == typeof(string) ||
        type == typeof(decimal) || type == typeof(DateTime) || type == typeof(DateTimeOffset) ||
        type == typeof(TimeSpan) || type == typeof(Guid);

    private sealed record Ancestor(object Value, Ancestor? Parent);
}
