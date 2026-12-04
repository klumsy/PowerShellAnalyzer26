using System.Collections;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using System.Management.Automation;
using System.Xml;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public sealed class ObjectInspectionService : IObjectInspectionService
{
    public const int DefaultCaptureDepth = 3;

    public ObjectInspectionSnapshot Inspect(object value, int maxDepth = DefaultCaptureDepth, int maxChildren = 20,
        bool previewOnly = false, CancellationToken cancellationToken = default, bool evaluateDeferred = true)
    {
        ArgumentNullException.ThrowIfNull(value);
        var evaluate = !previewOnly && evaluateDeferred;
        var projection = new Projection(maxDepth, maxChildren, previewOnly, evaluate, cancellationToken);
        var target = PSObject.AsPSObject(value);
        var type = target.BaseObject.GetType();
        var entries = projection.ReadProperties(target);
        var details = target.BaseObject is PSCustomObject
            ? DescribePropertyBag(entries.Take(4))
            : DescribeValue(value, evaluate);
        var tree = projection.BuildNode(value, type.Name, details, CapturedPropertyPath.Root, 0, entries);
        var typeName = (evaluate || target.BaseObject is PSCustomObject ? target.TypeNames.FirstOrDefault() : null)
            ?? type.FullName ?? type.Name;
        var raw = target.BaseObject switch
        {
            XmlNode xml when !previewOnly && (evaluate || type == typeof(XmlDocument)) => xml.OuterXml,
            PSCustomObject => DescribePropertyBag(entries),
            _ => details
        };
        return new ObjectInspectionSnapshot(details, entries, [tree], typeName, raw, previewOnly,
            projection.HasDeferredTreeReads || entries.Any(static entry => entry.IsDeferred))
        {
            PassiveObjectIdentity = target.BaseObject is PSCustomObject
                ? ObjectDisplayTextService.DescribeCapturedNoteIdentity(entries) : null,
            HasDeferredTreeReads = projection.HasDeferredTreeReads
        };
    }

    public ObjectInspectionSnapshot? ReadDeferredProperty(object value, ObjectInspectionSnapshot snapshot, string propertyName,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (snapshot.IsPreview || snapshot.SummaryEntries.FirstOrDefault(entry => entry.Name == propertyName)
                is not { DeferredGetterType: { } getterType } deferred)
        {
            return null;
        }

        var target = PSObject.AsPSObject(value);
        // PSExtended never falls through to an adapted or CLR property when an ETS member was removed.
        if (target.BaseObject is not PSCustomObject || target.Members["PSExtended"] is not PSMemberSet extended ||
            extended.Properties[propertyName] is not { } property || property.GetType() != getterType || !property.IsGettable)
        {
            return null;
        }

        ObjectInspectionEntry captured;
        var needsBulk = snapshot.HasDeferredTreeReads;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var raw = property.Value;
            cancellationToken.ThrowIfCancellationRequested();
            var unwrapped = raw is PSObject { BaseObject: not PSCustomObject } wrapper ? wrapper.BaseObject : raw;
            // Never format or traverse arbitrary objects returned by an isolated getter.
            captured = new(propertyName, DescribeValue(raw, evaluate: false), raw, unwrapped?.GetType(), property.IsSettable)
            {
                CapturedValue = CaptureReusableValue(raw),
                ComparisonKind = GetComparisonKind(raw)
            };
            needsBulk |= unwrapped is not null && !IsScalar(unwrapped.GetType());
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            captured = new(propertyName, $"<error: {error.Message}>", IsError: true);
        }

        var entries = snapshot.SummaryEntries.Select(entry => ReferenceEquals(entry, deferred) ? captured : entry).ToArray();
        var details = DescribePropertyBag(entries.Take(4));
        var path = CapturedPropertyPath.Property(CapturedPropertyPath.Root, propertyName);
        var tree = snapshot.Tree.Select(root => root with
        {
            DisplayValue = details,
            Children = root.Children.Select(node => node.CapturedPath == path
                ? new ObjectInspectionNode(node.Name, captured.ValueType?.Name ?? string.Empty, captured.Value, [], path)
                    {
                        CapturedValue = captured.CapturedValue,
                        ComparisonKind = captured.IsError ? InspectionComparisonKind.Unavailable : captured.ComparisonKind,
                        ComparisonType = captured.IsError ? null : captured.ValueType?.FullName ?? "null"
                    }
                : node).ToArray()
        }).ToArray();
        return snapshot with
        {
            DetailsText = details,
            RawText = DescribePropertyBag(entries),
            SummaryEntries = entries,
            Tree = tree,
            HasDeferredReads = needsBulk || entries.Any(static entry => entry.IsDeferred),
            HasDeferredTreeReads = needsBulk
        };
    }

    // The session supplies the validated replacement and its already captured owning entry.
    public static ObjectInspectionSnapshot ReplaceCapturedArray(ObjectInspectionSnapshot snapshot,
        ObjectInspectionEntry original, Array replacement) =>
        ReplaceCapturedCollection(snapshot, original, replacement, replacement.Cast<object?>().ToArray(), null);

    public static ObjectInspectionSnapshot ReplaceCapturedDictionary(ObjectInspectionSnapshot snapshot,
        ObjectInspectionEntry original, IDictionary replacement, IReadOnlyList<object?> values, IReadOnlyList<string> keys) =>
        ReplaceCapturedCollection(snapshot, original, replacement, values, keys);

    public static ObjectInspectionSnapshot ReplaceCapturedList(ObjectInspectionSnapshot snapshot,
        ObjectInspectionEntry original, IList replacement, IReadOnlyList<object?> values) =>
        ReplaceCapturedCollection(snapshot, original, replacement, values, null);

    public static (ObjectInspectionEntry Entry, string Caption) DescribeStoredScalarEdit(ObjectInspectionSnapshot before,
        ObjectInspectionEntry original, object replacement)
    {
        var confirmed = original with
        {
            RawValue = replacement,
            Value = DescribeValue(replacement, evaluate: false),
            CapturedValue = CaptureReusableValue(replacement)
        };
        var entries = before.SummaryEntries.Select(entry => ReferenceEquals(entry, original) ? confirmed : entry).ToArray();
        return (confirmed, ObjectDisplayTextService.DescribeCapturedNoteIdentity(entries));
    }

    public static ObjectInspectionSnapshot ReplaceCapturedNestedScalar(ObjectInspectionSnapshot snapshot, object owner,
        ObjectInspectionEntry confirmed, object previous)
    {
        if (confirmed is not { IsDirectNote: true, IsError: false, CapturedValue: not null, RawValue: { } value } ||
            !IsScalar(previous.GetType()) || previous.GetType() != value.GetType())
            return snapshot;
        var tree = ReplaceChildren(snapshot.Tree, null);
        return ReferenceEquals(snapshot.Tree, tree) ? snapshot : snapshot with { Tree = tree };

        IReadOnlyList<ObjectInspectionNode> ReplaceChildren(IReadOnlyList<ObjectInspectionNode> nodes, string? member)
        {
            ObjectInspectionNode[]? updated = null;
            for (var index = 0; index < nodes.Count; index++)
            {
                var node = nodes[index];
                ObjectInspectionNode changed;
                if (member is not null && node.CapturedPath == member && node.CapturedValue?.Value is { } raw &&
                    raw.GetType() == previous.GetType() && Equals(raw, previous))
                {
                    changed = node with { DisplayValue = confirmed.Value, CapturedValue = confirmed.CapturedValue };
                }
                else
                {
                    var path = ReferenceEquals(node.CapturedValue?.Value, owner) && node.CapturedPath is { } parent
                        ? CapturedPropertyPath.Property(parent, confirmed.Name) : null;
                    var children = ReplaceChildren(node.Children, path);
                    changed = ReferenceEquals(children, node.Children) ? node : node with { Children = children };
                }
                if (!ReferenceEquals(changed, node))
                {
                    updated ??= nodes.ToArray();
                    updated[index] = changed;
                }
            }
            return updated ?? nodes;
        }
    }

    private static ObjectInspectionSnapshot ReplaceCapturedCollection(ObjectInspectionSnapshot snapshot,
        ObjectInspectionEntry original, object replacement, IReadOnlyList<object?> values, IReadOnlyList<string>? keys)
    {
        var updated = original with
        {
            RawValue = replacement,
            Value = DescribeValue(replacement, evaluate: false),
            CapturedValue = CaptureReusableValue(replacement)
        };
        var entries = snapshot.SummaryEntries.Select(entry => ReferenceEquals(entry, original) ? updated : entry).ToArray();
        var details = DescribePropertyBag(entries.Take(4));
        var path = CapturedPropertyPath.Property(CapturedPropertyPath.Root, original.Name);
        var tree = snapshot.Tree.Select(root => root with
        {
            DisplayValue = details,
            Children = root.Children.Select(node => node.CapturedPath == path
                ? DescribeReplacementCollectionNode(node, path, replacement, values, keys) : node).ToArray()
        }).ToArray();
        return snapshot with
        {
            SummaryEntries = Array.AsReadOnly(entries),
            DetailsText = details,
            RawText = DescribePropertyBag(entries),
            Tree = tree
        };
    }

    public static ObjectInspectionSnapshot ReplaceCapturedNestedCollection(ObjectInspectionSnapshot snapshot,
        InspectorCollectionReplacement change, IReadOnlyList<object?> values, IReadOnlyList<string>? keys)
    {
        var tree = Replace(snapshot.Tree, null);
        return ReferenceEquals(tree, snapshot.Tree) ? snapshot : snapshot with { Tree = tree };

        IReadOnlyList<ObjectInspectionNode> Replace(IReadOnlyList<ObjectInspectionNode> nodes, string? memberPath)
        {
            ObjectInspectionNode[]? updated = null;
            for (var index = 0; index < nodes.Count; index++)
            {
                var node = nodes[index];
                ObjectInspectionNode next;
                if (memberPath is not null && node.CapturedPath == memberPath && ReferenceEquals(node.CapturedValue?.Value, change.Previous))
                {
                    next = DescribeReplacementCollectionNode(node, memberPath, change.Value, values, keys);
                }
                else
                {
                    var path = ReferenceEquals(node.CapturedValue?.Value, change.Owner) && node.CapturedPath is { } ownerPath
                        ? CapturedPropertyPath.Property(ownerPath, change.Member) : null;
                    var children = Replace(node.Children, path);
                    next = ReferenceEquals(children, node.Children) ? node : node with { Children = children };
                }
                if (!ReferenceEquals(next, node))
                {
                    updated ??= nodes.ToArray();
                    updated[index] = next;
                }
            }
            return updated ?? nodes;
        }
    }

    private static ObjectInspectionNode DescribeReplacementCollectionNode(ObjectInspectionNode node, string path, object replacement,
        IReadOnlyList<object?> values, IReadOnlyList<string>? keys) => node with
    {
        DisplayValue = DescribeValue(replacement, evaluate: false),
        CapturedValue = CaptureReusableValue(replacement),
        HasCapturedCollectionItems = values.Count > 0,
        CollectionContinuation = null,
        ComparisonKind = keys is null ? InspectionComparisonKind.Array : InspectionComparisonKind.Dictionary,
        ComparisonType = replacement.GetType().FullName,
        ComparisonChildrenComplete = true,
        Children = values.Select((item, index) =>
        {
            var key = keys?[index];
            var itemPath = key is null ? CapturedPropertyPath.Index(path, index) : CapturedPropertyPath.DictionaryKey(path, key, index);
            var name = key ?? itemPath[path.Length..];
            var raw = item is PSObject wrapped ? wrapped.BaseObject : item;
            // Keep the captured subtree of the exact retained object, not that of the old slot or key.
            if (item is not null && raw is not null && !IsScalar(raw.GetType()) &&
                node.Children.FirstOrDefault(child => ReferenceEquals(child.CapturedValue?.Value, item)) is
                    { CapturedPath: { } sourcePath } retained)
                return RebaseRetainedNode(retained, sourcePath, itemPath) with { Name = name };
            return new ObjectInspectionNode(name, raw?.GetType().Name ?? "null",
                DescribeValue(item, evaluate: false), [], itemPath)
            {
                CapturedValue = CaptureReusableValue(item),
                ComparisonKind = GetComparisonKind(item),
                ComparisonType = raw?.GetType().FullName ?? "null"
            };
        }).ToArray()
    };

    private static ObjectInspectionNode RebaseRetainedNode(ObjectInspectionNode node, string previous, string current)
    {
        if (previous == current) return node;
        return node with
        {
            CapturedPath = node.CapturedPath is { } captured && captured.StartsWith(previous, StringComparison.Ordinal)
                ? current + captured[previous.Length..] : null,
            Children = node.Children.Select(child => RebaseRetainedNode(child, previous, current)).ToArray(),
            CollectionContinuation = null,
            ComparisonChildrenComplete = node.ComparisonChildrenComplete && node.CollectionContinuation is null,
            CanEditNestedNote = false,
            CanEditNestedCollection = false
        };
    }

    private sealed class Projection(int maxDepth, int maxChildren, bool previewOnly, bool evaluate, CancellationToken cancellationToken,
        bool retainCollectionDrillValues = false)
    {
        private readonly HashSet<object> _ancestors = new(ReferenceEqualityComparer.Instance);
        private const string Deferred = "Not read (live evaluation)";
        public bool HasDeferredTreeReads { get; private set; }

        public IReadOnlyList<ObjectInspectionEntry> ReadProperties(PSObject target, int? limit = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // While another pipeline owns the session, only read direct ETS notes from property bags.
            if (previewOnly && target.BaseObject is not PSCustomObject)
            {
                return [];
            }

            var result = new List<ObjectInspectionEntry>();
            var trusted = IsKnownPropertySource(target.BaseObject.GetType());
            foreach (var property in target.Properties)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (result.Count == limit)
                {
                    break;
                }

                var category = !previewOnly && limit is null ? ClrPropertyCategory.Capture(property) : null;
                try
                {
                    var direct = property.GetType() == typeof(PSNoteProperty);
                    if (previewOnly && !direct)
                    {
                        continue;
                    }
                    if (!evaluate && !direct && !(trusted && property is PSProperty))
                    {
                        HasDeferredTreeReads |= limit is not null;
                        var getterType = property.GetType();
                        result.Add(new ObjectInspectionEntry(property.Name, Deferred, IsError: true)
                        {
                            Category = category,
                            IsDeferred = true,
                            DeferredGetterType = limit is null && target.BaseObject is PSCustomObject &&
                                (getterType == typeof(PSScriptProperty) || getterType == typeof(PSCodeProperty)) && property.IsGettable
                                ? getterType : null
                        });
                        continue;
                    }
                    if (!property.IsGettable)
                    {
                        continue;
                    }
                    var raw = property.Value;
                    var unwrapped = raw is PSObject { BaseObject: not PSCustomObject } wrapper ? wrapper.BaseObject : raw;
                    var type = ResolveValueType(target, property, unwrapped);
                    result.Add(new ObjectInspectionEntry(property.Name, DescribeValue(raw, evaluate),
                        raw, type, !previewOnly && property.IsSettable)
                    {
                        Category = category,
                        IsDirectNote = direct,
                        CapturedValue = previewOnly ? null : CaptureReusableValue(raw),
                        ComparisonKind = GetComparisonKind(raw)
                    });
                }
                catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    result.Add(new ObjectInspectionEntry(property.Name, $"<error: {error.Message}>", IsError: true) { Category = category });
                }
            }

            return result.AsReadOnly();
        }

        public ObjectInspectionNode BuildNode(object? value, string name, string display, string path, int depth,
            IReadOnlyList<ObjectInspectionEntry>? knownProperties = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var captured = previewOnly ? null : CaptureReusableValue(value);
            if (value is null)
            {
                return new(name, "null", "<null>", [], path)
                {
                    CapturedValue = captured, ComparisonKind = InspectionComparisonKind.Scalar, ComparisonType = "null"
                };
            }

            var target = PSObject.AsPSObject(value);
            var raw = target.BaseObject;
            var type = raw.GetType();
            var comparisonKind = GetComparisonKind(value);
            var comparisonType = type.FullName ?? type.Name;
            var isScalar = IsScalar(type);
            var drillValue = retainCollectionDrillValues && !isScalar ? CaptureReusableValue(value) : null;
            if (depth >= maxDepth || isScalar)
            {
                return new(name, type.Name, display, [], path)
                {
                    CapturedValue = captured, CollectionDrillValue = drillValue,
                    ComparisonKind = comparisonKind, ComparisonType = comparisonType
                };
            }

            // All PSCustomObject wrappers share a base marker, so those use the wrapper as identity.
            var identity = raw is PSCustomObject ? target : raw;
            if (!_ancestors.Add(identity))
            {
                return new(name, type.Name, "<cycle>", [], path)
                {
                    CapturedValue = captured, ComparisonKind = InspectionComparisonKind.Unavailable, ComparisonType = comparisonType
                };
            }

            var children = new List<ObjectInspectionNode>();
            var capturingItems = false;
            var comparisonComplete = false;
            IObjectInspectionCollectionContinuation? continuation = null;
            try
            {
                var pageableDictionary = raw is IDictionary && IsPageableDictionary(type);
                if (maxChildren > 0 && (raw is Array || pageableDictionary || KnownClrList.GetElementType(type) is not null))
                {
                    capturingItems = true;
                    var page = ReadCollectionPage(new CollectionCursor((ICollection)raw), path, depth);
                    children.AddRange(page.Items);
                    continuation = page.Continuation;
                    comparisonComplete = page.Notice is null && continuation is null;
                    if (page.Notice is { } notice)
                    {
                        children.Add(new("(read failed)", string.Empty, notice, [], null));
                    }
                }
                else if (raw is IDictionary dictionary && (evaluate || pageableDictionary))
                {
                    capturingItems = true;
                    var enumerator = dictionary.GetEnumerator();
                    try
                    {
                        while (children.Count < maxChildren && enumerator.MoveNext())
                        {
                            var entry = enumerator.Entry;
                            var childPath = CapturedPropertyPath.DictionaryKey(path, entry.Key, children.Count);
                            children.Add(BuildNode(entry.Value, DescribeValue(entry.Key, evaluate),
                                DescribeValue(entry.Value, evaluate), childPath, depth + 1));
                        }
                    }
                    finally
                    {
                        (enumerator as IDisposable)?.Dispose();
                    }
                    AddCollectionLimitNote(children);
                }
                else if (raw is IEnumerable enumerable && raw is not XmlNode && (evaluate || raw is Array))
                {
                    capturingItems = true;
                    foreach (var item in enumerable.Cast<object?>().Take(maxChildren))
                    {
                        var childPath = CapturedPropertyPath.Index(path, children.Count);
                        children.Add(BuildNode(item, childPath[path.Length..], DescribeValue(item, evaluate), childPath, depth + 1));
                    }
                    AddCollectionLimitNote(children);
                }
                else if (!evaluate && !previewOnly && raw is IEnumerable and not XmlNode)
                {
                    HasDeferredTreeReads = true;
                    children.Add(new("(contents)", string.Empty, Deferred, [], null));
                }
                else
                {
                    var properties = knownProperties ?? ReadProperties(target, maxChildren);
                    comparisonComplete = !previewOnly && comparisonKind == InspectionComparisonKind.PropertyBag &&
                        (knownProperties is not null ? properties.Count <= maxChildren : properties.Count < maxChildren);
                    foreach (var entry in properties.Take(maxChildren))
                    {
                        var childPath = CapturedPropertyPath.Property(path, entry.Name);
                        children.Add(entry.IsError
                            ? new(entry.Name, entry.ValueType?.Name ?? string.Empty, entry.Value, [], childPath)
                              {
                                  ComparisonKind = InspectionComparisonKind.Unavailable,
                                  ComparisonType = entry.ValueType?.FullName
                              }
                            : BuildNode(entry.RawValue, entry.Name, entry.Value, childPath, depth + 1));
                    }
                }
            }
            catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                comparisonComplete = false;
                children.Add(new("(read failed)", string.Empty, $"<error: {error.Message}>", [], null));
            }
            finally
            {
                _ancestors.Remove(identity);
            }

            return new(name, type.Name, display, children.AsReadOnly(), path)
            {
                HasCapturedCollectionItems = capturingItems && children.Any(child => child.CapturedPath is not null),
                CollectionContinuation = continuation,
                CapturedValue = captured,
                CollectionDrillValue = drillValue,
                ComparisonKind = comparisonKind,
                ComparisonType = comparisonType,
                ComparisonChildrenComplete = comparisonComplete
            };
        }

        private void AddCollectionLimitNote(List<ObjectInspectionNode> children)
        {
            // Hitting the cap is enough to report the limit; don't probe an unknown enumerator.
            if (maxChildren > 0 && children.Count == maxChildren)
            {
                children.Add(new("(preview limit)", string.Empty,
                    $"Preview limited to {maxChildren} items; this collection cannot be paged.", [], null));
            }
        }

        private ObjectInspectionCollectionPage ReadCollectionPage(CollectionCursor cursor, string path, int depth,
            object[]? ancestors = null)
        {
            const string changed = "Collection changed during inspection. Refresh to read it again.";
            var retained = false;
            try
            {
                if (!cursor.IsUnchanged())
                {
                    return new([], null, changed);
                }

                var count = Math.Min(maxChildren, cursor.Remaining);
                var items = new List<ObjectInspectionNode>(count);
                for (var i = 0; i < count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var index = cursor.Position;
                    if (!cursor.TryRead(out var item))
                    {
                        return new([], null, changed);
                    }

                    if (cursor.IsDictionary)
                    {
                        var entry = (DictionaryEntry)item!;
                        var childPath = CapturedPropertyPath.DictionaryKey(path, entry.Key, index);
                        items.Add(BuildNode(entry.Value, DescribeValue(entry.Key, evaluate),
                            DescribeValue(entry.Value, evaluate), childPath, depth + 1));
                    }
                    else
                    {
                        var childPath = CapturedPropertyPath.Index(path, index);
                        items.Add(BuildNode(item, childPath[path.Length..], DescribeValue(item, evaluate), childPath, depth + 1));
                    }
                }

                if (!cursor.IsUnchanged())
                {
                    return new([], null, changed);
                }

                var next = cursor.Remaining == 0 ? null :
                    CreateContinuation(cursor, path, depth, maxDepth, maxChildren, ancestors ?? [.. _ancestors],
                        !previewOnly || retainCollectionDrillValues);
                var page = new ObjectInspectionCollectionPage(items.AsReadOnly(), next);
                retained = next is not null;
                return page;
            }
            catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                return new([], null, $"<error: {error.Message}>");
            }
            finally
            {
                if (!retained)
                {
                    cursor.Dispose();
                }
            }
        }

        private static CollectionContinuation CreateContinuation(CollectionCursor cursor, string path, int depth,
            int maxDepth, int maxChildren, object[] ancestors, bool retainDrillValues) => new(() =>
        {
            // No runspace, original inspection token, adapted getters, or user stringification.
            var projection = new Projection(maxDepth, maxChildren, previewOnly: true, evaluate: false, CancellationToken.None, retainDrillValues);
            projection._ancestors.UnionWith(ancestors);
            return projection.ReadCollectionPage(cursor, path, depth, ancestors);
        });
    }

    private sealed class CollectionContinuation(Func<ObjectInspectionCollectionPage> read) : IObjectInspectionCollectionContinuation
    {
        private readonly Lazy<ObjectInspectionCollectionPage> _page = new(read);

        public ObjectInspectionCollectionPage ReadNext() => _page.Value;
    }

    // Only constructed for CLR arrays and exact allowlisted collection types.
    private sealed class CollectionCursor(ICollection collection) : IDisposable
    {
        private readonly int _count = collection.Count;
        private readonly IDictionary? _dictionary = collection as IDictionary;
        private readonly IEnumerator _cursor = collection is IDictionary dictionary
            ? dictionary.GetEnumerator() : collection.GetEnumerator();
        private readonly IEnumerator? _versionProbe = collection switch
        {
            IDictionary map => map.GetEnumerator(),
            Array => null,
            _ => collection.GetEnumerator()
        };

        public int Position { get; private set; }
        public int Remaining => _count - Position;
        public bool IsDictionary => _dictionary is not null;

        public bool IsUnchanged()
        {
            try
            {
                // Reset checks the original version without advancing the paging cursor.
                // Count also catches removals that don't invalidate Dictionary<TKey, TValue> enumerators.
                _versionProbe?.Reset();
                return collection.Count == _count;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        public bool TryRead(out object? item)
        {
            try
            {
                if (_cursor.MoveNext())
                {
                    item = _cursor is IDictionaryEnumerator dictionary ? dictionary.Entry : _cursor.Current;
                    Position++;
                    return true;
                }
            }
            catch (InvalidOperationException) when (_versionProbe is not null)
            {
                // The collection was modified between validation and reading the entry.
            }
            item = null;
            return false;
        }

        public void Dispose()
        {
            (_cursor as IDisposable)?.Dispose();
            (_versionProbe as IDisposable)?.Dispose();
        }
    }

    private static bool IsPageableDictionary(Type type) =>
        type == typeof(Hashtable) || type == typeof(OrderedDictionary) || type == typeof(SortedList) ||
        type.IsGenericType && type.GetGenericTypeDefinition() is var definition &&
        (definition == typeof(Dictionary<,>) || definition == typeof(OrderedDictionary<,>) ||
            definition == typeof(SortedDictionary<,>) || definition == typeof(SortedList<,>));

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

    private static InspectionComparisonKind GetComparisonKind(object? value)
    {
        if (SensitiveOutputDisplay.GetMarker(value) is not null) return InspectionComparisonKind.Unavailable;
        var raw = value is PSObject wrapper ? wrapper.BaseObject : value;
        return raw switch
        {
            PSCustomObject => InspectionComparisonKind.PropertyBag,
            Array => InspectionComparisonKind.Array,
            IList list when KnownClrList.GetElementType(list.GetType()) is not null => InspectionComparisonKind.Array,
            IDictionary dictionary when IsPageableDictionary(dictionary.GetType()) => InspectionComparisonKind.Dictionary,
            null => InspectionComparisonKind.Scalar,
            _ => IsScalar(raw.GetType()) ? InspectionComparisonKind.Scalar : InspectionComparisonKind.Opaque
        };
    }

    private static CapturedInspectionValue? CaptureReusableValue(object? value) =>
        SensitiveOutputDisplay.GetMarker(value) is null ? new(value) : null;

    private static bool IsKnownPropertySource(Type type) =>
        IsScalar(type) || type == typeof(FileInfo) || type == typeof(DirectoryInfo) ||
        type == typeof(Process) || type == typeof(XmlDocument) || type == typeof(XmlElement) ||
        type == typeof(PSDriveInfo) || type == typeof(ProviderInfo) ||
        type == typeof(Hashtable) || type == typeof(OrderedDictionary) || type.IsArray;

    private static string DescribePropertyBag(IEnumerable<ObjectInspectionEntry> entries)
    {
        var text = string.Join("; ", entries.Select(entry => $"{entry.Name}={entry.Value}"));
        return text.Length == 0 ? "PSCustomObject" : $"@{{{text}}}";
    }

    private static string DescribeValue(object? value, bool evaluate)
    {
        if (SensitiveOutputDisplay.GetMarker(value) is { } marker)
        {
            return marker;
        }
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

        if (raw is IList list && KnownClrList.GetElementType(list.GetType()) is not null)
        {
            return $"[{list.Count} items]";
        }

        if (!evaluate && !IsScalar(raw.GetType()))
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
