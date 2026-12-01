using System.Collections;
using System.Runtime.Serialization;
using LegacyOrderedDictionary = System.Collections.Specialized.OrderedDictionary;

namespace PowerShellAnalyzer.PowerShell;

internal static class KnownStringDictionary
{
    private const int MaxStoredLookupItems = 1024;

    internal static string[] CaptureStoredKeys(object? source)
    {
        if (source is not IDictionary map || !TryReadComparer(map, MaxStoredLookupItems, out _))
        {
            return [];
        }

        IDictionaryEnumerator? entries = null;
        try
        {
            var count = map.Count;
            if (count is <= 0 or > MaxStoredLookupItems)
            {
                return [];
            }

            var keys = new string[count];
            entries = map.GetEnumerator();
            for (var i = 0; i < keys.Length; i++)
            {
                if (!entries.MoveNext() || entries.Key is not string key)
                {
                    return [];
                }
                keys[i] = key;
            }

            return entries.MoveNext() || map.Count != count ? [] : keys;
        }
        catch (InvalidOperationException)
        {
            return [];
        }
        finally
        {
            (entries as IDisposable)?.Dispose();
        }
    }

    internal static bool TryReadStoredValue(object? source, string key, out object? value)
    {
        value = null;
        if (source is not IDictionary map || !TryReadComparer(map, MaxStoredLookupItems, out var comparer))
        {
            return false;
        }

        var comparison = ReferenceEquals(comparer, StringComparer.OrdinalIgnoreCase)
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        IDictionaryEnumerator? entries = null;
        try
        {
            var count = map.Count;
            if (count is <= 0 or > MaxStoredLookupItems)
            {
                return false;
            }

            entries = map.GetEnumerator();
            var found = false;
            object? match = null;
            for (var index = 0; index < count; index++)
            {
                if (!entries.MoveNext() || entries.Key is not string candidate)
                {
                    return false;
                }
                if (string.Equals(candidate, key, comparison))
                {
                    if (found)
                    {
                        return false;
                    }
                    found = true;
                    match = entries.Value;
                }
            }

            if (!found || entries.MoveNext() || map.Count != count)
            {
                return false;
            }
            value = match;
            return true;
        }
        catch (InvalidOperationException)
        {
            return false; // The underlying collection changed during enumeration.
        }
        finally
        {
            (entries as IDisposable)?.Dispose();
        }
    }

    internal static bool TryReadComparer(IDictionary map, int maxItems, out object? comparer)
    {
        var type = map.GetType();
        if (type == typeof(Hashtable) || type == typeof(LegacyOrderedDictionary))
        {
            return TryReadLegacyComparer(map, maxItems, out comparer);
        }

        comparer = null;
        var definition = type.IsGenericType ? type.GetGenericTypeDefinition() : null;
        if ((definition != typeof(Dictionary<,>) && definition != typeof(OrderedDictionary<,>)) ||
            type.GetGenericArguments()[0] != typeof(string))
        {
            return false;
        }
        comparer = type.GetProperty("Comparer")!.GetValue(map);
        return ReferenceEquals(comparer, EqualityComparer<string>.Default) || IsOrdinalComparer(comparer);
    }

    private static bool IsOrdinalComparer(object? comparer) =>
        ReferenceEquals(comparer, StringComparer.Ordinal) || ReferenceEquals(comparer, StringComparer.OrdinalIgnoreCase);

    // These exact BCL types expose comparer metadata here. No formatter or deserialization is run.
#pragma warning disable SYSLIB0050, SYSLIB0051
    private static bool TryReadLegacyComparer(IDictionary map, int maxItems, out object? comparer)
    {
        comparer = null;
        // Hashtable.GetObjectData locks SyncRoot (itself). Do not wait on a competing owner.
        if (!ReferenceEquals(map.SyncRoot, map) || !Monitor.TryEnter(map))
        {
            return false;
        }
        try
        {
            if (map.Count <= 0 || map.Count > maxItems)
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
            return hasKeyComparer ? comparer is null || IsOrdinalComparer(comparer) :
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
}
