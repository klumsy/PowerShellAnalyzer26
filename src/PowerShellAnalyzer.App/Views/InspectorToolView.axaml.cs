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
    private EditSession? _validationRefocus;

    public InspectorToolView()
    {
        InitializeComponent();
        ConfigureDetailsSizing();
        ConfigureInspectorSelection();
        ConfigureInspectorRowActions();
        InspectorPropertySheetList.AddHandler(KeyDownEvent, OnPropertySheetKeyDown, RoutingStrategies.Tunnel);
        InspectorDetailsTree.AddHandler(KeyDownEvent, OnInspectorTreeCopyKeyDown, RoutingStrategies.Tunnel);
        InspectorPropertyFilter.AddHandler(KeyDownEvent, OnInspectorFilterKeyDown, RoutingStrategies.Tunnel);
        DetachedFromVisualTree += (_, _) =>
        {
            CancelInspectorTreeReveal();
            CancelColumnResize();
            CancelDetailsResize();
            CancelActiveEdit();
            CloseInspectorRowActions();
            _retireInspectorCollection?.Invoke();
        };
    }

    public double NameColumnWidth
    {
        get => GetValue(NameColumnWidthProperty);
        set => SetValue(NameColumnWidthProperty, value);
    }

    internal bool TryHandleFilterShortcut()
    {
        if (!IsKeyboardFocusWithin || !InspectorPropertyFilter.IsEffectivelyVisible)
        {
            return false;
        }

        // Moving focus now would commit an unfinished property value on blur.
        if (_edit is { Entry.IsEditing: true, Editor.IsKeyboardFocusWithin: true })
        {
            return true;
        }

        if (!InspectorPropertyFilter.Focus(NavigationMethod.Tab))
        {
            return false;
        }

        InspectorPropertyFilter.SelectAll();
        return true;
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

    private void OnInspectorFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        if (e.Key == Key.Escape && !string.IsNullOrEmpty(InspectorPropertyFilter.Text))
        {
            InspectorPropertyFilter.Focus(NavigationMethod.Tab);
            InspectorPropertyFilter.Clear();
            e.Handled = true;
        }
        else if (e.Key == Key.Down && GetCurrentPropertySheetRunspace() is { } runspace &&
            (runspace.SelectedInspectorEntry ?? runspace.InspectorEntries.FirstOrDefault()) is { } entry)
        {
            e.Handled = true;
            InspectorPropertySheetList.SetCurrentValue(ListBox.SelectedItemProperty, entry);
            MainWindowViewModel.ActivateInspectorSheetSelection(runspace);
            InspectorPropertySheetList.ScrollIntoView(entry);
            Dispatcher.UIThread.Post(() =>
            {
                if (InspectorPropertyFilter.IsFocused &&
                    ReferenceEquals(GetCurrentPropertySheetRunspace(), runspace) && ReferenceEquals(runspace.ActiveInspectorEntry, entry) &&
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
        if (DataContext is MainWindowViewModel viewModel && GetCurrentPropertySheetRunspace() is
                { InspectedTarget: { } target, ActiveInspectorEntry.CapturedPath: { } path } runspace &&
            await viewModel.ReadSelectedInspectorPropertyAsync() && IsEffectivelyVisible &&
            ReferenceEquals(GetCurrentPropertySheetRunspace(), runspace) && ReferenceEquals(runspace.InspectedTarget, target) &&
            runspace.ActiveInspectorEntry?.CapturedPath == path &&
            TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null or TopLevel)
        {
            InspectorPropertySheetList.Focus(NavigationMethod.Tab);
        }
    }

    private async void OnCopyPropertyNameClick(object? sender, RoutedEventArgs e)
    {
        if (GetSelectedCapturedName() is { } name)
        {
            await CopyPropertyTextAsync(name);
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

    private string? GetSelectedCapturedName() =>
        DataContext is MainWindowViewModel { SelectedRunspace: { SelectedPropertyPath: not null } runspace }
            ? runspace.ActiveInspectorEntry?.Name ?? runspace.SelectedPropertyName
            : null;

    private string? GetSelectedCapturedValue() =>
        DataContext is MainWindowViewModel { SelectedRunspace: { SelectedPropertyPath: not null } runspace }
            ? runspace.ActiveInspectorEntry?.DisplayValue ?? runspace.SelectedPropertyValue
            : null;

    private static bool IsCapturedCopyGesture(KeyEventArgs e) =>
        e.Key is Key.N or Key.C &&
        e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Shift) or (KeyModifiers.Meta | KeyModifiers.Shift);

    private string? GetCapturedCopyText(KeyEventArgs e) => !IsCapturedCopyGesture(e) ? null
        : e.Key == Key.N ? GetSelectedCapturedName() : GetSelectedCapturedValue();

    private async void OnInspectorTreeCopyKeyDown(object? sender, KeyEventArgs e)
    {
        if (GetCurrentInspectorTreeRunspace() is not null && GetCapturedCopyText(e) is { } text)
        {
            e.Handled = true;
            await CopyPropertyTextAsync(text);
        }
    }

    private async Task CopyPropertyTextAsync(string text)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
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
        _validationRefocus = null;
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
            GetCurrentPropertySheetRunspace() is not { CurrentInspectorRawValue: { } target } runspace ||
            !runspace.InspectorEntries.Contains(entry))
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

        var editor = FindValueEditor(row, entry);
        if (editor is null)
        {
            entry.CancelEdit();
            return false;
        }

        var edit = _edit = new EditSession(runspace, target, entry, editor);
        InspectorPropertySheetList.SetCurrentValue(ListBox.SelectedItemProperty, entry);
        MainWindowViewModel.ActivateInspectorSheetSelection(runspace);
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
        if (HandlePropertySheetPaging(e) || HandleInspectorCategoryKey(e) || await HandleInlineInspectorKeyAsync(e))
        {
            return;
        }

        // Leave ordinary Copy to the inline editor; these chords use the capture, not its draft.
        if (GetCurrentPropertySheetRunspace() is not null && GetCapturedCopyText(e) is { } text)
        {
            e.Handled = true;
            await CopyPropertyTextAsync(text);
            return;
        }

        if (e.Key == Key.Enter && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta &&
            e.Source is ListBoxItem { DataContext: PropertyEntryViewModel { CanEditCollection: true } or
                InspectorInlineRowViewModel { Node.CanEditNestedCollection: true } } collectionRow)
        {
            e.Handled = true;
            await ShowInspectorCollectionEditorAsync(collectionRow.DataContext!);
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
        else if (e.Key == Key.Enter && origin is ListBoxItem { DataContext: PropertyEntryViewModel entry } &&
            BrowseInspectorItems(entry))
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
                if (ReferenceEquals(_validationRefocus, edit) && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null or TopLevel)
                {
                    // Layout can temporarily lose focus while the validation row resizes the sheet.
                    return;
                }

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
        edit.Runspace.InspectorEntries.Contains(edit.Entry) && edit.Editor.IsEffectivelyVisible &&
        ReferenceEquals(edit.Editor.FindAncestorOfType<ListBoxItem>()?.DataContext, edit.Entry);

    private static Control? FindValueEditor(ListBoxItem row, PropertyEntryViewModel entry) =>
        row.GetVisualDescendants().OfType<Control>().FirstOrDefault(control =>
            control.Classes.Contains(entry.IsTextEditor ? "inspector-text-editor" : "inspector-enum-editor"));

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

        var retainFocus = restoreFocus && edit.Editor.IsKeyboardFocusWithin;
        if (retainFocus)
        {
            _validationRefocus = edit;
        }

        if (await edit.Entry.CommitEditAsync() && ReferenceEquals(_edit, edit))
        {
            _edit = null;
            if (restoreFocus)
            {
                RestoreRowFocus(edit);
            }
        }

        if (retainFocus && ReferenceEquals(_validationRefocus, edit))
        {
            if (ReferenceEquals(_edit, edit) && edit.Entry is { IsEditing: true, HasError: true })
            {
                Dispatcher.UIThread.Post(() => RestoreInvalidDraftFocus(edit, reveal: true), DispatcherPriority.Background);
            }
            else
            {
                _validationRefocus = null;
            }
        }
    }

    private void RestoreInvalidDraftFocus(EditSession edit, bool reveal)
    {
        if (!ReferenceEquals(_validationRefocus, edit))
        {
            return;
        }

        if (ReferenceEquals(_edit, edit) && HasSameTarget(edit) && edit.Entry is { IsEditing: true, HasError: true } &&
            ReferenceEquals(InspectorPropertySheetList.SelectedItem, edit.Entry) &&
            TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null or TopLevel)
        {
            // Growing validation chrome may recycle the focused visual. The draft belongs
            // to the selected entry, so restore it in the current container, not the old one.
            if (InspectorPropertySheetList.ContainerFromItem(edit.Entry) is ListBoxItem row &&
                ReferenceEquals(row.DataContext, edit.Entry) && FindValueEditor(row, edit.Entry) is { IsEffectivelyVisible: true } editor)
            {
                edit.Editor = editor;
                editor.Focus();
            }
            else if (reveal)
            {
                InspectorPropertySheetList.ScrollIntoView(edit.Entry);
                Dispatcher.UIThread.Post(() => RestoreInvalidDraftFocus(edit, reveal: false), DispatcherPriority.Background);
                return;
            }
        }
        _validationRefocus = null;
    }

    private void RestoreRowFocus(EditSession edit)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!HasSameTarget(edit) || _edit is not null ||
                edit.Runspace.ActiveInspectorEntry is not { } selected || selected.CapturedPath != edit.Entry.CapturedPath)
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

    private sealed class EditSession(RunspaceTabViewModel runspace, object target, PropertyEntryViewModel entry, Control editor)
    {
        public RunspaceTabViewModel Runspace { get; } = runspace;
        public object Target { get; } = target;
        public PropertyEntryViewModel Entry { get; } = entry;
        public Control Editor { get; set; } = editor;
    }
}
