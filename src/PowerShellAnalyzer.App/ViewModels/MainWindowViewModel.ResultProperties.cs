using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal async Task<ResultPropertyApplyResult> ApplyResultPropertiesAsync(RunspaceTabViewModel runspace,
        CancellationTokenSource history, ResultPropertyReview review, ResultSharedProperty property, string literal, CancellationToken token)
    {
        var applied = await runspace.Session.ApplyResultPropertyReviewAsync(review, property, literal, token).ConfigureAwait(false);
        if (applied.Error is not null) return applied;
        await _uiDispatcher.InvokeAsync(() =>
        {
            if (_isDisposing || runspace.IsRetired || !ReferenceEquals(runspace.ResultHistory, history) || history.IsCancellationRequested)
                return;
            foreach (var change in applied.Changes)
            {
                RefreshHierarchyAfterNoteEdit(runspace, history, change.Owner, change.Before, change.Confirmed, change.Caption,
                    runspace.FindInspectorTarget(change.Owner));
            }
            if (applied.Changes.Count > 0)
            {
                RefreshCapturedResultTable(runspace, table => ResultTableProjectionService.ReplaceCapturedScalars(table, applied.Changes));
                if (ReferenceEquals(SelectedRunspace, runspace) && runspace.SelectedInspectorTarget is { } target &&
                    applied.Changes.Any(change => ReferenceEquals(change.Owner, target.RawValue)))
                    UpdateInspectorFromTarget(runspace, force: true);
            }
            if (ReferenceEquals(SelectedRunspace, runspace))
                StatusText = applied.Changes.Count == 0 ? "The selected objects already have that value." :
                    $"Updated {property.Name} on {applied.Changes.Count:N0} {(applied.Changes.Count == 1 ? "object" : "objects")}.";
        });
        return applied;
    }
}
