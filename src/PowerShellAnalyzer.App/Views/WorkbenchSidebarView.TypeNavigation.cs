using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class WorkbenchSidebarView
{
    private const int ExplorerTypeTimeoutMs = 900;
    private const int ExplorerTypePrefixLimit = 128;
    private ExplorerTypeNavigation? _explorerTypeNavigation;
    private bool _suppressExplorerTypeInput;

    private void ConfigureExplorerTypeNavigation()
    {
        SidebarExplorerTree.AddHandler(TextInputEvent, OnExplorerTypeInput, RoutingStrategies.Tunnel);
        SidebarExplorerTree.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsKeyboardFocusWithinProperty && !SidebarExplorerTree.IsKeyboardFocusWithin)
            {
                _explorerTypeNavigation = null;
                _suppressExplorerTypeInput = false;
            }
        };
    }

    private void TrackExplorerTypeNavigationKey(KeyEventArgs e)
    {
        // Don't treat shortcuts as text, but allow AltGr and composed input for file names.
        _suppressExplorerTypeInput = (e.KeyModifiers & KeyModifiers.Meta) != 0 ||
            (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt)) == KeyModifiers.Control;
        if (_suppressExplorerTypeInput || e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or
            Key.PageUp or Key.PageDown or Key.Escape or Key.Enter or Key.Tab or Key.Apps)
        {
            _explorerTypeNavigation = null;
        }
    }

    private void OnExplorerTypeInput(object? sender, TextInputEventArgs e)
    {
        if (_suppressExplorerTypeInput || _explorerRowMenu?.IsOpen == true || !SidebarExplorerTree.IsKeyboardFocusWithin ||
            e.Text is not { Length: > 0 and <= ExplorerTypePrefixLimit } text || text.Any(char.IsControl) ||
            DataContext is not MainWindowViewModel owner)
        {
            return;
        }

        var rows = GetExplorerNavigationRows();
        if (rows.Length == 0) return;

        var focused = FindRow(TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement());
        var current = Array.IndexOf(rows, focused);
        var now = Environment.TickCount64;
        var continued = _explorerTypeNavigation is { } prior && current >= 0 && ReferenceEquals(prior.Owner, owner) &&
            ReferenceEquals(rows[current].DataContext, prior.Item) && now - prior.Tick <= ExplorerTypeTimeoutMs &&
            prior.Prefix.Length + text.Length <= ExplorerTypePrefixLimit && prior.IsCurrent();
        var prefix = continued ? _explorerTypeNavigation!.Prefix + text : text;
        var next = Find(prefix, includeCurrent: continued);
        if (next is null && continued)
        {
            // A repeated letter cycles; a different letter can start a fresh lookup.
            prefix = text;
            next = Find(prefix, includeCurrent: false);
        }

        _explorerTypeNavigation = null;
        e.Handled = true;
        if (next is not { DataContext: FileExplorerItemViewModel item } || owner.CaptureExplorerRow(item) is not { } witness ||
            !TryFocusExplorerNavigationRow(next, item, witness.IsCurrent))
        {
            return;
        }
        _explorerTypeNavigation = new(owner, item, witness.IsCurrent, prefix, now);

        TreeViewItem? Find(string match, bool includeCurrent)
        {
            var start = current < 0 ? 0 : includeCurrent ? current : current + 1;
            for (var offset = 0; offset < rows.Length; offset++)
            {
                var row = rows[(start + offset) % rows.Length];
                if (row.DataContext is FileExplorerItemViewModel candidate &&
                    candidate.Name.StartsWith(match, StringComparison.OrdinalIgnoreCase)) return row;
            }
            return null;
        }
    }

    private TreeViewItem[] GetExplorerNavigationRows() =>
        SidebarExplorerTree.GetVisualDescendants().OfType<TreeViewItem>()
            .Where(row => row.IsEffectivelyVisible && row.Bounds.Height > 0 &&
                row.DataContext is FileExplorerItemViewModel { IsPlaceholder: false }).ToArray();

    private bool TryFocusExplorerNavigationRow(TreeViewItem row, FileExplorerItemViewModel item, Func<bool> isCurrent)
    {
        if (!row.Focus(NavigationMethod.Directional) || !isCurrent())
        {
            return false;
        }
        SidebarExplorerTree.SetCurrentValue(TreeView.SelectedItemProperty, item);
        ((Control?)FindExplorerHeader(row) ?? row).BringIntoView();
        return true;
    }

    private sealed record ExplorerTypeNavigation(MainWindowViewModel Owner, FileExplorerItemViewModel Item,
        Func<bool> IsCurrent, string Prefix, long Tick);
}
