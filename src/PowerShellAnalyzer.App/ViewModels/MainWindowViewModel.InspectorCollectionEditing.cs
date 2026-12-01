using System.Collections;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal InspectorCollectionContext? CaptureInspectorCollectionContext(PropertyEntryViewModel entry)
    {
        if (!entry.CanEditCollection || SelectedRunspace is not
            {
                InspectedTarget: { DebuggerScope: null } target,
                InspectorSessionSnapshot: { IsPreview: false } authority,
                CurrentInspectorSnapshot: { IsPreview: false } projection
            } runspace)
        {
            return null;
        }

        var context = new InspectorCollectionContext(runspace, target, entry, authority, projection);
        return IsInspectorCollectionContextCurrent(context) ? context : null;
    }

    internal bool IsInspectorCollectionContextCurrent(InspectorCollectionContext context) =>
        !_isDisposing && ReferenceEquals(SelectedRunspace, context.Runspace) &&
        ReferenceEquals(context.Runspace.SelectedInspectorTarget, context.Target) &&
        ReferenceEquals(context.Runspace.InspectedTarget, context.Target) &&
        ReferenceEquals(context.Runspace.InspectorSessionSnapshot, context.Authority) &&
        ReferenceEquals(context.Runspace.CurrentInspectorSnapshot, context.Projection) &&
        context.Runspace.InspectionRequest is null && !context.Runspace.IsWatchResumePending &&
        CanInspectTargetLive(context.Runspace, context.Target) && context.Runspace.InspectorEntries.Contains(context.Entry);

    internal Task<InspectorCollectionEditDraft?> OpenInspectorCollectionAsync(InspectorCollectionContext context,
        CancellationToken cancellationToken) => context.Runspace.Session.OpenInspectorCollectionEditAsync(
            context.Target.RawValue, context.Authority, context.Entry.Name, cancellationToken);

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
        var result = await (submission.DictionaryEntries is { } entries
            ? runspace.Session.ApplyInspectorDictionaryEditAsync(draft, entries, cancellationToken)
            : runspace.Session.ApplyInspectorCollectionEditAsync(draft, submission.Values, cancellationToken)).ConfigureAwait(false);
        if (result.Snapshot is not { } updated)
        {
            return result.Error ?? "Could not apply the collection changes.";
        }
        if (ReferenceEquals(updated, context.Authority))
        {
            return null;
        }

        var member = context.Entry.Name;
        var previous = context.Authority.SummaryEntries.FirstOrDefault(entry => entry.Name == member && entry.CanEditCollection);
        var confirmed = updated.SummaryEntries.FirstOrDefault(entry => entry.Name == member && entry.CanEditCollection);
        IResultHierarchyCollectionEdit? resultsEdit = null;
        if (previous?.RawValue is { } oldValue && result.ConfirmedItems is { } values)
        {
            resultsEdit = confirmed?.RawValue switch
            {
                Array replacement when values.Count == replacement.Length =>
                    new ResultHierarchyArrayEdit(context.Target.RawValue, member, oldValue, replacement, values),
                IDictionary replacement when result.ConfirmedKeys is { } keys && keys.Count == values.Count =>
                    new ResultHierarchyDictionaryEdit(context.Target.RawValue, member, oldValue, replacement, keys, values),
                _ => null
            };
        }

        await _uiDispatcher.InvokeAsync(() =>
        {
            if (!cancellationToken.IsCancellationRequested && IsInspectorCollectionContextCurrent(context))
            {
                context.IsPublishing = true;
                try
                {
                    ApplyInspectorSnapshot(runspace, updated, CaptureInspectorSelection(runspace),
                        displaySnapshot: PreserveOtherPagedBranches(context, updated));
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

    private static ObjectInspectionSnapshot? PreserveOtherPagedBranches(InspectorCollectionContext context,
        ObjectInspectionSnapshot updated)
    {
        if (ReferenceEquals(context.Authority, context.Projection) || context.Projection.Tree.Count != 1 ||
            updated.Tree.Count != 1)
        {
            return null;
        }

        var root = updated.Tree[0];
        var path = context.Entry.CapturedPath;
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
        PropertyEntryViewModel Entry, ObjectInspectionSnapshot Authority, ObjectInspectionSnapshot Projection)
    {
        internal bool IsPublishing { get; set; }
    }
}
