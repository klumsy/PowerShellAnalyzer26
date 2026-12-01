using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal bool CanTransferWatchSet(RunspaceTabViewModel runspace) =>
        !_isDisposing && ReferenceEquals(SelectedRunspace, runspace) && Runspaces.Contains(runspace) &&
        runspace.EditingWatchEntry is null && !runspace.IsPausedWatchActive && !runspace.IsWatchResumePending;

    internal static DebuggerWatchSetEntry[] CaptureWatchSet(RunspaceTabViewModel runspace) =>
        runspace.WatchEntries.Select(entry => new DebuggerWatchSetEntry(entry.Expression, entry.IsPinned)).ToArray();

    internal int MergeWatchSet(RunspaceTabViewModel runspace, IReadOnlyList<DebuggerWatchSetEntry> set)
    {
        if (!CanTransferWatchSet(runspace)) return 0;
        var additions = DebuggerWatchSet.Missing(set, runspace.WatchEntries.Select(row => row.Expression));
        var nextPin = runspace.PinnedWatchEntries.Count == 0 ? 0 : runspace.PinnedWatchEntries.Max(row => row.PinnedOrder) + 1;
        DebuggerWatchEntryViewModel? first = null;
        foreach (var item in additions)
        {
            var entry = new DebuggerWatchEntryViewModel(item.Expression)
            {
                IsEnabled = false, IsPinned = item.Pinned, PinnedOrder = item.Pinned ? nextPin++ : 0
            };
            SetDeferredWatchValue(runspace, entry);
            runspace.WatchEntries.Add(entry);
            first ??= entry;
        }
        SyncPinnedWatchEntries(runspace);
        if (first is not null)
        {
            runspace.IsDebuggerWatchExpanded = true;
            runspace.SelectWatchIfShown(first);
        }
        return additions.Length;
    }

    internal void ReportWatchSetStatus(RunspaceTabViewModel runspace, string message) => SetWatchStatus(runspace, message);
}
