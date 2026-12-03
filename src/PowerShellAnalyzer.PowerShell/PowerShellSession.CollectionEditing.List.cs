using System.Collections;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private static CollectionEditState? ReadEditableList(IList list, Type element, bool allowReferences)
    {
        var type = list.GetType();
        var mixed = element == typeof(object);
        if ((!mixed && !IsCollectionScalar(element)) || list.Count is not (<= MaxEditableCollectionItems and var count))
            return null;

        var values = Array.CreateInstance(element, count);
        var types = mixed ? new Type[count] : null;
        var reader = list.GetEnumerator();
        try
        {
            for (var i = 0; i < count; i++)
            {
                if (!reader.MoveNext()) return null;
                var item = reader.Current;
                if (!CanStageItem(item, list, allowReferences)) return null;
                values.SetValue(item, i);
                if (types is not null) types[i] = item?.GetType() ?? typeof(string);
            }
            return reader.MoveNext() || list.Count != count ? null :
                new(element, values, ItemTypes: types, AllowsReferences: allowReferences, ListType: type);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        finally { (reader as IDisposable)?.Dispose(); }
    }
}
