using System.Collections;
using System.Collections.Specialized;
using System.Globalization;
using System.Management.Automation;
using System.Reflection;
using System.Security;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.PowerShell;

internal sealed class DebuggerLocalStructureCapture(bool allowMemberWatch = true, bool includeTypeMetadata = true,
    bool captureOutputFields = false)
{
    internal const int MaxMembersPerBranch = 12;
    internal const int MaxDepth = 4;
    internal const int MaxNodesPerLocal = 48;
    internal const int MaxNodesPerStop = 384;
    private const int TextLimit = 320;
    private const int NameLimit = 96;
    private const int MaxStoredMemberTable = 256;
    private static readonly PropertyInfo? InstanceMembers = typeof(PSObject).GetProperty(
        "InstanceMembers", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly PropertyInfo? InstanceMemberCount = InstanceMembers?.PropertyType.GetProperty(
        "Count", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
    private readonly HashSet<object> _ancestors = new(ReferenceEqualityComparer.Instance);
    internal Dictionary<DebugCapturedLocalMember, StoredNote> EditableNotes { get; } = new(ReferenceEqualityComparer.Instance);

    internal static IEnumerable<string> GetStoredNoteNames(PSObject value) =>
        InstanceMembers?.GetValue(value) is IEnumerable<PSMemberInfo> stored &&
        InstanceMemberCount?.GetValue(stored) is int count && count <= MaxStoredMemberTable
            ? stored.Where(member => member.IsInstance && member.GetType() == typeof(PSNoteProperty)).Select(member => member.Name)
            : [];
    private int _stopNodesRemaining = MaxNodesPerStop;
    private int _localNodesRemaining;

    internal DebugCapturedLocalStructure? Capture(object? value, bool captureEditableNotes = false)
    {
        if (_stopNodesRemaining == 0)
        {
            return null;
        }

        _localNodesRemaining = MaxNodesPerLocal;
        return CaptureStructure(value, depth: 0, allowMemberWatch ? string.Empty : null,
            captureEditableNotes && value is not null ? new StoredPath(value, null, null) : null);
    }

    private DebugCapturedLocalStructure? CaptureStructure(object? value, int depth, string? parentSuffix, StoredPath? path)
    {
        var raw = value is PSObject wrapper ? wrapper.BaseObject : value;
        if (raw is Array array && array.GetType() is { IsSZArray: true } type &&
            type.GetElementType() is { } element && element != typeof(PSCredential) && element != typeof(SecureString))
        {
            return CaptureContainer(array, Count(array.Length, "item"), DebugCapturedLocalShape.Array, depth, parentSuffix, path,
                Enumerable.Range(0, Math.Min(array.Length, MaxMembersPerBranch + 1))
                    .Select(index =>
                    {
                        var segment = $"[{index.ToString(CultureInfo.InvariantCulture)}]";
                        var item = array.GetValue(index);
                        return new Slot(segment, item, WatchSegment: segment, ComparisonName: segment,
                            StillStored: path is not null && item is not null ? () => ReferenceEquals(array.GetValue(index), item) : null);
                    }));
        }
        if (raw is IDictionary map && (raw.GetType() == typeof(OrderedDictionary) || raw.GetType() == typeof(Hashtable)))
        {
            return CaptureContainer(map, Count(map.Count, "entry", "entries"), DebugCapturedLocalShape.StringKeys, depth, parentSuffix, path,
                DictionaryEntries(map, permitWatch: parentSuffix is not null, trackStorage: path is not null));
        }
        if (raw is PSCustomObject && value is PSObject bag &&
            InstanceMembers?.GetValue(bag) is IEnumerable<PSMemberInfo> stored)
        {
            // InstanceMembers contains no adapted members or merged type data.
            const string summary = "PowerShell property bag";
            return InstanceMemberCount?.GetValue(stored) is int count && count <= MaxStoredMemberTable
                ? CaptureContainer(bag, summary, DebugCapturedLocalShape.Properties, depth, parentSuffix, path,
                    StoredMembers(bag, stored, trackStorage: path is not null),
                    incomplete: count > MaxMembersPerBranch + 1)
                : new($"{summary} (capture limit)", []) { IsShapeComplete = false, Shape = DebugCapturedLocalShape.Properties };
        }
        return null;
    }

    private DebugCapturedLocalStructure CaptureContainer(object identity, string summary, DebugCapturedLocalShape shape, int depth, string? parentSuffix,
        StoredPath? path, IEnumerable<Slot> slots, bool incomplete = false)
    {
        if (_ancestors.Contains(identity))
        {
            return new("<cycle>", []) { IsShapeComplete = false, Shape = shape };
        }
        if (depth == MaxDepth || _localNodesRemaining == 0 || _stopNodesRemaining == 0)
        {
            return new($"{summary} (capture limit)", []) { IsShapeComplete = false, Shape = shape };
        }

        var children = new List<DebugCapturedLocalMember>();
        _ancestors.Add(identity);
        try
        {
            foreach (var slot in slots)
            {
                if (children.Count == MaxMembersPerBranch || _localNodesRemaining == 0 || _stopNodesRemaining == 0)
                {
                    return new($"{summary} (capture limit)", children.AsReadOnly()) { IsShapeComplete = false, Shape = shape };
                }
                _localNodesRemaining--;
                _stopNodesRemaining--;
                children.Add(CaptureMember(slot, depth + 1, parentSuffix, path));
            }
        }
        catch (InvalidOperationException)
        {
            return new($"{summary} (changed during capture)", []) { IsShapeComplete = false, Shape = shape };
        }
        finally
        {
            _ancestors.Remove(identity);
        }
        return new(incomplete ? $"{summary} (capture limit)" : summary, children.AsReadOnly()) { IsShapeComplete = !incomplete, Shape = shape };
    }

    private DebugCapturedLocalMember CaptureMember(Slot slot, int depth, string? parentSuffix, StoredPath? path)
    {
        var name = SingleLine(slot.Name, NameLimit);
        var captureField = captureOutputFields && depth == 1 && name == slot.Name;
        var comparisonName = !captureOutputFields && slot.ComparisonName is { Length: <= NameLimit } exact ? exact : null;
        if (slot.NotRead)
        {
            return new(name, "Not read", null, []) { ComparableField = Field(null), ComparisonName = comparisonName };
        }
        var marker = SensitiveOutputDisplay.GetMarker(slot.Value);
        var raw = slot.Value is PSObject wrapper ? wrapper.BaseObject : slot.Value;
        var type = raw?.GetType().FullName ?? "null";
        if (marker is not null)
        {
            return new(name, marker, type, []) { ComparableField = Field(null), ComparisonName = comparisonName };
        }
        var suffix = parentSuffix is not null && slot.WatchSegment is { } segment ? parentSuffix + segment : null;
        var childPath = path is not null && suffix is not null && slot.StillStored is not null
            ? new StoredPath(path.Root, path, slot.StillStored) : null;
        if (CaptureStructure(slot.Value, depth, suffix, childPath) is { } structure)
        {
            return new(name, structure.Summary, SingleLine(type, TextLimit), structure.Members)
            {
                WatchSuffix = suffix, ComparableField = Field(null), ComparisonName = comparisonName,
                ChildShape = structure.Shape, IsChildShapeComplete = structure.IsShapeComplete
            };
        }
        var (_, display) = DebuggerLocalPreview.Describe(raw);
        var scalar = captureField || comparisonName is not null ? CapturedScalarOutput.Read(raw) : null;
        var member = new DebugCapturedLocalMember(name, SingleLine(display ?? "<type only>", TextLimit), SingleLine(type, TextLimit), [])
            { WatchSuffix = suffix, ComparableField = Field(scalar), ComparisonName = comparisonName, ComparisonValue = comparisonName is null ? null : scalar };
        if (path is not null && suffix is not null && slot.Owner is { } owner && slot.Note is { } note &&
            slot.Value is { } original && PowerShellSession.GetStoredNoteLiteral(original) is { } literal)
        {
            member = member with { CanSetValue = true };
            EditableNotes.Add(member, new(path, owner, note, original, literal));
        }
        return member;

        CapturedOutputField? Field(CapturedOutputScalar? value) => captureField ? new(slot.Name, value) : null;
    }

    private IEnumerable<Slot> StoredMembers(PSObject owner, IEnumerable<PSMemberInfo> members, bool trackStorage)
    {
        foreach (var member in members.Take(MaxMembersPerBranch + 1))
        {
            if (!includeTypeMetadata && member.Name.Equals("PSTypeNames", StringComparison.OrdinalIgnoreCase)) continue;
            if (member is PSNoteProperty note && note.GetType() == typeof(PSNoteProperty))
            {
                var value = note.Value;
                var track = trackStorage && note.IsInstance && note.IsSettable;
                yield return new(note.Name, value, WatchSegment: allowMemberWatch ? FormatWatchSegment(note.Name, isKey: false) : null,
                    ComparisonName: note.Name, Owner: track ? owner : null, Note: track ? note : null,
                    StillStored: track && value is not null ? () => IsStoredNote(owner, note) && ReferenceEquals(note.Value, value) : null);
            }
            else if (member is PSPropertyInfo)
            {
                yield return new(member.Name, null, NotRead: true, ComparisonName: member.Name);
            }
        }
    }

    private static IEnumerable<Slot> DictionaryEntries(IDictionary map, bool permitWatch, bool trackStorage)
    {
        // Enumerate exact BCL maps without looking up keys or invoking their comparer.
        var canWatch = permitWatch && map.Count is > 0 and <= 64 && KnownStringDictionary.CaptureStoredKeys(map).Length == map.Count;
        var entries = map.GetEnumerator();
        try
        {
            for (var index = 0; index <= MaxMembersPerBranch && entries.MoveNext(); index++)
            {
                var key = entries.Key as string;
                var value = entries.Value;
                var label = key is not null
                    ? $"['{SingleLine(key, NameLimit - 4).Replace("'", "''", StringComparison.Ordinal)}']"
                    : $"[entry {index.ToString(CultureInfo.InvariantCulture)}]";
                yield return new(label, value,
                    WatchSegment: key is not null && canWatch ? FormatWatchSegment(key, isKey: true) : null, ComparisonName: key,
                    StillStored: trackStorage && canWatch && key is not null && value is not null ? () => IsStoredEntry(map, key, value) : null);
            }
        }
        finally { (entries as IDisposable)?.Dispose(); }
    }

    private static bool IsStoredEntry(IDictionary map, string key, object value)
    {
        if (map.Count > 64) return false;
        var entries = map.GetEnumerator();
        try
        {
            for (var i = 0; i < 64 && entries.MoveNext(); i++)
                if (entries.Key is string current && string.Equals(current, key, StringComparison.Ordinal))
                    return ReferenceEquals(entries.Value, value);
        }
        catch (InvalidOperationException) { }
        finally { (entries as IDisposable)?.Dispose(); }
        return false;
    }

    private static bool IsStoredNote(PSObject owner, PSNoteProperty note) =>
        InstanceMembers?.GetValue(owner) is IEnumerable<PSMemberInfo> members &&
        InstanceMemberCount?.GetValue(members) is int count && count <= MaxStoredMemberTable &&
        members.Take(MaxStoredMemberTable).Any(member => ReferenceEquals(member, note));

    private static string? FormatWatchSegment(string name, bool isKey)
    {
        // Store a literal segment, not the clipped and escaped display label. Printable ASCII avoids
        // PowerShell's alternate Unicode quote delimiters; unsupported names remain browsable.
        if (name.Length > NameLimit || !name.All(ch => ch is >= ' ' and <= '~') ||
            AutomaticWatchExpression.MayDiscoverFromText(name))
        {
            return null;
        }
        var quoted = "'" + name.Replace("'", "''", StringComparison.Ordinal) + "'";
        if (isKey)
        {
            return "[" + quoted + "]";
        }
        return name.Length == 0 ? null :
            char.IsAsciiLetter(name[0]) && name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_') ? "." + name : "." + quoted;
    }

    private static string Count(int count, string singular, string? plural = null) =>
        $"{count.ToString(CultureInfo.InvariantCulture)} {(count == 1 ? singular : plural ?? singular + "s")}";

    private static string SingleLine(string text, int limit)
    {
        var end = text.Length > limit ? limit - 3 : text.Length;
        if (end < text.Length && end > 0 && char.IsHighSurrogate(text[end - 1]))
        {
            end--;
        }
        return string.Create(end + (end < text.Length ? 3 : 0), (text, end), static (output, state) =>
        {
            for (var i = 0; i < state.end; i++)
            {
                var current = state.text[i];
                output[i] = char.IsControl(current) || char.GetUnicodeCategory(current) is UnicodeCategory.Format or
                    UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator ? ' ' : current;
            }
            output[state.end..].Fill('.');
        });
    }

    private readonly record struct Slot(string Name, object? Value, string? WatchSegment = null, bool NotRead = false,
        string? ComparisonName = null, PSObject? Owner = null, PSNoteProperty? Note = null, Func<bool>? StillStored = null);

    internal sealed record StoredPath(object Root, StoredPath? Parent, Func<bool>? StillStored)
    {
        internal bool Matches() => (Parent?.Matches() ?? true) && (StillStored?.Invoke() ?? true);
    }

    internal sealed record StoredNote(StoredPath Path, PSObject Owner, PSNoteProperty Note, object Original, string InitialText)
    {
        internal bool Matches(object? root) => ReferenceEquals(Path.Root, root) && Path.Matches() && IsStoredNote(Owner, Note) &&
            PowerShellSession.SameNestedScalar(Original, Note.Value);
    }
}
