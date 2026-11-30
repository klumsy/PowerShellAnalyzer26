using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorToolView : UserControl
{
    public static readonly StyledProperty<double> NameColumnWidthProperty =
        AvaloniaProperty.Register<InspectorToolView, double>(nameof(NameColumnWidth), 120d);

    private static readonly Geometry UnsortedGlyph = Geometry.Parse("M0,3 L3,0 6,3 5,4 3,2 1,4 Z M0,6 L1,5 3,7 5,5 6,6 3,9 Z");
    private static readonly Geometry AscendingGlyph = Geometry.Parse("M0,6 L4.5,1.5 9,6 8,7 4.5,3.5 1,7 Z");
    private static readonly Geometry DescendingGlyph = Geometry.Parse("M0,3 L1,2 4.5,5.5 8,2 9,3 4.5,7.5 Z");

    public static IValueConverter NameSortIcon { get; } = new FuncValueConverter<InspectorNameOrder, Geometry>(order => order switch
    {
        InspectorNameOrder.Ascending => AscendingGlyph,
        InspectorNameOrder.Descending => DescendingGlyph,
        _ => UnsortedGlyph
    });

    private EditSession? _edit;

    public InspectorToolView()
    {
        InitializeComponent();
        ConfigureDetailsSizing();
        ConfigureInspectorSelection();
        InspectorPropertySheetList.AddHandler(KeyDownEvent, OnPropertySheetKeyDown, RoutingStrategies.Tunnel);
        InspectorDetailsTree.AddHandler(KeyDownEvent, OnInspectorTreeCopyKeyDown, RoutingStrategies.Tunnel);
        InspectorPropertyFilter.AddHandler(KeyDownEvent, OnInspectorFilterKeyDown, RoutingStrategies.Tunnel);
        DetachedFromVisualTree += (_, _) =>
        {
            CancelColumnResize();
            CancelDetailsResize();
            CancelActiveEdit();
        };
    }

    public double NameColumnWidth
    {
        get => GetValue(NameColumnWidthProperty);
        set => SetValue(NameColumnWidthProperty, value);
    }

    private void OnInspectorClearPropertyFilterClick(object? sender, RoutedEventArgs e)
    {
        InspectorPropertyFilter.Focus(NavigationMethod.Tab);
        InspectorPropertyFilter.Clear();
    }

    private void OnInspectorNameSortClick(object? sender, RoutedEventArgs e)
    {
        // Replacing row containers would detach the focused inline editor.
        if (_edit?.Entry is { IsEditing: true } or { IsCommitting: true } ||
            DataContext is not MainWindowViewModel { SelectedRunspace: { } runspace })
        {
            return;
        }

        if (InspectorPropertySheetList.IsKeyboardFocusWithin)
        {
            InspectorNameSortButton.Focus();
        }

        runspace.CycleInspectorNameOrder();
        if (runspace.SelectedInspectorEntry is { } selected)
        {
            InspectorPropertySheetList.ScrollIntoView(selected);
        }
    }

    private void OnInspectorShowMatchingTreeClick(object? sender, RoutedEventArgs e)
    {
        InspectorDetailsTabs.SelectedIndex = 0;
        InspectorDetailsToggle.IsChecked = true;
    }

    private void OnInspectorFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        if (e.Key == Key.Escape && !string.IsNullOrEmpty(InspectorPropertyFilter.Text))
        {
            InspectorPropertyFilter.Clear();
            e.Handled = true;
        }
        else if (e.Key == Key.Down && DataContext is MainWindowViewModel { SelectedRunspace: { } runspace } &&
            (runspace.SelectedInspectorEntry ?? runspace.InspectorEntries.FirstOrDefault()) is { } entry)
        {
            e.Handled = true;
            InspectorPropertySheetList.SelectedItem = entry;
            InspectorPropertySheetList.ScrollIntoView(entry);
            Dispatcher.UIThread.Post(() =>
            {
                if (InspectorPropertyFilter.IsFocused &&
                    DataContext is MainWindowViewModel vm && ReferenceEquals(vm.SelectedRunspace, runspace) &&
                    ReferenceEquals(InspectorPropertySheetList.SelectedItem, entry))
                {
                    (InspectorPropertySheetList.ContainerFromItem(entry) ?? InspectorPropertySheetList).Focus(NavigationMethod.Tab);
                }
            }, DispatcherPriority.Loaded);
        }
    }

    private void OnReadLiveClick(object? sender, RoutedEventArgs e)
    {
        (DataContext as MainWindowViewModel)?.ReadLiveInspectorProperties();
    }

    private async void OnReadSelectedClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel && await viewModel.ReadSelectedInspectorPropertyAsync() &&
            IsEffectivelyVisible && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null or TopLevel)
        {
            InspectorPropertySheetList.Focus(NavigationMethod.Tab);
        }
    }

    private async void OnCopyPropertyNameClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel { SelectedRunspace: { SelectedPropertyPath: not null } runspace })
        {
            await CopyPropertyTextAsync(runspace.ActiveInspectorEntry?.Name ?? runspace.SelectedPropertyName);
        }
    }

    private async void OnCopyPropertyPathClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel { SelectedRunspace.SelectedPropertyPath: { } path })
        {
            await CopyPropertyTextAsync(path);
        }
    }

    private async void OnCopyPropertyValueClick(object? sender, RoutedEventArgs e)
    {
        if (GetSelectedCapturedValue() is { } value)
        {
            await CopyPropertyTextAsync(value);
        }
    }

    private string? GetSelectedCapturedValue() =>
        DataContext is MainWindowViewModel { SelectedRunspace: { SelectedPropertyPath: not null } runspace }
            ? runspace.ActiveInspectorEntry?.DisplayValue ?? runspace.SelectedPropertyValue
            : null;

    private static bool IsCapturedCopyGesture(KeyEventArgs e) =>
        e.Key == Key.C && e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Shift) or (KeyModifiers.Meta | KeyModifiers.Shift);

    private async void OnInspectorTreeCopyKeyDown(object? sender, KeyEventArgs e)
    {
        if (IsCapturedCopyGesture(e) && GetSelectedCapturedValue() is { } value)
        {
            e.Handled = true;
            await CopyPropertyTextAsync(value);
        }
    }

    private async Task CopyPropertyTextAsync(string text)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
        }
    }

    private void OnPropertySheetGotFocus(object? sender, FocusChangedEventArgs e)
    {
        var row = e.Source as ListBoxItem ?? (e.Source as Control)?.FindAncestorOfType<ListBoxItem>();
        if (row is not null && ReferenceEquals(row.DataContext, InspectorPropertySheetList.SelectedItem) &&
            DataContext is MainWindowViewModel { SelectedRunspace: { } runspace })
        {
            // Returning from the Details tree to an already selected grid row does not change selection.
            MainWindowViewModel.UpdateSelectedPropertyFromInspectorEntry(runspace);
        }
    }

    private void OnInspectorValueCellDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control control && control.FindAncestorOfType<ListBoxItem>() is { } row && BeginEdit(row))
        {
            e.Handled = true;
        }
    }

    public void CancelActiveEdit()
    {
        if (_edit is { } edit)
        {
            _edit = null;
            edit.Entry.CancelEdit();
            if (edit.Editor is ComboBox comboBox)
            {
                comboBox.IsDropDownOpen = false;
            }
        }
    }

    private bool BeginEdit(ListBoxItem row)
    {
        if (row.DataContext is not PropertyEntryViewModel { SupportsInlineEditor: true } entry ||
            DataContext is not MainWindowViewModel { SelectedRunspace: { } runspace } ||
            runspace.CurrentInspectorRawValue is not { } target)
        {
            return false;
        }

        if (!ReferenceEquals(_edit?.Entry, entry))
        {
            CancelActiveEdit();
        }

        if (!entry.BeginEdit())
        {
            return false;
        }

        var editor = row.GetVisualDescendants().OfType<Control>().FirstOrDefault(control =>
            control.Classes.Contains(entry.IsTextEditor ? "inspector-text-editor" : "inspector-enum-editor"));
        if (editor is null)
        {
            entry.CancelEdit();
            return false;
        }

        var edit = _edit = new EditSession(runspace, target, entry, editor);
        InspectorPropertySheetList.SelectedItem = entry;
        Dispatcher.UIThread.Post(() =>
        {
            if (IsCurrent(edit) && entry.IsEditing && editor.Focus() && editor is TextBox textBox)
            {
                textBox.SelectAll();
            }
        }, DispatcherPriority.Background);
        return true;
    }

    private async void OnPropertySheetKeyDown(object? sender, KeyEventArgs e)
    {
        // Leave ordinary Copy to the inline editor; this chord copies the captured display text.
        if (IsCapturedCopyGesture(e) && GetSelectedCapturedValue() is { } capturedValue)
        {
            e.Handled = true;
            await CopyPropertyTextAsync(capturedValue);
            return;
        }

        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Enter or Key.Escape))
        {
            return;
        }

        if (_edit is { Entry.IsEditing: true } edit && edit.Editor.IsKeyboardFocusWithin)
        {
            if (edit.Editor is ComboBox { IsDropDownOpen: true })
            {
                return;
            }

            e.Handled = true;
            if (e.Key == Key.Escape)
            {
                CancelActiveEdit();
                RestoreRowFocus(edit);
            }
            else
            {
                await CommitAsync(edit, restoreFocus: true);
            }
            return;
        }

        var origin = e.Source as Control;
        var row = origin as ListBoxItem ?? origin?.FindAncestorOfType<ListBoxItem>();
        if (e.Key == Key.Enter && origin is not CheckBox && row is not null && BeginEdit(row))
        {
            e.Handled = true;
        }
    }

    private void OnInspectorEditorLostFocus(object? sender, RoutedEventArgs e) => QueueFocusCheck(sender);

    private void OnInspectorEnumClosed(object? sender, EventArgs e) => QueueFocusCheck(sender);

    private void QueueFocusCheck(object? editor)
    {
        if (_edit is not { } edit || !ReferenceEquals(editor, edit.Editor))
        {
            return;
        }

        Dispatcher.UIThread.Post(async () =>
        {
            if (ReferenceEquals(_edit, edit) && edit.Entry.IsEditing && !edit.Entry.IsCommitting &&
                !edit.Editor.IsKeyboardFocusWithin && edit.Editor is not ComboBox { IsDropDownOpen: true })
            {
                if (InspectorTargetPicker.IsKeyboardFocusWithin || InspectorTargetPicker.IsDropDownOpen)
                {
                    CancelActiveEdit();
                    return;
                }

                await CommitAsync(edit, restoreFocus: false);
            }
        }, DispatcherPriority.Background);
    }

    private bool IsCurrent(EditSession edit) =>
        ReferenceEquals(_edit, edit) && HasSameTarget(edit) &&
        edit.Runspace.InspectorEntries.Contains(edit.Entry) && edit.Editor.IsEffectivelyVisible;

    private bool HasSameTarget(EditSession edit) =>
        IsEffectivelyVisible && DataContext is MainWindowViewModel { SelectedRunspace: { } runspace } &&
        ReferenceEquals(runspace, edit.Runspace) && ReferenceEquals(runspace.CurrentInspectorRawValue, edit.Target);

    private async Task CommitAsync(EditSession edit, bool restoreFocus)
    {
        if (!IsCurrent(edit))
        {
            if (ReferenceEquals(_edit, edit))
            {
                CancelActiveEdit();
            }
            return;
        }

        if (await edit.Entry.CommitEditAsync() && ReferenceEquals(_edit, edit))
        {
            _edit = null;
            if (restoreFocus)
            {
                RestoreRowFocus(edit);
            }
        }
    }

    private void RestoreRowFocus(EditSession edit)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!HasSameTarget(edit) || _edit is not null ||
                edit.Runspace.SelectedInspectorEntry is not { } selected || selected.Name != edit.Entry.Name)
            {
                return;
            }

            if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Control focus &&
                focus is not Window && focus.IsEffectivelyVisible && !InspectorPropertySheetList.IsKeyboardFocusWithin)
            {
                return;
            }

            InspectorPropertySheetList.GetVisualDescendants().OfType<ListBoxItem>()
                .FirstOrDefault(row => ReferenceEquals(row.DataContext, selected) && row.IsEffectivelyVisible)?.Focus();
        }, DispatcherPriority.Background);
    }

    private sealed record EditSession(RunspaceTabViewModel Runspace, object Target, PropertyEntryViewModel Entry, Control Editor);
}
