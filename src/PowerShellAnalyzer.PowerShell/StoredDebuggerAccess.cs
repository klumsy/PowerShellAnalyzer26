using System.Management.Automation;
using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal readonly record struct StoredDebuggerAccess(string? Member, int Index, string? Key = null)
{
    internal static StoredDebuggerAccess ForMember(string name) => new(name, 0);
    internal static StoredDebuggerAccess ForIndex(int index) => new(null, index);
    internal static StoredDebuggerAccess ForKey(string key) => new(null, 0, key);

    internal static bool IsQuotedKey(StringConstantExpressionAst key)
    {
        var quote = key.StringConstantType switch
        {
            StringConstantType.SingleQuoted => '\'',
            StringConstantType.DoubleQuoted => '"',
            _ => '\0'
        };
        var text = key.Extent.Text.AsSpan();
        return quote != '\0' && text.Length >= 2 && text[0] == quote && text[^1] == quote;
    }

    internal bool TryRead(object? source, out object? value, bool watchPreview = false)
    {
        value = null;
        if (Key is { } key)
        {
            return KnownStringDictionary.TryReadStoredValue(source is PSObject wrapped ? wrapped.BaseObject : source, key, out value);
        }
        if (Member is not { } name)
        {
            if ((source is PSObject wrapper ? wrapper.BaseObject : source) is not Array array || !array.GetType().IsSZArray)
            {
                return false;
            }

            // Match relative-from-end literals without invoking PowerShell's general indexer binder.
            var length = array.Length;
            var offset = Index < 0 ? length + Index : Index;
            if ((uint)offset >= (uint)length)
            {
                return false;
            }
            value = array.GetValue(offset);
            return true;
        }

        if (source is PSObject custom && custom.BaseObject is PSCustomObject)
        {
            // Bypass adapted members, aliases and PSVariableProperty (a PSNoteProperty subclass).
            if (custom.Members["psextended"] is PSMemberSet extended &&
                extended.Members[name] is PSNoteProperty note && note.GetType() == typeof(PSNoteProperty) &&
                (watchPreview || note.IsInstance))
            {
                value = note.Value;
                return true;
            }
        }

        if (watchPreview && source is string text && string.Equals(name, nameof(string.Length), StringComparison.OrdinalIgnoreCase))
        {
            value = text.Length;
            return true;
        }
        return false;
    }
}
