using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorToolView
{
    private void OnInspectorInlineExpansionClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { IsEffectivelyVisible: true, DataContext: { } item } &&
            GetCurrentPropertySheetRunspace() is { } runspace && !HasActiveInspectorEdit && TryGetInlineBranch(item, out var expanded))
        {
            SetInlineBranch(runspace, item, !expanded);
        }
    }

    private async void OnInspectorInlineLoadMoreClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { IsEffectivelyVisible: true, DataContext: InspectorInlineRowViewModel row } &&
            GetCurrentPropertySheetRunspace() is { } runspace && !HasActiveInspectorEdit)
        {
            await LoadInlinePageAsync(runspace, row);
        }
    }

    private async Task<bool> HandleInlineInspectorKeyAsync(KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Right or Key.Left or Key.Enter) ||
            e.Source is not ListBoxItem { DataContext: { } item } origin || !ReferenceEquals(origin.Parent, InspectorPropertySheetList) ||
            GetCurrentPropertySheetRunspace() is not { } runspace || HasActiveInspectorEdit || !runspace.InspectorSheetItems.Contains(item))
        {
            return false;
        }

        if (e.Key == Key.Enter && item is InspectorInlineRowViewModel { Node.IsCollectionPage: true } page)
        {
            e.Handled = true;
            await LoadInlinePageAsync(runspace, page);
            return true;
        }

        if (e.Key == Key.Enter && item is InspectorInlineRowViewModel { Node.CanEditNestedNote: true } nested)
        {
            e.Handled = true;
            await ShowNestedInspectorEditorAsync(runspace, nested);
            return true;
        }

        if (e.Key == Key.Enter) return false;
        if (TryGetInlineBranch(item, out var expanded))
        {
            var canToggle = item is PropertyEntryViewModel { CanToggleInlineExpansion: true } or
                InspectorInlineRowViewModel { CanToggleExpansion: true };
            if (canToggle && expanded != (e.Key == Key.Right))
            {
                e.Handled = true;
                SetInlineBranch(runspace, item, !expanded);
                return true;
            }
            if (expanded && e.Key == Key.Right && runspace.InspectorSheetItems.OfType<InspectorInlineRowViewModel>()
                .FirstOrDefault(row => row.ParentPath == SheetPath(item)) is { } child)
            {
                e.Handled = true;
                SelectInlineSheetRow(runspace, child);
                return true;
            }
        }

        if (e.Key == Key.Left && item is InspectorInlineRowViewModel { IsRootCollectionHeader: false } inline &&
            FindInlineSheetItem(runspace, inline.ParentPath) is { } parent)
        {
            e.Handled = true;
            SelectInlineSheetRow(runspace, parent);
            return true;
        }
        return false;
    }

    private void SetInlineBranch(RunspaceTabViewModel runspace, object item, bool expanded)
    {
        if (SheetPath(item) is { } path && runspace.SetInlineInspectorExpanded(item, expanded) &&
            FindInlineSheetItem(runspace, path) is { } replacement)
        {
            SelectInlineSheetRow(runspace, replacement);
        }
    }

    private async Task LoadInlinePageAsync(RunspaceTabViewModel runspace, InspectorInlineRowViewModel row)
    {
        if (DataContext is not MainWindowViewModel owner || !runspace.InspectorSheetItems.Contains(row)) return;
        var restoreFocus = InspectorPropertySheetList.IsKeyboardFocusWithin;
        if (await owner.LoadInspectorCollectionPageAsync(runspace, row.Node) && restoreFocus &&
            ReferenceEquals(GetCurrentPropertySheetRunspace(), runspace) &&
            (InspectorPropertySheetList.IsKeyboardFocusWithin || TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null or TopLevel) &&
            (runspace.InspectorSheetItems.OfType<InspectorInlineRowViewModel>().FirstOrDefault(item => ReferenceEquals(item.Node, row.Node)) ??
                FindInlineSheetItem(runspace, row.ParentPath)) is { } replacement)
        {
            SelectInlineSheetRow(runspace, replacement);
        }
    }

    private void SelectInlineSheetRow(RunspaceTabViewModel runspace, object item)
    {
        var list = InspectorPropertySheetList;
        var focus = TopLevel.GetTopLevel(this)?.FocusManager;
        var origin = focus?.GetFocusedElement();
        list.SetCurrentValue(SelectingItemsControl.SelectedItemProperty, item);
        list.ScrollIntoView(item);
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(GetCurrentPropertySheetRunspace(), runspace) && ReferenceEquals(list.SelectedItem, item) &&
                (list.IsKeyboardFocusWithin || focus?.GetFocusedElement() is null or TopLevel || ReferenceEquals(focus.GetFocusedElement(), origin)))
            {
                list.ContainerFromItem(item)?.Focus(NavigationMethod.Directional);
            }
        }, DispatcherPriority.Loaded);
    }

    private static object? FindInlineSheetItem(RunspaceTabViewModel runspace, string path) =>
        (object?)runspace.FindInlineSheetRow(path) ?? runspace.InspectorEntries.FirstOrDefault(entry => entry.CapturedPath == path);

    private static string? SheetPath(object item) => item switch
    {
        PropertyEntryViewModel entry => entry.CapturedPath,
        InspectorInlineRowViewModel row => row.Node.CapturedPath,
        _ => null
    };

    private static bool TryGetInlineBranch(object item, out bool expanded)
    {
        switch (item)
        {
            case PropertyEntryViewModel { CanExpandInline: true } entry:
                expanded = entry.IsExpandedInline;
                return true;
            case InspectorInlineRowViewModel { CanExpand: true } row:
                expanded = row.IsExpanded;
                return true;
            default:
                expanded = false;
                return false;
        }
    }
}
