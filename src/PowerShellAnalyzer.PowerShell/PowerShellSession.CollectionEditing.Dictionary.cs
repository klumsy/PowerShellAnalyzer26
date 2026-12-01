using System.Collections;
using System.Management.Automation;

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

        if (collection is not IDictionary map || collection.GetType() is not { IsGenericType: true } type ||
            type.GetGenericTypeDefinition() is not { } definition ||
            (definition != typeof(Dictionary<,>) && definition != typeof(OrderedDictionary<,>)) ||
            type.GetGenericArguments() is not [var key, var value] || key != typeof(string) || !IsCollectionScalar(value) ||
            map.Count is not (> 0 and <= MaxEditableCollectionItems and var count))
        {
            return null;
        }

        // Only exact BCL containers and known string comparers may take the copy-on-write path.
        var comparer = (IEqualityComparer<string>)type.GetProperty("Comparer")!.GetValue(collection)!;
        if (!ReferenceEquals(comparer, EqualityComparer<string>.Default) &&
            !ReferenceEquals(comparer, StringComparer.Ordinal) &&
            !ReferenceEquals(comparer, StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        var keys = new string[count];
        var values = Array.CreateInstance(value, count);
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
                values.SetValue(entries.Value, i);
            }
            return entries.MoveNext() || map.Count != count ? null : new(value, values, keys, comparer);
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

    private static IDictionary BuildReplacementDictionary(object original, CollectionEditState state,
        IReadOnlyList<object?> values)
    {
        var type = (original is PSObject wrapper ? wrapper.BaseObject : original).GetType();
        var keys = state.Keys!;
        var replacement = (IDictionary)Activator.CreateInstance(type, keys.Length, state.Comparer)!;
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
