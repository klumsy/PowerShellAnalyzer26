using System.Collections.ObjectModel;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

[Flags]
internal enum ExplorerVisibility { All = 0, HideHidden = 1, HideBuild = 2 }

internal sealed class ExplorerDirectoryItems : ObservableCollection<FileExplorerItemViewModel>
{
    private readonly ObservableCollection<FileExplorerItemViewModel> _visible = [];
    private ExplorerVisibility _filter;

    internal ExplorerDirectoryItems() => Visible = new(_visible);

    internal ReadOnlyObservableCollection<FileExplorerItemViewModel> Visible { get; }

    internal static bool Shows(FileExplorerItemViewModel item, ExplorerVisibility filter) =>
        item.IsPlaceholder || Shows(item.IsHidden, item.IsBuildFolder, filter);

    internal static bool Shows(WorkspaceFileEntry entry, ExplorerVisibility filter) =>
        Shows(FileExplorerItemViewModel.IsHiddenEntry(entry.Name, entry.IsDirectory, entry.HiddenAttribute),
            FileExplorerItemViewModel.IsBuildFolderEntry(entry.Name, entry.IsDirectory), filter);

    private static bool Shows(bool hidden, bool buildFolder, ExplorerVisibility filter) =>
        !(filter.HasFlag(ExplorerVisibility.HideHidden) && hidden) && !(filter.HasFlag(ExplorerVisibility.HideBuild) && buildFolder);

    internal void SetFilter(ExplorerVisibility filter)
    {
        if (_filter == filter) return;
        _filter = filter;
        for (var index = _visible.Count - 1; index >= 0; index--)
            if (!Shows(_visible[index], filter)) _visible.RemoveAt(index);

        // The retained rows are already ordered. Insert newly visible rows without
        // resetting the source, containers or selection for the retained rows.
        var destination = 0;
        foreach (var item in this)
        {
            if (!Shows(item, filter)) continue;
            if (destination == _visible.Count || !ReferenceEquals(_visible[destination], item))
                _visible.Insert(destination, item);
            destination++;
        }
    }

    internal void UpdateHiddenAttribute(FileExplorerItemViewModel item, bool hidden)
    {
        if (item.HiddenAttribute == hidden) return;
        var shown = Shows(item, _filter);
        item.HiddenAttribute = hidden;
        if (shown && !Shows(item, _filter)) _visible.Remove(item);
        else if (!shown && Shows(item, _filter)) _visible.Insert(VisibleIndex(IndexOf(item)), item);
    }

    protected override void InsertItem(int index, FileExplorerItemViewModel item)
    {
        base.InsertItem(index, item);
        if (Shows(item, _filter)) _visible.Insert(index == Count - 1 ? _visible.Count : VisibleIndex(index), item);
    }

    protected override void RemoveItem(int index)
    {
        var item = this[index];
        base.RemoveItem(index);
        if (Shows(item, _filter)) _visible.Remove(item);
    }

    protected override void SetItem(int index, FileExplorerItemViewModel item)
    {
        var before = this[index];
        base.SetItem(index, item);
        var shown = Shows(item, _filter);
        if (Shows(before, _filter))
        {
            var oldIndex = _visible.IndexOf(before);
            if (shown) _visible[oldIndex] = item;
            else _visible.RemoveAt(oldIndex);
        }
        else if (shown) _visible.Insert(VisibleIndex(index), item);
    }

    protected override void MoveItem(int oldIndex, int newIndex)
    {
        var item = this[oldIndex];
        base.MoveItem(oldIndex, newIndex);
        if (!Shows(item, _filter)) return;
        var visibleOld = _visible.IndexOf(item);
        var visibleNew = VisibleIndex(newIndex);
        if (visibleOld != visibleNew) _visible.Move(visibleOld, visibleNew);
    }

    protected override void ClearItems()
    {
        base.ClearItems();
        _visible.Clear();
    }

    private int VisibleIndex(int index)
    {
        if (_filter == ExplorerVisibility.All) return index;
        var visible = 0;
        for (var i = 0; i < index; i++)
            if (Shows(this[i], _filter)) visible++;
        return visible;
    }
}
