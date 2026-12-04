using System.Collections;
using System.Collections.Specialized;
using System.Globalization;
using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public static class ResultSnapshotProjection
{
    public static ResultSnapshot Capture(IReadOnlyList<object?> outputs, int outputCount, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(outputCount, outputs.Count);
        token.ThrowIfCancellationRequested();
        var context = new CaptureContext(token);
        var roots = new List<ResultSnapshotNode>(Math.Min(ResultSnapshot.MaxRoots, outputs.Count));
        for (var index = 0; index < outputs.Count && index < ResultSnapshot.MaxRoots && context.CanReadMore; index++)
            roots.Add(context.Read(Index(index), outputs[index], 0));
        return new(DateTimeOffset.UtcNow, outputCount, roots, context.HasOmissions || roots.Count < outputCount);
    }

    private static string Index(int index) => index.ToString(CultureInfo.InvariantCulture);

    private sealed class CaptureContext(CancellationToken token)
    {
        private readonly HashSet<object> _ancestors = new(ReferenceEqualityComparer.Instance);
        private int _nodes;
        private int _characters;

        public bool HasOmissions { get; private set; }
        public bool CanReadMore => _nodes < ResultSnapshot.MaxNodes && _characters < ResultSnapshot.MaxTotalText;

        public ResultSnapshotNode Read(string name, object? value, int depth)
        {
            token.ThrowIfCancellationRequested();
            name = Limit(name);
            _nodes++;
            var bag = value as PSObject;
            var raw = bag is null ? value : bag.BaseObject;
            var type = raw?.GetType();
            var typeName = Limit(type?.Name ?? "null");
            if (raw is null || type is null)
                return Leaf(ResultSnapshotKind.Null, "<null>");
            if (SensitiveOutputDisplay.GetMarker(raw) is { } marker)
                return Omit(ResultSnapshotKind.Redacted, marker);
            if (GetScalarText(raw) is { } text)
                return Leaf(ResultSnapshotKind.Scalar, text);

            var identity = raw is PSCustomObject ? value! : raw;
            if (!_ancestors.Add(identity))
                return Omit(ResultSnapshotKind.Cycle, "<cycle>");

            try
            {
                if (depth >= ResultSnapshot.MaxDepth)
                    return Omit(ResultSnapshotKind.Truncated, "<depth limit>");
                if (raw is IDictionary dictionary && IsSafeDictionary(type))
                    return Branch(ResultSnapshotKind.Dictionary, ReadMap(dictionary, depth));
                if (raw is IEnumerable sequence && IsSafeSequence(type))
                    return Branch(ResultSnapshotKind.Sequence, ReadSequence(sequence, depth));
                if (raw is PSCustomObject && bag is not null && bag.GetType() == typeof(PSObject))
                    return Branch(ResultSnapshotKind.Record, ReadNotes(bag, depth));
                return Omit(ResultSnapshotKind.Opaque, "<live object not evaluated>");
            }
            catch (Exception error) when (error is InvalidOperationException or ExtendedTypeSystemException)
            {
                return Omit(ResultSnapshotKind.Opaque, "<unavailable during capture>");
            }
            finally
            {
                _ancestors.Remove(identity);
            }

            ResultSnapshotNode Branch(ResultSnapshotKind kind, (List<ResultSnapshotNode> Children, bool Complete) result) =>
                new(name, typeName, Limit($"[{result.Children.Count} captured]"), kind, result.Children)
                {
                    ChildrenComplete = result.Complete
                };
            ResultSnapshotNode Leaf(ResultSnapshotKind kind, string label) =>
                new(name, typeName, Limit(label), kind, []);
            ResultSnapshotNode Omit(ResultSnapshotKind kind, string label)
            {
                HasOmissions = true;
                return Leaf(kind, label);
            }
        }

        private (List<ResultSnapshotNode>, bool) ReadMap(IDictionary dictionary, int depth)
        {
            var children = new List<ResultSnapshotNode>();
            foreach (DictionaryEntry entry in dictionary)
            {
                if (!CanReadMore)
                    return Incomplete(children);
                var key = entry.Key is PSObject wrapper ? wrapper.BaseObject : entry.Key;
                var redaction = SensitiveOutputDisplay.GetMarker(key);
                var caption = key is null ? "<null>" : redaction ?? GetScalarText(key);
                if (caption is null || redaction is not null)
                    HasOmissions = true;
                var keyType = Limit(key?.GetType().Name ?? "null");
                children.Add(Read(caption ?? $"<key {children.Count}: {key?.GetType().Name}>", entry.Value, depth + 1)
                    with { KeyTypeName = keyType });
            }
            return (children, true);
        }

        private (List<ResultSnapshotNode>, bool) ReadSequence(IEnumerable sequence, int depth)
        {
            var children = new List<ResultSnapshotNode>();
            foreach (var item in sequence)
            {
                if (!CanReadMore)
                    return Incomplete(children);
                children.Add(Read(Index(children.Count), item, depth + 1));
            }
            return (children, true);
        }

        private (List<ResultSnapshotNode>, bool) ReadNotes(PSObject bag, int depth)
        {
            var children = new List<ResultSnapshotNode>();
            foreach (var property in bag.Properties)
            {
                token.ThrowIfCancellationRequested();
                if (!CanReadMore)
                    return Incomplete(children);
                if (property.GetType() == typeof(PSNoteProperty))
                    children.Add(Read(property.Name, property.Value, depth + 1));
                else
                {
                    HasOmissions = true;
                    _nodes++;
                    children.Add(new(Limit(property.Name), Limit(property.MemberType.ToString()),
                        Limit("<not evaluated>"), ResultSnapshotKind.Deferred, []));
                }
            }
            return (children, true);
        }

        private (List<ResultSnapshotNode>, bool) Incomplete(List<ResultSnapshotNode> children)
        {
            HasOmissions = true;
            return (children, false);
        }

        private string Limit(string text)
        {
            var maximum = Math.Min(ResultSnapshot.MaxTextLength, ResultSnapshot.MaxTotalText - _characters);
            if (text.Length > maximum)
            {
                HasOmissions = true;
                if (maximum == 0)
                    return string.Empty;
                var count = maximum - 1;
                if (count > 0 && char.IsHighSurrogate(text[count - 1]))
                    count--;
                text = text[..count] + "\u2026";
            }
            _characters += text.Length;
            return text;
        }
    }

    // Never enumerate a user-defined collection or ask an arbitrary value for a caption.
    internal static bool IsSafeDictionary(Type type) =>
        type == typeof(Hashtable) || type == typeof(OrderedDictionary) || type == typeof(SortedList) ||
        type.IsGenericType && type.GetGenericTypeDefinition() is var definition &&
        (definition == typeof(Dictionary<,>) || definition == typeof(OrderedDictionary<,>) ||
         definition == typeof(SortedDictionary<,>) || definition == typeof(SortedList<,>));

    private static bool IsSafeSequence(Type type) => type.IsArray || type == typeof(ArrayList) ||
        type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>);

    internal static string? GetScalarText(object value) => value switch
    {
        string text => text,
        char character => character.ToString(),
        bool boolean => boolean ? "true" : "false",
        DateTime time => time.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset time => time.ToString("O", CultureInfo.InvariantCulture),
        DateOnly date => date.ToString("O", CultureInfo.InvariantCulture),
        TimeOnly time => time.ToString("O", CultureInfo.InvariantCulture),
        TimeSpan elapsed => elapsed.ToString("c", CultureInfo.InvariantCulture),
        Guid identifier => identifier.ToString("D"),
        Enum enumeration => enumeration.ToString(),
        sbyte or byte or short or ushort or int or uint or long or ulong or nint or nuint or Int128 or UInt128 or decimal =>
            ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture),
        Half or float or double => ((IFormattable)value).ToString("R", CultureInfo.InvariantCulture),
        _ => null
    };
}
