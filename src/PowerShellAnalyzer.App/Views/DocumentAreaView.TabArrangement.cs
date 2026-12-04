using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentAreaView
{
    private Border? _tabDropMarker;
    private DocumentTabDrag? _tabDrag;
    private DispatcherTimer? _tabDragScroll;

    private void ConfigureDocumentTabArrangement()
    {
        DocumentTabs.AddHandler(PointerPressedEvent, OnDocumentTabDragPressed, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnDocumentTabDragMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnDocumentTabDragReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        DocumentTabs.AddHandler(KeyDownEvent, OnDocumentTabArrangementKeyDown, RoutingStrategies.Tunnel);
        KeyboardContextMenu.Attach(DocumentTabs, CaptureDocumentTabKeyboardMenu);
        PointerCaptureLost += OnDocumentTabCaptureLost;
        DetachedFromVisualTree += (_, _) => EndDocumentTabDrag();
    }

    private TabItem? FindDocumentHeader(Control origin) =>
        origin.FindAncestorOfType<TabItem>(includeSelf: true) is { IsEffectivelyVisible: true } tab &&
        _tabViewport is { } viewport && ReferenceEquals(tab.FindAncestorOfType<ScrollViewer>(), viewport) &&
        ReferenceEquals(tab.FindAncestorOfType<TabControl>(), DocumentTabs) ? tab : null;

    private void AddDocumentArrangementActions(ContextMenu menu, TabItem tab, DocumentTabViewModel document, MainWindowViewModel owner)
    {
        var commandKey = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        Add(document.IsPinned ? "Unpin Tab" : "Pin Tab", owner.CanArrangeDocumentTabs, () => owner.TryToggleDocumentPin(document));
        Add("Move Tab Left", CanMove(-1), () => Move(-1), new KeyGesture(Key.PageUp, commandKey | KeyModifiers.Shift));
        Add("Move Tab Right", CanMove(1), () => Move(1), new KeyGesture(Key.PageDown, commandKey | KeyModifiers.Shift));
        menu.Items.Add(new Separator());

        bool CanMove(int direction) => owner.CanArrangeDocumentTabs && owner.FindDocumentTabNeighbor(document, direction) is not null;
        bool Move(int direction) => owner.FindDocumentTabNeighbor(document, direction) is { } anchor &&
            owner.TryMoveDocumentTab(document, anchor, after: direction > 0);

        void Add(string header, bool enabled, Func<bool> action, KeyGesture? gesture = null)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled, InputGesture = gesture, StaysOpenOnClick = true };
            item.Click += (_, _) =>
            {
                if (!menu.IsOpen || !ReferenceEquals(tab.ContextMenu, menu) || !ReferenceEquals(tab.DataContext, document) ||
                    !ReferenceEquals(DataContext, owner) || !owner.Documents.Contains(document))
                    return;
                menu.Close();
                if (action()) RefreshDocumentOrder(owner);
            };
            menu.Items.Add(item);
        }
    }

    private Action? CaptureDocumentTabKeyboardMenu(Control origin)
    {
        if (FindDocumentHeader(origin) is not { DataContext: DocumentTabViewModel document } tab || tab.ContextMenu?.IsOpen == true ||
            DataContext is not MainWindowViewModel { CanArrangeDocumentTabs: true } owner)
            return null;
        var version = owner.DocumentTabOrderVersion;
        return () =>
        {
            if (ReferenceEquals(DataContext, owner) && owner.CanArrangeDocumentTabs && owner.DocumentTabOrderVersion == version &&
                ReferenceEquals(FindDocumentHeader(origin), tab) && ReferenceEquals(tab.DataContext, document))
                OpenDocumentTabMenu(tab, document, owner, fromPointer: false);
        };
    }

    private void OnDocumentTabArrangementKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Source is not Control origin || FindDocumentHeader(origin) is not { DataContext: DocumentTabViewModel document } ||
            DataContext is not MainWindowViewModel { CanArrangeDocumentTabs: true } owner)
            return;
        if (e.Key is not (Key.PageUp or Key.PageDown) ||
            e.KeyModifiers != (KeyModifiers.Shift | KeyModifiers.Control) && e.KeyModifiers != (KeyModifiers.Shift | KeyModifiers.Meta))
            return;
        e.Handled = true;
        var direction = e.Key == Key.PageUp ? -1 : 1;
        if (owner.FindDocumentTabNeighbor(document, direction) is { } anchor &&
            owner.TryMoveDocumentTab(document, anchor, after: direction > 0))
            RefreshDocumentOrder(owner, focus: document);
    }

    private void RefreshDocumentOrder(MainWindowViewModel owner, DocumentTabViewModel? focus = null)
    {
        if (!ReferenceEquals(DocumentTabs.SelectedItem, owner.SelectedDocument))
            DocumentTabs.SetCurrentValue(SelectingItemsControl.SelectedItemProperty, owner.SelectedDocument);
        QueueDocumentTabReveal();
        if (focus is null) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(DataContext, owner) && ReferenceEquals(owner.SelectedDocument, focus) &&
                owner.Documents.IndexOf(focus) is >= 0 and var index)
                DocumentTabs.ContainerFromIndex(index)?.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    private void OnDocumentTabDragPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Mouse || e.KeyModifiers != KeyModifiers.None ||
            e.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
            e.Source is not Control origin || origin.FindAncestorOfType<Button>(includeSelf: true) is not null ||
            FindDocumentHeader(origin) is not { DataContext: DocumentTabViewModel document } ||
            DataContext is not MainWindowViewModel { CanArrangeDocumentTabs: true } owner || !owner.Documents.Contains(document) ||
            TopLevel.GetTopLevel(this) is not { } root || _tabViewport is not { } viewport)
            return;

        EndDocumentTabDrag(reveal: false);
        var initial = e.Pointer.Captured as Control;
        _tabDrag = new(e.Pointer, initial, root, viewport, owner, document, owner.DocumentTabOrderVersion,
            owner.SelectedDocument, e.GetPosition(viewport));
        if (initial is not null && !ReferenceEquals(initial, this)) initial.PointerCaptureLost += OnDocumentTabCaptureLost;
    }

    private void OnDocumentTabDragMoved(object? sender, PointerEventArgs e)
    {
        if (_tabDrag is not { } drag || !ReferenceEquals(e.Pointer, drag.Pointer)) return;
        if (!IsCurrentDocumentDrag(drag) || e.KeyModifiers != KeyModifiers.None ||
            !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            EndDocumentTabDrag();
            return;
        }

        drag.Position = e.GetPosition(drag.Viewport);
        if (!drag.Active)
        {
            var delta = drag.Position - drag.Origin;
            if (Math.Abs(delta.Y) > 18) { EndDocumentTabDrag(); return; }
            if (Math.Abs(delta.X) < 6) return;
            if (drag.InitialCapture is { } initial && !ReferenceEquals(initial, this))
                initial.PointerCaptureLost -= OnDocumentTabCaptureLost;
            drag.Active = true;
            drag.Pointer.Capture(this);
            if (!ReferenceEquals(drag.Pointer.Captured, this)) { EndDocumentTabDrag(); return; }
            drag.Root.AddHandler(KeyDownEvent, OnDocumentDragCancelKeyDown, RoutingStrategies.Tunnel);
            drag.ToolTipSuspension = SetValue(ToolTip.ServiceEnabledProperty, false, BindingPriority.Animation);
            foreach (var open in drag.Viewport.GetVisualDescendants().OfType<Control>().Where(ToolTip.GetIsOpen).ToArray())
                open.SetCurrentValue(ToolTip.IsOpenProperty, false);
        }
        UpdateDocumentTabDropHint();
        e.Handled = true;
    }

    private void OnDocumentTabDragReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_tabDrag is not { } drag || !ReferenceEquals(drag.Pointer, e.Pointer) || e.InitialPressMouseButton != MouseButton.Left)
            return;
        drag.Position = e.GetPosition(drag.Viewport);
        var drop = drag.Active && e.KeyModifiers == KeyModifiers.None && IsCurrentDocumentDrag(drag)
            ? FindDocumentTabDrop(drag) : null;
        e.Handled |= drag.Active;
        EndDocumentTabDrag();
        if (drop is { } target && drag.Owner.TryMoveDocumentTab(drag.Document, target.Anchor, target.After))
            RefreshDocumentOrder(drag.Owner);
    }

    private bool IsCurrentDocumentDrag(DocumentTabDrag drag) =>
        ReferenceEquals(DataContext, drag.Owner) && drag.Owner.CanArrangeDocumentTabs &&
        drag.Owner.DocumentTabOrderVersion == drag.Revision && ReferenceEquals(drag.Owner.SelectedDocument, drag.ActiveDocument) &&
        ReferenceEquals(_tabViewport, drag.Viewport) && drag.Viewport.IsEffectivelyVisible &&
        ReferenceEquals(TopLevel.GetTopLevel(this), drag.Root) &&
        ReferenceEquals(drag.Pointer.Captured, drag.Active ? this : drag.InitialCapture);

    private TabDrop? FindDocumentTabDrop(DocumentTabDrag drag)
    {
        if (!new Rect(drag.Viewport.Bounds.Size).Contains(drag.Position)) return null;
        TabDrop? trailing = null;
        for (var index = 0; index < drag.Owner.Documents.Count; index++)
        {
            if (DocumentTabs.ContainerFromIndex(index) is not TabItem { IsEffectivelyVisible: true } header ||
                header.TranslatePoint(default, drag.Viewport) is not { } point ||
                !ReferenceEquals(header.DataContext, drag.Owner.Documents[index]))
                continue;
            var bounds = new Rect(point, header.Bounds.Size);
            if (!bounds.Contains(drag.Position))
            {
                if (index == drag.Owner.Documents.Count - 1 && drag.Position.X > bounds.Right)
                    trailing = CreateDrop(index, after: true, bounds.Right);
                continue;
            }
            var after = drag.Position.X >= bounds.Center.X;
            return CreateDrop(index, after, after ? bounds.Right : bounds.Left);
        }
        return trailing;

        TabDrop? CreateDrop(int index, bool after, double edge) => drag.Owner.CanMoveDocumentTab(
            drag.Document, drag.Owner.Documents[index], after) ? new(drag.Owner.Documents[index], after, edge) : null;
    }

    private void UpdateDocumentTabDropHint()
    {
        if (_tabDrag is not { Active: true } drag || _tabDropMarker is null) return;
        if (!IsCurrentDocumentDrag(drag)) { EndDocumentTabDrag(); return; }
        var drop = FindDocumentTabDrop(drag);
        _tabDropMarker.IsVisible = drop is not null;
        if (drop is { } target)
        {
            Canvas.SetLeft(_tabDropMarker, Math.Clamp(target.Edge - 1, 0, Math.Max(0, drag.Viewport.Bounds.Width - 2)));
            Canvas.SetTop(_tabDropMarker, 1);
            _tabDropMarker.Height = Math.Max(0, drag.Viewport.Bounds.Height - 2);
        }

        var extent = Math.Max(0, drag.Viewport.Extent.Width - drag.Viewport.Viewport.Width);
        var edge = Math.Min(24, drag.Viewport.Bounds.Width / 4);
        var direction = new Rect(drag.Viewport.Bounds.Size).Contains(drag.Position)
            ? drag.Position.X < edge && drag.Viewport.Offset.X > 0 ? -1
            : drag.Position.X > drag.Viewport.Bounds.Width - edge && drag.Viewport.Offset.X < extent ? 1 : 0
            : 0;
        drag.ScrollDirection = direction;
        if (direction == 0) _tabDragScroll?.Stop();
        else
        {
            _tabDragScroll ??= new DispatcherTimer(TimeSpan.FromMilliseconds(45), DispatcherPriority.Input, OnDocumentTabEdgeScroll);
            _tabDragScroll.Start();
        }
    }

    private void OnDocumentTabEdgeScroll(object? sender, EventArgs e)
    {
        if (_tabDrag is not { Active: true, ScrollDirection: not 0 } drag || !IsCurrentDocumentDrag(drag))
        {
            EndDocumentTabDrag();
            return;
        }
        var maximum = Math.Max(0, drag.Viewport.Extent.Width - drag.Viewport.Viewport.Width);
        var next = Math.Clamp(drag.Viewport.Offset.X + 22 * drag.ScrollDirection, 0, maximum);
        if (next != drag.Viewport.Offset.X) drag.Viewport.Offset = new Vector(next, drag.Viewport.Offset.Y);
        else _tabDragScroll?.Stop();
    }

    private void OnDocumentDragCancelKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None } && _tabDrag is { Active: true })
        {
            EndDocumentTabDrag();
            e.Handled = true;
        }
    }

    private void OnDocumentTabCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_tabDrag is { } drag && ReferenceEquals(e.Pointer, drag.Pointer) &&
            ReferenceEquals(e.Source, drag.Active ? this : drag.InitialCapture))
            EndDocumentTabDrag();
    }

    private void EndDocumentTabDrag(bool reveal = true)
    {
        if (_tabDrag is not { } drag) return;
        _tabDrag = null;
        _tabDragScroll?.Stop();
        if (_tabDropMarker is not null) _tabDropMarker.IsVisible = false;
        if (drag.InitialCapture is { } initial && !ReferenceEquals(initial, this))
            initial.PointerCaptureLost -= OnDocumentTabCaptureLost;
        if (!drag.Active) return;
        drag.Root.RemoveHandler(KeyDownEvent, OnDocumentDragCancelKeyDown);
        drag.ToolTipSuspension?.Dispose();
        if (ReferenceEquals(drag.Pointer.Captured, this)) drag.Pointer.Capture(null);
        if (reveal) QueueDocumentTabReveal();
    }

    private sealed record DocumentTabDrag(IPointer Pointer, Control? InitialCapture, TopLevel Root, ScrollViewer Viewport,
        MainWindowViewModel Owner, DocumentTabViewModel Document, long Revision, DocumentTabViewModel? ActiveDocument, Point Origin)
    {
        public bool Active { get; set; }
        public Point Position { get; set; } = Origin;
        public int ScrollDirection { get; set; }
        public IDisposable? ToolTipSuspension { get; set; }
    }

    private sealed record TabDrop(DocumentTabViewModel Anchor, bool After, double Edge);
}
