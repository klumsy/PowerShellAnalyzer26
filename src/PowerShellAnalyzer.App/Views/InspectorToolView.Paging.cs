using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorToolView
{
    private bool HandlePropertySheetPaging(KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.PageUp or Key.PageDown) ||
            _edit?.Entry is { IsEditing: true } or { IsCommitting: true } ||
            e.Source is not ListBoxItem origin || !ReferenceEquals(origin.Parent, InspectorPropertySheetList) ||
            GetCurrentPropertySheetRunspace() is not { } runspace ||
            InspectorPropertySheetList.FindDescendantOfType<ScrollContentPresenter>() is not { Bounds.Height: > 0 } viewport ||
            origin.Bounds.Height <= 0)
        {
            return false;
        }

        var list = InspectorPropertySheetList;
        var items = runspace.InspectorSheetItems;
        var start = list.IndexFromContainer(origin);
        if (start < 0 || start >= items.Count || !ReferenceEquals(origin.DataContext, items[start]))
        {
            return false;
        }

        // Rows are a compact single line outside inline edit. Keep one row of overlap where possible.
        var stride = Math.Max(1, (int)(viewport.Bounds.Height / origin.Bounds.Height) - 1);
        var index = Math.Clamp(start + (e.Key == Key.PageDown ? stride : -stride), 0, items.Count - 1);
        e.Handled = true;
        if (index == start)
        {
            return true;
        }

        var item = items[index];
        list.ScrollIntoView(index);
        if (!FocusTarget())
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null or TopLevel || origin.IsFocused)
                {
                    FocusTarget();
                }
            }, DispatcherPriority.Loaded);
        }

        return true;

        bool FocusTarget()
        {
            if (_edit?.Entry is { IsEditing: true } or { IsCommitting: true } ||
                !ReferenceEquals(GetCurrentPropertySheetRunspace(), runspace) || !ReferenceEquals(runspace.InspectorSheetItems, items) ||
                list.ContainerFromIndex(index) is not ListBoxItem row || !ReferenceEquals(row.DataContext, item) ||
                !row.Focus(NavigationMethod.Tab))
            {
                return false;
            }

            if (item is PropertyEntryViewModel entry)
            {
                list.SetCurrentValue(ListBox.SelectedItemProperty, entry);
                if (!ReferenceEquals(runspace.ActiveInspectorEntry, entry))
                {
                    MainWindowViewModel.ActivateInspectorSheetSelection(runspace);
                }
            }
            row.BringIntoView();
            return true;
        }
    }
}
