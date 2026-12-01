using System.Collections;
using System.Management.Automation;
using System.Runtime.Serialization;
using LegacyOrderedDictionary = System.Collections.Specialized.OrderedDictionary;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private static CollectionEditState? ReadEditableCollection(object raw)
    {
        var collection = UnwrapEditableCollection(raw);
        if (collection is Array { Length: > 0 and <= MaxEditableCollectionItems } array &&
            array.GetType().IsSZArray && array.GetType().GetElementType() is { } element &&
            IsCollectionScalar(element))
        {
            return new(element, (Array)array.Clone());
        }

        if (collection is not IDictionary map || GetEditableDictionaryValueType(map.GetType()) is not { } value ||
            map.IsReadOnly || map.Count is not (> 0 and <= MaxEditableCollectionItems and var count))
        {
            return null;
        }

        object? comparer;
        var mixed = value == typeof(object);
        if (mixed)
        {
            if (!TryReadLegacyComparer(map, out comparer))
            {
                return null;
            }
        }
        else
        {
            comparer = map.GetType().GetProperty("Comparer")!.GetValue(map);
            if (!ReferenceEquals(comparer, EqualityComparer<string>.Default) && !IsTrustedStringComparer(comparer))
            {
                return null;
            }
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
                    if (!IsCollectionScalar(itemType))
                    {
                        return null;
                    }
                    itemTypes[i] = itemType;
                }
                values.SetValue(item, i);
            }
            return entries.MoveNext() || map.Count != count ? null : new(value, values, keys, comparer, itemTypes);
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

    private static Type? GetEditableDictionaryValueType(Type type)
    {
        if (type == typeof(Hashtable) || type == typeof(LegacyOrderedDictionary))
        {
            return typeof(object);
        }
        return type.IsGenericType && type.GetGenericTypeDefinition() is var definition &&
            (definition == typeof(Dictionary<,>) || definition == typeof(OrderedDictionary<,>)) &&
            type.GetGenericArguments() is [var key, var value] && key == typeof(string) && IsCollectionScalar(value)
                ? value : null;
    }

    private static bool IsTrustedStringComparer(object? comparer) =>
        ReferenceEquals(comparer, StringComparer.Ordinal) || ReferenceEquals(comparer, StringComparer.OrdinalIgnoreCase);

    // Only exact BCL types reach this metadata read. No formatter or deserialization is run.
#pragma warning disable SYSLIB0050, SYSLIB0051
    private static bool TryReadLegacyComparer(IDictionary map, out object? comparer)
    {
        comparer = null;
        // Hashtable.GetObjectData locks SyncRoot (itself). Do not wait on a competing owner.
        if (!ReferenceEquals(map.SyncRoot, map) || !Monitor.TryEnter(map))
        {
            return false;
        }
        try
        {
            if (map.Count is <= 0 or > MaxEditableCollectionItems)
            {
                return false;
            }
            var data = new SerializationInfo(map.GetType(), new FormatterConverter());
            if (map is Hashtable table)
            {
                table.GetObjectData(data, default);
            }
            else
            {
                ((LegacyOrderedDictionary)map).GetObjectData(data, default);
            }

            var hasKeyComparer = false;
            var hasDefaultComparer = false;
            var hasDefaultHashProvider = false;
            foreach (SerializationEntry entry in data)
            {
                switch (entry.Name)
                {
                    case "KeyComparer":
                        hasKeyComparer = true;
                        comparer = entry.Value;
                        break;
                    case "Comparer":
                        hasDefaultComparer = entry.Value is null;
                        break;
                    case "HashCodeProvider":
                        hasDefaultHashProvider = entry.Value is null;
                        break;
                }
            }
            return hasKeyComparer ? comparer is null || IsTrustedStringComparer(comparer) :
                map is Hashtable && hasDefaultComparer && hasDefaultHashProvider;
        }
        catch (Exception ex) when (ex is InvalidOperationException or SerializationException or NotSupportedException)
        {
            return false;
        }
        finally
        {
            Monitor.Exit(map);
        }
    }
#pragma warning restore SYSLIB0050, SYSLIB0051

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

    private static object? UnwrapEditableCollection(object value) => value switch
    {
        Array or IDictionary => value,
        PSObject { BaseObject: Array or IDictionary } wrapper when
            wrapper.TypeNames.SequenceEqual(new PSObject(wrapper.BaseObject).TypeNames, StringComparer.Ordinal) &&
            wrapper.Members["PSExtended"] is PSMemberSet extended && !extended.Members.Any(static member => member.IsInstance)
            => wrapper.BaseObject,
        _ => null
    };
}
