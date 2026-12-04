using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorToolView
{
    private Flyout _rowValueFlyout = null!;
    private Control _rowValueContent = null!;
    private TextBox _rowValueText = null!;
    private InspectorRowAction? _rowAction;

    private void ConfigureInspectorRowActions()
    {
        _rowValueFlyout = (Flyout)Resources["InspectorRowValueFlyout"]!;
        _rowValueContent = (Control)_rowValueFlyout.Content!;
        _rowValueText = _rowValueContent.GetLogicalDescendants().OfType<TextBox>().Single();
        _rowValueContent.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None })
            {
                e.Handled = true;
                CloseInspectorValueAndRestoreFocus();
            }
        }, RoutingStrategies.Tunnel);
        _rowValueFlyout.Opened += (_, _) =>
        {
            var action = _rowAction;
            Dispatcher.UIThread.Post(() =>
            {
                if (action is not null && _rowValueFlyout.IsOpen && IsCurrentInspectorRowAction(action))
                {
                    _rowValueText.Focus(NavigationMethod.Tab);
                }
            }, DispatcherPriority.Loaded);
        };
        _rowValueFlyout.Closed += (_, _) => CloseInspectorRowActions();
        DataContextChanged += (_, _) => CloseInspectorRowActions();
        Configure(InspectorPropertySheetList);
        Configure(InspectorDetailsTree);

        void Configure(ItemsControl surface)
        {
            surface.AddHandler(ContextRequestedEvent, (sender, e) =>
            {
                if (e.Source is Control origin && e.TryGetPosition(surface, out _) &&
                    FindInspectorActionRow(surface, origin, fallbackToSelection: false) is { } row &&
                    GetInspectorActionAnchor(row) is { } anchor && e.TryGetPosition(anchor, out var point) &&
                    new Rect(anchor.Bounds.Size).Contains(point))
                {
                    e.Handled = ShowInspectorRowActions(surface, row, anchor, fromPointer: true);
                }
            }, RoutingStrategies.Bubble);
            KeyboardContextMenu.Attach(surface, origin =>
            {
                if (_rowAction is not null || HasActiveInspectorEdit ||
                    FindInspectorActionRow(surface, origin, fallbackToSelection: true) is not { } row) return null;
                var item = row.DataContext;
                var projection = surface.ItemsSource;
                return () =>
                {
                    if (ReferenceEquals(FindInspectorActionRow(surface, origin, fallbackToSelection: true), row) &&
                        ReferenceEquals(row.DataContext, item) && ReferenceEquals(surface.ItemsSource, projection) &&
                        GetInspectorActionAnchor(row) is { } anchor)
                        ShowInspectorRowActions(surface, row, anchor, fromPointer: false);
                };
            });
        }
    }

    private Control? FindInspectorActionRow(ItemsControl surface, Control origin, bool fallbackToSelection)
    {
        if (ReferenceEquals(surface, InspectorPropertySheetList))
        {
            var row = origin as ListBoxItem ?? origin.FindAncestorOfType<ListBoxItem>();
            return ReferenceEquals(row?.FindAncestorOfType<ListBox>(), surface) ? row :
                fallbackToSelection && ReferenceEquals(origin, surface) && InspectorPropertySheetList.SelectedItem is { } selection
                    ? InspectorPropertySheetList.ContainerFromItem(selection) : null;
        }

        return FindSourceTreeRow(origin) is { } treeRow && ReferenceEquals(treeRow.FindAncestorOfType<TreeView>(), surface)
            ? treeRow : fallbackToSelection && ReferenceEquals(origin, surface) && InspectorDetailsTree.SelectedItem is { } selected
                ? surface.GetVisualDescendants().OfType<TreeViewItem>().FirstOrDefault(item => ReferenceEquals(item.DataContext, selected)) : null;
    }

    private static Control? GetInspectorActionAnchor(Control row) => row is not TreeViewItem ? row :
        row.GetVisualDescendants().OfType<Control>().FirstOrDefault(control =>
            control.Name == "PART_Header" && ReferenceEquals(control.TemplatedParent, row));

    private bool ShowInspectorRowActions(ItemsControl surface, Control row, Control anchor, bool fromPointer)
    {
        var isSheet = ReferenceEquals(surface, InspectorPropertySheetList);
        if (_rowAction is not null || HasActiveInspectorEdit || anchor.ContextMenu is not null ||
            DataContext is not MainWindowViewModel owner ||
            (isSheet ? GetCurrentPropertySheetRunspace() : GetCurrentInspectorTreeRunspace()) is not
                { CurrentInspectorSnapshot: { } snapshot, InspectedTarget: { } target } runspace ||
            surface.ItemsSource is not { } projection || TopLevel.GetTopLevel(this) is not { } topLevel ||
            row.DataContext is not INotifyPropertyChanged item)
        {
            return false;
        }

        var capture = item switch
        {
            PropertyEntryViewModel entry when isSheet && runspace.InspectorEntries.Contains(entry) =>
                new InspectorRowCapture(entry.Name, entry.CapturedPath, entry.TypeName, entry.DisplayValue),
            InspectorInlineRowViewModel { Node.CapturedPath: { } path } inline when isSheet &&
                ReferenceEquals(runspace.FindInlineSheetRow(path), inline) =>
                new InspectorRowCapture(inline.Node.Name, path, inline.Node.TypeName, inline.Node.DisplayValue),
            PropertyNodeViewModel { CapturedPath: { } path, IsCollectionPage: false } node when !isSheet =>
                new InspectorRowCapture(node.Name, path, node.TypeName, node.DisplayValue),
            _ => null,
        };
        if (capture is null)
        {
            return false;
        }

        var menu = new ContextMenu { Placement = fromPointer ? PlacementMode.Pointer : PlacementMode.Bottom };
        var origin = topLevel.FocusManager?.GetFocusedElement() as Control;
        var action = new InspectorRowAction(owner, runspace, snapshot, target, projection, item, capture, surface, row, anchor, topLevel,
            origin, menu, runspace.SelectedInspectorEntry, runspace.SelectedPropertyNode, runspace.InspectorSelectionSource,
            runspace.InlineSelectionPath);
        _rowAction = action;
        if (!IsCurrentInspectorRowAction(action))
        {
            _rowAction = null;
            return false;
        }

        var view = new MenuItem { Header = "View Captured Value", StaysOpenOnClick = true };
        view.Click += (_, _) => BeginInspectorValueHandoff(action);
        menu.Items.Add(view);
        var trail = runspace.FindInspectorTreeTrail(capture.Path);
        if (isSheet ? trail.Count > 0 : ReferenceEquals(trail.LastOrDefault(), item) && runspace.CanRevealInspectorSheetTrail(trail))
        {
            var reveal = new MenuItem { Header = isSheet ? "Reveal in Details Tree" : "Reveal in Properties", StaysOpenOnClick = true };
            reveal.Click += (_, _) => BeginInspectorPathHandoff(action, toTree: isSheet);
            menu.Items.Add(reveal);
        }
        if (!isSheet && item is PropertyNodeViewModel { CanOpenTreeEditor: true } editable &&
            !runspace.IsBusy && !runspace.IsDebuggerStopped)
        {
            var edit = new MenuItem { Header = editable.TreeEditAction + "...", StaysOpenOnClick = true };
            edit.Click += async (_, _) =>
            {
                var current = menu.IsOpen && IsCurrentInspectorRowAction(action);
                menu.Close();
                if (current && IsCurrentInspectorRowCapture(action)) await OpenInspectorTreeEditorAsync(editable);
            };
            menu.Items.Add(edit);
        }
        if (isSheet && item is PropertyEntryViewModel property && snapshot is { IsPreview: false, TypeName.Length: > 0 })
        {
            if (owner.FindInspectorStoredUndo(runspace, property) is { } storedEdit)
            {
                var undo = new MenuItem { Header = "Undo Last Edit", StaysOpenOnClick = true };
                undo.Click += async (_, _) =>
                {
                    var current = menu.IsOpen && IsCurrentInspectorRowAction(action);
                    menu.Close();
                    if (!current || !IsCurrentInspectorRowCapture(action) ||
                        !await owner.UndoInspectorStoredEditAsync(runspace, property, storedEdit)) return;
                    Dispatcher.UIThread.Post(() =>
                    {
                        var focused = topLevel.FocusManager?.GetFocusedElement();
                        if (ReferenceEquals(GetCurrentPropertySheetRunspace(), runspace) &&
                            ReferenceEquals(runspace.InspectedTarget, target) && runspace.SelectedInspectorEntry is { } restored &&
                            restored.CapturedPath == property.CapturedPath &&
                            (focused is null or TopLevel || ReferenceEquals(focused, origin) || InspectorPropertySheetList.IsKeyboardFocusWithin))
                        {
                            InspectorPropertySheetList.ScrollIntoView(restored);
                            InspectorPropertySheetList.ContainerFromItem(restored)?.Focus(NavigationMethod.Tab);
                        }
                    }, DispatcherPriority.Loaded);
                };
                menu.Items.Add(undo);
            }
            var pinned = property.IsPinned;
            var pin = new MenuItem { Header = pinned ? "Unpin Property" : "Pin Property", StaysOpenOnClick = true };
            pin.Click += (_, _) => ApplyInspectorRowPin(action, property, pinned);
            menu.Items.Add(pin);
        }
        if (trail.LastOrDefault() is { HasCapturedChildren: true } or { CollectionDrillValue: not null } &&
            GetInspectorRowValue(action, drill: true) is { Value: { } member } capturedMember && runspace.CanDrillInspector(member))
        {
            var inspect = new MenuItem { Header = "Inspect as Object", StaysOpenOnClick = true };
            inspect.Click += (_, _) => BeginInspectorDrill(action, capturedMember, fromTree: !isSheet);
            menu.Items.Add(inspect);
        }
        if (GetReusableInspectorValue(action) is { } reusable)
        {
            var store = new MenuItem { Header = "Store Value in Variable...", StaysOpenOnClick = true };
            store.Click += async (_, _) => await StoreInspectorValueAsync(action, reusable);
            menu.Items.Add(store);
        }
        menu.Items.Add(new Separator());
        AddCopy("Copy Value", capture.Value);
        AddCopy("Copy Path", capture.Path);
        AddCopy("Copy Name", capture.Name);
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(anchor.ContextMenu, menu))
            {
                anchor.ClearValue(ContextMenuProperty);
            }
            if (ReferenceEquals(_rowAction, action) && !action.OpeningValue)
            {
                CloseInspectorRowActions();
            }
        };
        owner.PropertyChanged += ValidateInspectorRowAction;
        runspace.PropertyChanged += ValidateInspectorRowAction;
        item.PropertyChanged += ValidateInspectorRowAction;
        row.DataContextChanged += OnInspectorActionRowRebound;
        row.DetachedFromVisualTree += OnInspectorActionRowDetached;
        anchor.ContextMenu = menu;
        menu.Open(anchor);
        if (menu.IsOpen)
        {
            return true;
        }
        CloseInspectorRowActions();
        return false;

        void AddCopy(string header, string text)
        {
            var option = new MenuItem { Header = header, StaysOpenOnClick = true };
            option.Click += async (_, _) =>
            {
                if (menu.IsOpen && IsCurrentInspectorRowAction(action))
                {
                    var copy = CopyPropertyTextAsync(text);
                    menu.Close();
                    await copy;
                }
            };
            menu.Items.Add(option);
        }
    }

    private bool HasActiveInspectorEdit => _edit?.Entry is { IsEditing: true } or { IsCommitting: true };

    private void ApplyInspectorRowPin(InspectorRowAction action, PropertyEntryViewModel entry, bool wasPinned)
    {
        if (!action.Menu.IsOpen || !IsCurrentInspectorRowAction(action) || entry.IsPinned != wasPinned ||
            !action.Owner.SetInspectorPropertyPinned(action.Runspace, entry, !wasPinned))
        {
            return;
        }

        action.Menu.Close();
        if (!ReferenceEquals(action.SheetSelection, entry) || !ReferenceEquals(action.Runspace.SelectedInspectorEntry, entry))
        {
            return;
        }

        var projection = action.Runspace.InspectorSheetItems;
        InspectorPropertySheetList.ScrollIntoView(entry);
        Dispatcher.UIThread.Post(() =>
        {
            var focused = action.TopLevel.FocusManager?.GetFocusedElement();
            if (ReferenceEquals(GetCurrentPropertySheetRunspace(), action.Runspace) &&
                ReferenceEquals(action.Runspace.InspectorSheetItems, projection) && ReferenceEquals(action.Runspace.SelectedInspectorEntry, entry) &&
                (focused is null or TopLevel || ReferenceEquals(focused, action.Origin) || ReferenceEquals(focused, InspectorPropertySheetList)))
            {
                InspectorPropertySheetList.ContainerFromItem(entry)?.Focus(NavigationMethod.Tab);
            }
        }, DispatcherPriority.Loaded);
    }

    private bool IsCurrentInspectorRowAction(InspectorRowAction action) =>
        ReferenceEquals(_rowAction, action) && IsCurrentInspectorRowCapture(action);

    private bool IsCurrentInspectorRowCapture(InspectorRowAction action) =>
        ReferenceEquals(DataContext, action.Owner) && !HasActiveInspectorEdit &&
        ReferenceEquals(action.Owner.SelectedRunspace, action.Runspace) &&
        ReferenceEquals(action.Runspace.InspectedTarget, action.Target) && ReferenceEquals(action.Runspace.SelectedInspectorTarget, action.Target) &&
        ReferenceEquals(action.Runspace.CurrentInspectorSnapshot, action.Snapshot) && ReferenceEquals(action.Surface.ItemsSource, action.Projection) &&
        ReferenceEquals(action.Runspace.SelectedInspectorEntry, action.SheetSelection) &&
        ReferenceEquals(action.Runspace.SelectedPropertyNode, action.TreeSelection) && action.Runspace.InspectorSelectionSource == action.SelectionSource &&
        action.Runspace.InlineSelectionPath == action.InlinePath &&
        action.Anchor.IsEffectivelyVisible && ReferenceEquals(TopLevel.GetTopLevel(action.Anchor), action.TopLevel) &&
        ReferenceEquals(action.Row.DataContext, action.Item) &&
        (action.Item is not PropertyEntryViewModel entry || entry.DisplayValue == action.Capture.Value);

    private void BeginInspectorValueHandoff(InspectorRowAction action)
    {
        if (!action.Menu.IsOpen || !IsCurrentInspectorRowAction(action))
        {
            return;
        }

        action.OpeningValue = true;
        action.Menu.Close();
        Dispatcher.UIThread.Post(() =>
        {
            var focus = action.TopLevel.FocusManager?.GetFocusedElement();
            if (IsCurrentInspectorRowAction(action) &&
                (focus is null or TopLevel || ReferenceEquals(focus, action.Origin) || action.Surface.IsKeyboardFocusWithin))
            {
                _rowValueContent.DataContext = action.Capture;
                _rowValueText.CaretIndex = 0;
                _rowValueFlyout.ShowAt(action.Anchor);
                if (_rowValueFlyout.IsOpen)
                {
                    return;
                }
            }
            if (ReferenceEquals(_rowAction, action))
            {
                CloseInspectorRowActions();
            }
        }, DispatcherPriority.Background);
    }

    private void BeginInspectorPathHandoff(InspectorRowAction action, bool toTree)
    {
        if (!action.Menu.IsOpen || !IsCurrentInspectorRowAction(action)) return;
        action.Menu.Close();
        Dispatcher.UIThread.Post(() =>
        {
            var focus = action.TopLevel.FocusManager?.GetFocusedElement();
            if (IsCurrentInspectorRowCapture(action) &&
                (focus is null or TopLevel || ReferenceEquals(focus, action.Origin) || action.Surface.IsKeyboardFocusWithin))
                RevealInspectorCapturedPath(action.Owner, action.Runspace, action.Capture.Path,
                    toTree ? InspectorPathDestination.Tree : InspectorPathDestination.Sheet);
        }, DispatcherPriority.Background);
    }

    private void ValidateInspectorRowAction(object? sender, PropertyChangedEventArgs e)
    {
        if (_rowAction is { } action && !IsCurrentInspectorRowAction(action))
        {
            CloseInspectorRowActions();
        }
    }

    private void OnInspectorActionRowRebound(object? sender, EventArgs e) => CloseInspectorRowActions();
    private void OnInspectorActionRowDetached(object? sender, VisualTreeAttachmentEventArgs e) => CloseInspectorRowActions();

    private void CloseInspectorRowActions()
    {
        if (_rowAction is not { } action)
        {
            return;
        }
        _rowAction = null;
        action.Owner.PropertyChanged -= ValidateInspectorRowAction;
        action.Runspace.PropertyChanged -= ValidateInspectorRowAction;
        action.Item.PropertyChanged -= ValidateInspectorRowAction;
        action.Row.DataContextChanged -= OnInspectorActionRowRebound;
        action.Row.DetachedFromVisualTree -= OnInspectorActionRowDetached;
        action.Menu.Close();
        if (ReferenceEquals(action.Anchor.ContextMenu, action.Menu))
        {
            action.Anchor.ClearValue(ContextMenuProperty);
        }
        _rowValueFlyout.Hide();
        _rowValueContent.DataContext = null;
    }

    private void CloseInspectorValueAndRestoreFocus()
    {
        var action = _rowAction;
        var restore = action is not null && IsCurrentInspectorRowAction(action);
        CloseInspectorRowActions();
        if (restore && action?.Origin is { } origin && ReferenceEquals(action.Owner.SelectedRunspace, action.Runspace) &&
            origin.IsEffectivelyVisible && ReferenceEquals(TopLevel.GetTopLevel(origin), action.TopLevel) &&
            (action.TopLevel.FocusManager?.GetFocusedElement() is null or TopLevel || action.Row.IsKeyboardFocusWithin))
        {
            origin.Focus(NavigationMethod.Tab);
        }
    }

    private async void OnInspectorCopyFullValueClick(object? sender, RoutedEventArgs e)
    {
        if (_rowValueFlyout.IsOpen && _rowAction is { } action && IsCurrentInspectorRowAction(action))
        {
            await CopyPropertyTextAsync(action.Capture.Value);
        }
    }

    private void OnInspectorCloseFullValueClick(object? sender, RoutedEventArgs e) => CloseInspectorValueAndRestoreFocus();

    internal sealed record InspectorRowCapture(string Name, string Path, string Type, string Value);

    private sealed record InspectorRowAction(MainWindowViewModel Owner, RunspaceTabViewModel Runspace,
        ObjectInspectionSnapshot Snapshot, InspectorTargetViewModel Target, object Projection, INotifyPropertyChanged Item,
        InspectorRowCapture Capture, ItemsControl Surface, Control Row, Control Anchor, TopLevel TopLevel, Control? Origin,
        ContextMenu Menu, PropertyEntryViewModel? SheetSelection, PropertyNodeViewModel? TreeSelection,
        InspectorSelectionOrigin SelectionSource, string? InlinePath)
    {
        public bool OpeningValue { get; set; }
    }
}
