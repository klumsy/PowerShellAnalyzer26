using System.Collections;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal InspectorCollectionContext? CaptureInspectorCollectionContext(object row)
    {
        var path = row switch
        {
            PropertyEntryViewModel { CanEditCollection: true } entry => entry.CapturedPath,
            InspectorInlineRowViewModel { Node.CanEditNestedCollection: true } nested => nested.Node.CapturedPath,
            PropertyNodeViewModel { TreeEditKind: InspectorTreeEditKind.Items } node => node.CapturedPath,
            _ => null
        };
        if (path is null || SelectedRunspace is not
            {
                InspectedTarget: { DebuggerScope: null } target,
                InspectorSessionSnapshot: { IsPreview: false } authority,
                CurrentInspectorSnapshot: { IsPreview: false } projection
            } runspace)
        {
            return null;
        }

        var directMember = row is PropertyEntryViewModel entryRow ? entryRow.Name :
            row is PropertyNodeViewModel { CanEditNestedCollection: false }
                ? authority.SummaryEntries.FirstOrDefault(entry => entry.CanEditCollection &&
                    path == CapturedPropertyPath.Property(CapturedPropertyPath.Root, entry.Name))?.Name : null;
        if (row is PropertyNodeViewModel { CanEditNestedCollection: false } && directMember is null) return null;
        var context = new InspectorCollectionContext(runspace, target, row, path, authority, projection, directMember);
        return IsInspectorCollectionContextCurrent(context) ? context : null;
    }

    internal bool IsInspectorCollectionContextCurrent(InspectorCollectionContext context) =>
        !_isDisposing && ReferenceEquals(SelectedRunspace, context.Runspace) &&
        ReferenceEquals(context.Runspace.SelectedInspectorTarget, context.Target) &&
        ReferenceEquals(context.Runspace.InspectedTarget, context.Target) &&
        ReferenceEquals(context.Runspace.InspectorSessionSnapshot, context.Authority) &&
        ReferenceEquals(context.Runspace.CurrentInspectorSnapshot, context.Projection) &&
        context.Runspace.InspectionRequest is null && !context.Runspace.IsWatchResumePending &&
        CanInspectTargetLive(context.Runspace, context.Target) && (context.Row switch
        {
            PropertyEntryViewModel entry => context.Runspace.InspectorEntries.Contains(entry),
            InspectorInlineRowViewModel inline => ReferenceEquals(context.Runspace.FindInlineSheetRow(context.Path), inline),
            PropertyNodeViewModel node => context.Runspace.InspectorSelectionSource == InspectorSelectionOrigin.Tree &&
                ReferenceEquals(context.Runspace.SelectedPropertyNode, node) &&
                ReferenceEquals(context.Runspace.FindInspectorTreeNode(context.Path), node),
            _ => false
        });

    internal Task<InspectorCollectionEditDraft?> OpenInspectorCollectionAsync(InspectorCollectionContext context,
        CancellationToken cancellationToken) => context.DirectMember is { } member
        ? context.Runspace.Session.OpenInspectorCollectionEditAsync(context.Target.RawValue, context.Authority, member, cancellationToken)
        : context.Runspace.Session.OpenInspectorNestedCollectionEditAsync(context.Target.RawValue, context.Authority, context.Path, cancellationToken);

    internal static void DiscardInspectorCollection(InspectorCollectionContext context, InspectorCollectionEditDraft draft) =>
        context.Runspace.Session.DiscardInspectorCollectionEdit(draft);

    internal void RefreshUnavailableInspectorCollection(InspectorCollectionContext context)
    {
        if (IsInspectorCollectionContextCurrent(context))
        {
            UpdateInspectorFromTarget(context.Runspace, force: true, evaluateDeferred: false);
        }
    }

    internal async Task<string?> ApplyInspectorCollectionAsync(InspectorCollectionContext context, InspectorCollectionEditDraft draft,
        InspectorCollectionEditSubmission submission, CancellationToken cancellationToken)
    {
        if (!IsInspectorCollectionContextCurrent(context))
        {
            return "The collection is no longer selected.";
        }

        var runspace = context.Runspace;
        var history = runspace.ResultHistory;
        var result = await SubmitCollectionEditAsync(runspace, draft, submission, cancellationToken).ConfigureAwait(false);
        if (result.Snapshot is not { } updated)
        {
            return result.Error ?? "Could not apply the collection changes.";
        }
        if (ReferenceEquals(updated, context.Authority))
        {
            return null;
        }

        var resultsEdit = PrepareResultsCollectionUpdate(result);

        await _uiDispatcher.InvokeAsync(() =>
        {
            if (!cancellationToken.IsCancellationRequested && IsInspectorCollectionContextCurrent(context))
            {
                context.IsPublishing = true;
                try
                {
                    ApplyInspectorSnapshot(runspace, updated, CaptureInspectorSelection(runspace),
                        displaySnapshot: PreserveOtherPagedBranches(context, updated, result));
                    context.HasPublished = true;
                }
                finally
                {
                    context.IsPublishing = false;
                }
            }
            if (resultsEdit is not null)
            {
                RefreshResultsAfterCollectionEdit(runspace, history, resultsEdit);
            }
        });
        return null;
    }

    private static Task<InspectorCollectionEditResult> SubmitCollectionEditAsync(RunspaceTabViewModel runspace,
        InspectorCollectionEditDraft draft, InspectorCollectionEditSubmission submission, CancellationToken cancellationToken) =>
        submission.DictionaryEntries is { } entries
            ? runspace.Session.ApplyInspectorDictionaryEditAsync(draft, entries, cancellationToken)
            : submission.MixedArrayEntries is { } mixed
                ? runspace.Session.ApplyInspectorMixedArrayEditAsync(draft, mixed, cancellationToken)
                : runspace.Session.ApplyInspectorCollectionEditAsync(draft, submission.Values, cancellationToken);

    private static IResultHierarchyCollectionEdit? PrepareResultsCollectionUpdate(InspectorCollectionEditResult result) =>
        result is { Replacement: { } change, ConfirmedItems: { } values } ? change.Value switch
        {
            Array replacement when values.Count == replacement.Length =>
                new ResultHierarchySequenceEdit(change.Owner, change.Member, change.Previous, replacement, values),
            IList replacement when KnownClrList.GetElementType(replacement.GetType()) is not null && values.Count == replacement.Count =>
                new ResultHierarchySequenceEdit(change.Owner, change.Member, change.Previous, replacement, values),
            IDictionary replacement when result.ConfirmedKeys is { } keys && keys.Count == values.Count =>
                new ResultHierarchyDictionaryEdit(change.Owner, change.Member, change.Previous, replacement, keys, values),
            _ => null
        } : null;

    private static ObjectInspectionSnapshot? PreserveOtherPagedBranches(InspectorCollectionContext context,
        ObjectInspectionSnapshot updated, InspectorCollectionEditResult result)
    {
        if (ReferenceEquals(context.Authority, context.Projection) || context.Projection.Tree.Count != 1 ||
            updated.Tree.Count != 1)
        {
            return null;
        }

        if (context.DirectMember is null)
            return result is { Replacement: { } change, ConfirmedItems: { } items }
                ? ObjectInspectionService.ReplaceCapturedNestedCollection(context.Projection, change, items, result.ConfirmedKeys) : null;

        var root = updated.Tree[0];
        var path = context.Path;
        var branch = root.Children.Single(child => child.CapturedPath == path);
        return updated with
        {
            Tree = [root with
            {
                Children = context.Projection.Tree[0].Children.Select(child => child.CapturedPath == path ? branch : child).ToArray()
            }]
        };
    }

    internal sealed record InspectorCollectionContext(RunspaceTabViewModel Runspace, InspectorTargetViewModel Target,
        object Row, string Path, ObjectInspectionSnapshot Authority, ObjectInspectionSnapshot Projection, string? DirectMember)
    {
        internal bool IsPublishing { get; set; }
        internal bool HasPublished { get; set; }
    }
}
