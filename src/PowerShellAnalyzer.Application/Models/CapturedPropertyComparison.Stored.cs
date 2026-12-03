using System.Collections;
using System.Management.Automation;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Application.Models;

public static partial class CapturedPropertyComparison
{
    public static Pair CompareStoredOutputs(string baselineLabel, object? baseline, string currentLabel, object? current,
        CancellationToken token)
    {
        var left = new StoredOutputCapture(token).Capture(baselineLabel, baseline);
        var right = new StoredOutputCapture(token).Capture(currentLabel, current);
        return new(left, right, Compare(left, right, token));
    }

    private sealed class StoredOutputCapture(CancellationToken token)
    {
        private const int MaxChildren = 48;
        private readonly HashSet<object> _ancestors = new(ReferenceEqualityComparer.Instance);
        private int _remaining = NestedLimit;

        internal Snapshot Capture(string label, object? value)
        {
            var type = (value is PSObject wrapper ? wrapper.BaseObject : value)?.GetType();
            var properties = new Dictionary<string, Property>(StringComparer.OrdinalIgnoreCase);
            const string name = "(output value)";
            var isRecord = type == typeof(PSCustomObject);
            var captured = Read(name, CapturedPropertyPath.Root, value, 0);
            var complete = !captured.IsUnavailable;
            if (isRecord && captured.Branch is { } record)
            {
                foreach (var child in record.Children)
                {
                    // Keep a record's literal property separate from the whole value of a scalar or container.
                    var key = child.Key.StartsWith('\0') ? "\0" + child.Key : child.Key;
                    if (!properties.TryAdd(key, child.Value))
                        properties[key] = new(child.Value.Name, "<ambiguous name>", null, false, true);
                }
                complete = record.Complete;
            }
            else
                properties.Add("\0value", captured);
            return new(label, type?.FullName ?? "null", false, properties.AsReadOnly()) { HasCompleteProperties = complete };
        }

        private Property Read(string name, string path, object? value, int depth)
        {
            token.ThrowIfCancellationRequested();
            _remaining--;
            var wrapper = value as PSObject;
            var raw = wrapper is null ? value : wrapper.BaseObject;
            var type = raw?.GetType();
            var typeName = type?.FullName ?? "null";
            if (raw is null) return new(name, "<null>", typeName, true, false);
            if (SensitiveOutputDisplay.GetMarker(raw) is { } redacted) return Unavailable(redacted);
            if (ResultSnapshotProjection.GetScalarText(raw) is { } text)
                return new(name, Bound(text), typeName, false, text.Length > DisplayLimit);

            var kind = raw switch
            {
                PSCustomObject when wrapper?.GetType() == typeof(PSObject) => InspectionComparisonKind.PropertyBag,
                Array array when array.GetType().IsSZArray => InspectionComparisonKind.Array,
                IDictionary when ResultSnapshotProjection.IsSafeDictionary(type!) => InspectionComparisonKind.Dictionary,
                _ => InspectionComparisonKind.Unavailable
            };
            if (kind == InspectionComparisonKind.Unavailable) return Unavailable("<not captured>");
            var identity = kind == InspectionComparisonKind.PropertyBag ? wrapper! : raw;
            if (depth >= DepthLimit) return IncompleteBranch("<depth limit>");
            if (!_ancestors.Add(identity)) return Unavailable("<cycle>");

            try
            {
                var children = new List<Child>();
                var complete = kind switch
                {
                    InspectionComparisonKind.PropertyBag => ReadNotes(wrapper!, path, depth, children),
                    InspectionComparisonKind.Array => ReadArray((Array)raw, path, depth, children),
                    _ => ReadDictionary((IDictionary)raw, path, depth, children)
                };
                return new(name, $"[{children.Count} captured]", typeName, false, false)
                {
                    Branch = new(kind, typeName, complete, children.AsReadOnly())
                };
            }
            catch (Exception error) when (error is InvalidOperationException or ExtendedTypeSystemException)
            {
                return IncompleteBranch("<unavailable during capture>");
            }
            finally { _ancestors.Remove(identity); }

            Property Unavailable(string display) => new(name, display, typeName, false, true);
            Property IncompleteBranch(string display) => new(name, display, typeName, false, false)
                { Branch = new(kind, typeName, false, []) };
        }

        private bool ReadNotes(PSObject record, string path, int depth, List<Child> children)
        {
            if (record.Members["PSExtended"] is not PSMemberSet extended) return false;
            var complete = true;
            var count = 0;
            foreach (var property in extended.Properties)
            {
                token.ThrowIfCancellationRequested();
                if (_remaining <= 0 || count++ == MaxChildren) return false;
                var name = property.Name;
                if (name.Length > PathLimit || CapturedPropertyPath.Property(path, name) is not { Length: <= PathLimit } childPath)
                {
                    complete = false;
                    continue;
                }
                if (property.GetType() == typeof(PSNoteProperty))
                    children.Add(new(name, childPath, Read(name, childPath, property.Value, depth + 1)));
                else
                {
                    _remaining--;
                    children.Add(new(name, childPath, new(name, "<not evaluated>", null, false, true)));
                }
            }
            return complete;
        }

        private bool ReadArray(Array array, string path, int depth, List<Child> children)
        {
            var count = Math.Min(array.Length, MaxChildren);
            for (var index = 0; index < count; index++)
            {
                token.ThrowIfCancellationRequested();
                if (_remaining <= 0 || CapturedPropertyPath.Index(path, index) is not { Length: <= PathLimit } childPath) return false;
                var suffix = childPath[path.Length..];
                children.Add(new(suffix, childPath, Read(suffix, childPath, array.GetValue(index), depth + 1)));
            }
            return count == array.Length;
        }

        private bool ReadDictionary(IDictionary dictionary, string path, int depth, List<Child> children)
        {
            var complete = true;
            var count = 0;
            foreach (DictionaryEntry entry in dictionary)
            {
                token.ThrowIfCancellationRequested();
                if (_remaining <= 0 || count++ == MaxChildren) return false;
                // Exact string keys only: never format an arbitrary key or invoke the map's comparer.
                if (entry.Key is not string { Length: <= PathLimit } key ||
                    CapturedPropertyPath.DictionaryKey(path, key, 0) is not { Length: <= PathLimit } childPath)
                {
                    complete = false;
                    continue;
                }
                children.Add(new(key, childPath, Read(key, childPath, entry.Value, depth + 1)));
            }
            return complete;
        }
    }
}
