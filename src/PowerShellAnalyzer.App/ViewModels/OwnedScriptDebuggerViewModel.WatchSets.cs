using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class OwnedScriptDebuggerViewModel
{
    internal bool CanTransferWatchSet => !_closing && !_watchBusy && !IsEditingWatch;

    internal DebuggerWatchSetEntry[] CaptureWatchSet() =>
        Watches.Select(row => new DebuggerWatchSetEntry(row.Expression, row.IsPinned)).ToArray();

    internal void RestoreWatchWorkspaceDefinitions(IEnumerable<SavedWatchDefinition> definitions)
    {
        foreach (var saved in definitions)
        {
            var row = new WatchRow(saved.Expression);
            row.SetEnabled(saved.Enabled);
            if (saved.PinOrder.HasValue) row.TogglePin();
            Watches.Add(row);
        }
        if (Watches.Count > 0) IsWatchPaneOpen = true;
        NotifyWatchActions();
    }

    internal int MergeWatchSet(IReadOnlyList<DebuggerWatchSetEntry> set)
    {
        if (!CanTransferWatchSet) return 0;
        var additions = DebuggerWatchSet.Missing(set, Watches.Select(row => row.Expression));
        if (Watches.Count + additions.Length > WatchLimit)
            throw new InvalidDataException($"Private Watch holds up to {WatchLimit} expressions. Remove some before importing this set.");
        WatchRow? first = null;
        foreach (var item in additions)
        {
            var entry = new WatchRow(item.Expression);
            entry.SetEnabled(false);
            if (item.Pinned) entry.TogglePin();
            Watches.Add(entry);
            first ??= entry;
        }
        if (first is not null)
        {
            IsWatchPaneOpen = true;
            RevealAddedOrEditedWatch(first);
        }
        NotifyWatchActions();
        return additions.Length;
    }

    internal void ReportWatchSetStatus(string message)
    {
        _watchSetNotice = message;
        OnPropertyChanged(nameof(WatchAvailability));
    }
}
