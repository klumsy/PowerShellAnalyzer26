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
    private IReadOnlyList<object>? _inspectorLayoutProjection;
    private InspectorTargetViewModel? _inspectorLayoutTarget;
    private long _inspectorLayoutPinRevision;
    private InspectorResultSource? _inspectorLayoutResultSource;

    private void OnInspectorNameContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        InspectorPropertyLayoutButton.Flyout?.ShowAt(InspectorPropertyLayoutButton);
        e.Handled = true;
    }

    private void OnInspectorPropertyLayoutOpening(object? sender, EventArgs e)
    {
        _inspectorLayoutOwner = HasActiveInspectorEdit ? null : GetCurrentPropertySheetRunspace();
        _inspectorLayoutProjection = _inspectorLayoutOwner?.InspectorSheetItems;
        _inspectorLayoutTarget = _inspectorLayoutOwner?.SelectedInspectorTarget;
        _inspectorLayoutPinRevision = _inspectorLayoutOwner?.InspectorPropertyPinRevision ?? -1;
        _inspectorMenuSnapshot = _inspectorLayoutOwner?.CurrentInspectorSnapshot;
        _inspectorMenuBaseline = _inspectorLayoutOwner?.InspectorBaseline;
        _inspectorLayoutResultSource = _inspectorLayoutOwner?.GetInspectedResultSource();
        InspectorRevealSourceMenuItem.IsEnabled = _inspectorLayoutResultSource is not null;
    }

    private void OnInspectorPropertyLayoutClosed(object? sender, EventArgs e)
    {
        _inspectorLayoutOwner = null;
        _inspectorLayoutProjection = null;
        _inspectorLayoutTarget = null;
        _inspectorLayoutPinRevision = -1;
        _inspectorMenuSnapshot = null;
        _inspectorMenuBaseline = null;
        _inspectorLayoutResultSource = null;
    }

    private void OnRevealInspectorSourceClick(object? sender, RoutedEventArgs e)
    {
        if (_inspectorLayoutOwner is not { } runspace || _inspectorLayoutResultSource is not { } origin ||
            !OwnsSource() || TopLevel.GetTopLevel(this) is not MainWindow window)
            return;

        var target = _inspectorLayoutTarget;
        InspectorPropertyLayoutButton.Flyout?.Hide();
        Dispatcher.UIThread.Post(() =>
        {
            if (InspectorPropertyLayoutButton.Flyout?.IsOpen != true && ReferenceEquals(runspace.SelectedInspectorTarget, target) && OwnsSource())
                window.FindControl<RunspaceWorkspaceView>("RunspaceWorkspace")?.RevealInspectorResultSource(runspace, origin);
        }, DispatcherPriority.Input);

        bool OwnsSource() => !HasActiveInspectorEdit && ReferenceEquals(GetCurrentPropertySheetRunspace(), runspace) &&
            ReferenceEquals(runspace.GetInspectedResultSource(), origin);
    }

    private void OnInspectorFlatLayoutClick(object? sender, RoutedEventArgs e) => SetInspectorLayout(false);

    private void OnInspectorCategorizedLayoutClick(object? sender, RoutedEventArgs e) => SetInspectorLayout(true);

    private void OnInspectorExpandCategoriesClick(object? sender, RoutedEventArgs e) => SetAllCategoriesExpanded(true);

    private void OnInspectorCollapseCategoriesClick(object? sender, RoutedEventArgs e) => SetAllCategoriesExpanded(false);

    private void OnClearInspectorPropertyPinsClick(object? sender, RoutedEventArgs e)
    {
        if (_inspectorLayoutOwner is { } owner && ReferenceEquals(GetCurrentPropertySheetRunspace(), owner) &&
            ReferenceEquals(owner.InspectorSheetItems, _inspectorLayoutProjection) &&
            ReferenceEquals(owner.SelectedInspectorTarget, _inspectorLayoutTarget) &&
            owner.InspectorPropertyPinRevision == _inspectorLayoutPinRevision && !HasActiveInspectorEdit &&
            DataContext is MainWindowViewModel viewModel)
        {
            viewModel.ClearInspectorPropertyPins(owner);
        }
    }

    private void SetAllCategoriesExpanded(bool expanded)
    {
        if (_inspectorLayoutOwner is { } owner && ReferenceEquals(GetCurrentPropertySheetRunspace(), owner) &&
            ReferenceEquals(owner.InspectorSheetItems, _inspectorLayoutProjection) &&
            ReferenceEquals(owner.SelectedInspectorTarget, _inspectorLayoutTarget) && !HasActiveInspectorEdit &&
            DataContext is MainWindowViewModel viewModel)
        {
            viewModel.SetInspectorCategoriesExpanded(owner, expanded);
        }
    }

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
            SetInspectorCategoryExpanded(header, !header.IsExpanded);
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
        if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Enter or Key.Space or Key.Left or Key.Right)
        {
            e.Handled = true;
            var expanded = e.Key switch { Key.Left => false, Key.Right => true, _ => !header.IsExpanded };
            SetInspectorCategoryExpanded(header, expanded, restoreFocus: true);
        }
        else if (IsCapturedCopyGesture(e))
        {
            // A category is not a captured value and cannot retarget Copy or Read Selected.
            e.Handled = true;
        }
        return true;
    }

    private void SetInspectorCategoryExpanded(InspectorCategoryHeader header, bool expanded, bool restoreFocus = false)
    {
        if (!header.CanToggle || expanded == header.IsExpanded || GetCurrentPropertySheetRunspace() is not { } owner ||
            DataContext is not MainWindowViewModel viewModel ||
            _edit?.Entry is { IsEditing: true } or { IsCommitting: true })
        {
            return;
        }
        var focus = TopLevel.GetTopLevel(this)?.FocusManager;
        var origin = focus?.GetFocusedElement();
        var oldItems = owner.InspectorSheetItems;
        viewModel.SetInspectorCategoryExpanded(owner, header, expanded);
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
