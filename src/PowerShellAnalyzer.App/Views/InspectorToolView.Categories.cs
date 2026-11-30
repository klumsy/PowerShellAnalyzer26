using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorToolView
{
    private RunspaceTabViewModel? _inspectorLayoutOwner;

    private void OnInspectorNameContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        InspectorPropertyLayoutButton.Flyout?.ShowAt(InspectorPropertyLayoutButton);
        e.Handled = true;
    }

    private void OnInspectorPropertyLayoutOpening(object? sender, EventArgs e)
    {
        _inspectorLayoutOwner = GetCurrentPropertySheetRunspace();
        if (_edit?.Entry is { IsEditing: true } or { IsCommitting: true })
        {
            _inspectorLayoutOwner = null;
        }
    }

    private void OnInspectorPropertyLayoutClosed(object? sender, EventArgs e) => _inspectorLayoutOwner = null;

    private void OnInspectorFlatLayoutClick(object? sender, RoutedEventArgs e) => SetInspectorLayout(false);

    private void OnInspectorCategorizedLayoutClick(object? sender, RoutedEventArgs e) => SetInspectorLayout(true);

    private void SetInspectorLayout(bool categorized)
    {
        if (_inspectorLayoutOwner is not { } owner || !ReferenceEquals(GetCurrentPropertySheetRunspace(), owner) ||
            _edit?.Entry is { IsEditing: true } or { IsCommitting: true })
        {
            return;
        }
        owner.IsInspectorCategorized = categorized;
        if (owner.SelectedInspectorEntry is { } entry)
        {
            InspectorPropertySheetList.ScrollIntoView(entry);
        }
    }

    private void OnInspectorCategoryClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: InspectorCategoryHeader header })
        {
            ToggleInspectorCategory(header);
        }
    }

    private bool HandleInspectorCategoryKey(KeyEventArgs e)
    {
        var row = e.Source as ListBoxItem ?? (e.Source as Control)?.FindAncestorOfType<ListBoxItem>();
        var header = row?.DataContext as InspectorCategoryHeader ??
            (ReferenceEquals(e.Source, InspectorPropertySheetList) ? InspectorPropertySheetList.SelectedItem as InspectorCategoryHeader : null);
        if (header is null)
        {
            return false;
        }
        if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Enter or Key.Space)
        {
            e.Handled = true;
            ToggleInspectorCategory(header, restoreFocus: true);
        }
        else if (IsCapturedCopyGesture(e))
        {
            // A category is not a captured value and cannot retarget Copy or Read Selected.
            e.Handled = true;
        }
        return true;
    }

    private void ToggleInspectorCategory(InspectorCategoryHeader header, bool restoreFocus = false)
    {
        if (!header.CanToggle || GetCurrentPropertySheetRunspace() is not { } owner ||
            DataContext is not MainWindowViewModel viewModel ||
            _edit?.Entry is { IsEditing: true } or { IsCommitting: true })
        {
            return;
        }
        var focus = TopLevel.GetTopLevel(this)?.FocusManager;
        var origin = focus?.GetFocusedElement();
        var oldItems = owner.InspectorSheetItems;
        viewModel.ToggleInspectorCategory(owner, header);
        var items = owner.InspectorSheetItems;
        if (ReferenceEquals(oldItems, items) || !restoreFocus ||
            items.OfType<InspectorCategoryHeader>().FirstOrDefault(item => item.Name == header.Name) is not { } replacement)
        {
            return;
        }

        InspectorPropertySheetList.ScrollIntoView(replacement);
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(GetCurrentPropertySheetRunspace(), owner) || !ReferenceEquals(owner.InspectorSheetItems, items) ||
                focus?.GetFocusedElement() is { } current && !ReferenceEquals(current, origin) && current is not TopLevel)
            {
                return;
            }
            InspectorPropertySheetList.ContainerFromItem(replacement)?.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }
}
