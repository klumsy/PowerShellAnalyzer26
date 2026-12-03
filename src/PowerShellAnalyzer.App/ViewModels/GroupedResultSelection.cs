using Avalonia.Controls;
using Avalonia.Controls.Selection;

namespace PowerShellAnalyzer.App.ViewModels;

internal static class GroupedResultSelection
{
    internal static bool IsVisible(HierarchicalTreeDataGridSource<ResultTreeNodeViewModel> source, IndexPath path)
    {
        for (var depth = 1; depth < path.Count; depth++)
        {
            if (!source.TryGetModelAt(path.Slice(0, depth), out var parent) || parent is not { IsGroupExpanded: true })
                return false;
        }
        return path.Count > 0;
    }

    internal static void RemoveHidden(ITreeSelectionModel selection, Func<IndexPath, bool> isHidden, IndexPath fallback)
    {
        if (selection.Count == 0) return;
        var hidden = selection.SelectedIndexes.Where(isHidden).ToArray();
        if (hidden.Length == selection.Count)
        {
            selection.SelectedIndex = fallback;
            return;
        }

        if (hidden.Length != 0)
        {
            selection.BeginBatchUpdate();
            try
            {
                foreach (var path in hidden) selection.Deselect(path);
            }
            finally
            {
                selection.EndBatchUpdate();
            }
        }

        if (isHidden(selection.AnchorIndex)) selection.AnchorIndex = selection.SelectedIndex;
        if (isHidden(selection.RangeAnchorIndex)) selection.RangeAnchorIndex = selection.SelectedIndex;
    }
}
