using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private static CollectionEditSlot? CaptureCollectionSlot(object container, ObjectInspectionNode branch, object raw,
        Func<bool>[] route, ObjectInspectionEntry? summary = null)
    {
        if (branch is not { CapturedPath: { } path, CollectionContinuation: null } ||
            ReadCollectionNote(container, branch.Name) is not { } note || !ReferenceEquals(note.Value, raw) ||
            !ReferenceEquals(branch.CapturedValue?.Value, raw) || ReadEditableCollection(raw) is not { } state)
            return null;

        // At the normal inspection depth limit, a nested note may have an unexpanded typed collection.
        // Its bounded literal state is copied now, not fetched using the saved path during editing.
        var depthLimited = summary is null && branch.Children.Count == 0 && branch.DisplayValue != "<cycle>";
        if (!depthLimited && (branch.Children.Count != state.Values.Length ||
            !branch.HasCapturedCollectionItems && state.Values.Length != 0 || !CapturedItemsMatch(path, branch, state))) return null;
        if (depthLimited && state.Values.Cast<object?>().Any(value => value is float f && !float.IsFinite(f) ||
            value is double d && !double.IsFinite(d) || FormatCollectionItem(value) is { Length: > MaxEditableCollectionTextLength })) return null;

        return new(path, container, note, raw, state, route, summary);
    }

    private static ObjectInspectionNode CaptureNestedCollectionSlots(ObjectInspectionNode parent, List<CollectionEditSlot> slots,
        List<Func<bool>> route, CancellationToken token)
    {
        if (parent.CapturedPath is not { } parentPath || parent.CapturedValue?.Value is not { } container) return parent;
        ObjectInspectionNode[]? updated = null;
        for (var index = 0; index < parent.Children.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var child = parent.Children[index];
            var next = child.CanEditNestedCollection ? child with { CanEditNestedCollection = false } : child;
            if (child.CapturedPath is { } path && child.CapturedValue?.Value is { } raw)
            {
                if (path == CapturedPropertyPath.Property(parentPath, child.Name) &&
                    ReadCollectionNote(container, child.Name) is { } note && ReferenceEquals(note.Value, raw))
                {
                    if (route.Count != 0 && CaptureCollectionSlot(container, child, raw, route.ToArray()) is { } slot)
                    {
                        slots.Add(slot);
                        next = next with { CanEditNestedCollection = true };
                    }
                    else if (child.Children.Count > 0)
                    {
                        route.Add(() => ReferenceEquals(ReadCollectionNote(container, child.Name), note) && ReferenceEquals(note.Value, raw));
                        next = CaptureNestedCollectionSlots(next, slots, route, token);
                        route.RemoveAt(route.Count - 1);
                    }
                }
                else if (child.Children.Count > 0 && CaptureCollectionEdge(container, parentPath, path, index, raw) is { } step)
                {
                    route.Add(step);
                    next = CaptureNestedCollectionSlots(next, slots, route, token);
                    route.RemoveAt(route.Count - 1);
                }
            }
            if (!ReferenceEquals(next, child))
            {
                updated ??= parent.Children.ToArray();
                updated[index] = next;
            }
        }
        return updated is null ? parent : parent with { Children = updated };
    }
}
