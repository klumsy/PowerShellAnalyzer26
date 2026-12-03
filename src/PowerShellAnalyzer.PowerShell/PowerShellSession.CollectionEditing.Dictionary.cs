using System.Collections;
using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using LegacyOrderedDictionary = System.Collections.Specialized.OrderedDictionary;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private static readonly Type[] NewCollectionValueTypes =
    [
        typeof(string), typeof(bool), typeof(char), typeof(int), typeof(long), typeof(double), typeof(decimal),
        typeof(byte), typeof(sbyte), typeof(short), typeof(ushort), typeof(uint), typeof(ulong), typeof(float)
    ];

    private static CollectionEditState? ReadEditableCollection(object raw, bool allowMixedArray = false, bool allowReferences = false, bool allowLists = false)
    {
        var collection = UnwrapEditableCollection(raw, allowLists);
        if (collection is Array { Length: <= MaxEditableCollectionItems } array &&
            array.GetType().IsSZArray && array.GetType().GetElementType() is { } element &&
            IsCollectionScalar(element))
        {
            return new(element, (Array)array.Clone());
        }

        if ((allowMixedArray || allowReferences) && collection is object?[] { Length: <= MaxEditableCollectionItems } mixedArray &&
            mixedArray.GetType() == typeof(object[]))
        {
            var items = (object?[])mixedArray.Clone();
            var types = items.Select(item => item?.GetType() ?? typeof(string)).ToArray();
            return items.All(item => CanStageItem(item, collection, allowReferences))
                ? new(typeof(object), items, ItemTypes: types, AllowsReferences: allowReferences) : null;
        }

        if (allowLists && collection is IList list && KnownClrList.GetElementType(list.GetType()) is { } listElement)
            return ReadEditableList(list, listElement, allowReferences);

        if (collection is not IDictionary map || GetEditableDictionaryValueType(map.GetType(), allowReferences) is not { } value ||
            map.IsReadOnly || map.Count is not (<= MaxEditableCollectionItems and var count))
        {
            return null;
        }

        var mixed = value == typeof(object);
        if (!KnownStringDictionary.TryReadComparer(map, MaxEditableCollectionItems, out var comparer))
        {
            return null;
        }

        var keys = new string[count];
        var values = Array.CreateInstance(value, count);
        var itemTypes = mixed ? new Type[count] : null;
        var entries = map.GetEnumerator();
        try
        {
            for (var i = 0; i < count; i++)
            {
                if (!entries.MoveNext() || entries.Key is not string text || text.Length > MaxEditableCollectionTextLength)
                {
                    return null;
                }
                keys[i] = text;
                var item = entries.Value;
                if (itemTypes is not null)
                {
                    var itemType = item?.GetType() ?? typeof(string);
                    if (!CanStageItem(item, collection, allowReferences))
                    {
                        return null;
                    }
                    itemTypes[i] = itemType;
                }
                values.SetValue(item, i);
            }
            return entries.MoveNext() || map.Count != count ? null : new(value, values, keys, comparer, itemTypes, allowReferences);
        }
        catch (InvalidOperationException)
        {
            return null; // A competing CLR writer invalidated the capture.
        }
        finally
        {
            (entries as IDisposable)?.Dispose();
        }
    }

    private static bool CanStageItem(object? item, object collection, bool allowReferences) =>
        item is null || IsCollectionScalar(item.GetType()) || allowReferences && SensitiveOutputDisplay.GetMarker(item) is null &&
        !ReferenceEquals(item is PSObject wrapper ? wrapper.BaseObject : item, collection);

    private static CollectionEditState? ParseDictionaryEdits(CollectionEditState state,
        IReadOnlyList<InspectorDictionaryEntryEdit> entries, CancellationToken cancellationToken, out string? error)
    {
        error = null;
        if (state.Keys is null || entries.Count > MaxEditableCollectionItems)
        {
            error = $"Edit a captured dictionary with at most {MaxEditableCollectionItems} keys.";
            return null;
        }

        var keys = new string[entries.Count];
        var values = Array.CreateInstance(state.ElementType, keys.Length);
        var itemTypes = state.ItemTypes is not null ? new Type[keys.Length] : null;
        var seen = new HashSet<string>(ReferenceEquals(state.Comparer, StringComparer.OrdinalIgnoreCase)
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var sources = new HashSet<int>();
        for (var i = 0; i < keys.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = entries[i];
            if (entry.Key is not { Length: <= MaxEditableCollectionTextLength } || !seen.Add(entry.Key))
            {
                error = $"Key {i + 1} must be unique for this dictionary and no longer than {MaxEditableCollectionTextLength} characters.";
                return null;
            }
            keys[i] = entry.Key;
            Type? type;
            if (entry.SourceIndex is { } source)
            {
                if ((uint)source >= state.Keys.Length || !sources.Add(source) || entry.NewValueType is not null)
                {
                    error = "An original dictionary item can be edited only once.";
                    return null;
                }
                type = state.ItemTypes?[source] ?? state.ElementType;
            }
            else
            {
                type = itemTypes is null ? state.ElementType : NewCollectionValueTypes.FirstOrDefault(candidate =>
                    candidate.Name == (entry.NewValueType ?? nameof(String)));
            }

            if (type is null || !TryReadSubmittedItem(state, entry.SourceIndex, type, entry.Value, entry.KeepOriginal, out var value))
            {
                error = $"Value for '{entry.Key}' must be a valid {type?.Name ?? "supported literal"} value.";
                return null;
            }
            if (itemTypes is not null)
            {
                itemTypes[i] = type;
            }
            values.SetValue(value, i);
        }

        return state with { Keys = keys, Values = values, ItemTypes = itemTypes };
    }

    private static Type? GetEditableDictionaryValueType(Type type, bool allowReferences)
    {
        if (type == typeof(Hashtable) || type == typeof(LegacyOrderedDictionary))
        {
            return typeof(object);
        }
        return type.IsGenericType && type.GetGenericTypeDefinition() is var definition &&
            (definition == typeof(Dictionary<,>) || definition == typeof(OrderedDictionary<,>)) &&
            type.GetGenericArguments() is [var key, var value] && key == typeof(string) &&
            (IsCollectionScalar(value) || allowReferences && value == typeof(object))
                ? value : null;
    }

    private static IDictionary BuildReplacementDictionary(object original, CollectionEditState state,
        IReadOnlyList<object?> values)
    {
        var type = (original is PSObject wrapper ? wrapper.BaseObject : original).GetType();
        var keys = state.Keys!;
        IDictionary replacement = type == typeof(Hashtable)
            ? new Hashtable(keys.Length, (IEqualityComparer?)state.Comparer)
            : type == typeof(LegacyOrderedDictionary)
                ? new LegacyOrderedDictionary(keys.Length, (IEqualityComparer?)state.Comparer)
                : (IDictionary)Activator.CreateInstance(type, keys.Length, state.Comparer)!;
        for (var i = 0; i < keys.Length; i++)
        {
            replacement.Add(keys[i], values[i]);
        }
        return replacement;
    }

    private static object? UnwrapEditableCollection(object value, bool allowLists = false)
    {
        var raw = value is PSObject wrapped ? wrapped.BaseObject : value;
        if (allowLists && raw is IList list && KnownClrList.GetElementType(list.GetType()) is { } element)
        {
            if (element != typeof(object) && !IsCollectionScalar(element)) return null;
            var objectView = PSObject.AsPSObject(value);
            // Another wrapper around the same instance can share its ETS customizations.
            var blank = new PSObject(Activator.CreateInstance(list.GetType())!);
            return HasUnchangedWrapper(objectView, blank) ? list : null;
        }

        return value switch
        {
            Array or IDictionary => value,
            PSObject { BaseObject: Array or IDictionary } wrapper when HasUnchangedWrapper(wrapper, new PSObject(wrapper.BaseObject))
                => wrapper.BaseObject,
            _ => null
        };

        static bool HasUnchangedWrapper(PSObject wrapper, PSObject blank) =>
            wrapper.TypeNames.SequenceEqual(blank.TypeNames, StringComparer.Ordinal) &&
            wrapper.Members["PSExtended"] is PSMemberSet extended && !extended.Members.Any(static member => member.IsInstance);
    }
}
