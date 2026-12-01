using System.Collections.Specialized;
using System.Globalization;
using System.Management.Automation;
using System.Reflection;
using System.Security;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.PowerShell;

internal sealed class DebuggerLocalStructureCapture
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
    private int _stopNodesRemaining = MaxNodesPerStop;
    private int _localNodesRemaining;

    internal DebugCapturedLocalStructure? Capture(object? value)
    {
        if (_stopNodesRemaining == 0)
        {
            return null;
        }

        _localNodesRemaining = MaxNodesPerLocal;
        return CaptureStructure(value, depth: 0);
    }

    private DebugCapturedLocalStructure? CaptureStructure(object? value, int depth)
    {
        var raw = value is PSObject wrapper ? wrapper.BaseObject : value;
        if (raw is Array array && array.GetType() is { IsSZArray: true } type &&
            type.GetElementType() is { } element && element != typeof(PSCredential) && element != typeof(SecureString))
        {
            return CaptureContainer(array, Count(array.Length, "item"), depth,
                Enumerable.Range(0, Math.Min(array.Length, MaxMembersPerBranch + 1))
                    .Select(index => new Slot($"[{index.ToString(CultureInfo.InvariantCulture)}]", array.GetValue(index))));
        }
        if (raw?.GetType() == typeof(OrderedDictionary))
        {
            var map = (OrderedDictionary)raw;
            return CaptureContainer(map, Count(map.Count, "entry", "entries"), depth, OrderedEntries(map));
        }
        if (raw is PSCustomObject && value is PSObject bag &&
            InstanceMembers?.GetValue(bag) is IEnumerable<PSMemberInfo> stored)
        {
            // InstanceMembers contains no adapted members or merged type data.
            const string summary = "PowerShell property bag";
            return InstanceMemberCount?.GetValue(stored) is int count && count <= MaxStoredMemberTable
                ? CaptureContainer(bag, summary, depth, StoredMembers(stored), incomplete: count > MaxMembersPerBranch + 1)
                : new($"{summary} (capture limit)", []);
        }
        return null;
    }

    private DebugCapturedLocalStructure CaptureContainer(object identity, string summary, int depth, IEnumerable<Slot> slots,
        bool incomplete = false)
    {
        if (_ancestors.Contains(identity))
        {
            return new("<cycle>", []);
        }
        if (depth == MaxDepth || _localNodesRemaining == 0 || _stopNodesRemaining == 0)
        {
            return new($"{summary} (capture limit)", []);
        }

        var children = new List<DebugCapturedLocalMember>();
        _ancestors.Add(identity);
        try
        {
            foreach (var slot in slots)
            {
                if (children.Count == MaxMembersPerBranch || _localNodesRemaining == 0 || _stopNodesRemaining == 0)
                {
                    return new($"{summary} (capture limit)", children.AsReadOnly());
                }
                _localNodesRemaining--;
                _stopNodesRemaining--;
                children.Add(CaptureMember(slot, depth + 1));
            }
        }
        catch (InvalidOperationException)
        {
            return new($"{summary} (changed during capture)", []);
        }
        finally
        {
            _ancestors.Remove(identity);
        }
        return new(incomplete ? $"{summary} (capture limit)" : summary, children.AsReadOnly());
    }

    private DebugCapturedLocalMember CaptureMember(Slot slot, int depth)
    {
        var name = SingleLine(slot.Name, NameLimit);
        if (slot.NotRead)
        {
            return new(name, "Not read", null, []);
        }
        var marker = SensitiveOutputDisplay.GetMarker(slot.Value);
        var raw = slot.Value is PSObject wrapper ? wrapper.BaseObject : slot.Value;
        var type = raw?.GetType().FullName ?? "null";
        if (marker is not null)
        {
            return new(name, marker, type, []);
        }
        if (CaptureStructure(slot.Value, depth) is { } structure)
        {
            return new(name, structure.Summary, SingleLine(type, TextLimit), structure.Members);
        }
        var (_, display) = DebuggerLocalPreview.Describe(raw);
        return new(name, SingleLine(display ?? "<type only>", TextLimit), SingleLine(type, TextLimit), []);
    }

    private static IEnumerable<Slot> StoredMembers(IEnumerable<PSMemberInfo> members)
    {
        foreach (var member in members.Take(MaxMembersPerBranch + 1))
        {
            if (member is PSNoteProperty note && note.GetType() == typeof(PSNoteProperty))
            {
                yield return new(note.Name, note.Value);
            }
            else if (member is PSPropertyInfo)
            {
                yield return new(member.Name, null, NotRead: true);
            }
        }
    }

    private static IEnumerable<Slot> OrderedEntries(OrderedDictionary map)
    {
        // Enumerate this exact BCL type in insertion order without a key lookup or comparer call.
        var entries = map.GetEnumerator();
        for (var index = 0; index <= MaxMembersPerBranch && entries.MoveNext(); index++)
        {
            var label = entries.Key is string key
                ? $"['{SingleLine(key, NameLimit - 4).Replace("'", "''", StringComparison.Ordinal)}']"
                : $"[entry {index.ToString(CultureInfo.InvariantCulture)}]";
            yield return new(label, entries.Value);
        }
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

    private readonly record struct Slot(string Name, object? Value, bool NotRead = false);
}
