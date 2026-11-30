using System;
using System.ComponentModel;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Avalonia.Controls.Primitives
{
    public class TreeDataGridColumnHeader : Button
    {
        public static readonly DirectProperty<TreeDataGridColumnHeader, bool> CanUserResizeProperty =
            AvaloniaProperty.RegisterDirect<TreeDataGridColumnHeader, bool>(
                nameof(CanUserResize),
                x => x.CanUserResize);

        public static readonly DirectProperty<TreeDataGridColumnHeader, object?> HeaderProperty =
            AvaloniaProperty.RegisterDirect<TreeDataGridColumnHeader, object?>(
                nameof(Header),
                o => o.Header);

        public static readonly DirectProperty<TreeDataGridColumnHeader, ListSortDirection?> SortDirectionProperty =
            AvaloniaProperty.RegisterDirect<TreeDataGridColumnHeader, ListSortDirection?>(
                nameof(SortDirection),
                o => o.SortDirection);

        private bool _canUserResize;
        private IColumns? _columns;
        private object? _header;
        private IColumn? _model;
        private ListSortDirection? _sortDirection;
        private TreeDataGrid? _owner;
        private Control? _resizer;
        private ResizeGesture? _resize;
        private bool _previousResizerClick;

        public TreeDataGridColumnHeader()
        {
            // Native press hit testing can return the header's background while hover hits the grip.
            AddHandler(PointerPressedEvent, OnResizerPressed, RoutingStrategies.Tunnel);
        }

        public bool CanUserResize
        {
            get => _canUserResize;
            private set => SetAndRaise(CanUserResizeProperty, ref _canUserResize, value);
        }

        public int ColumnIndex { get; private set; }

        // Only valid while a routed Click is being raised by Button's pointer release.
        public KeyModifiers? PointerClickModifiers { get; private set; }

        public object? Header
        {
            get => _header;
            private set => SetAndRaise(HeaderProperty, ref _header, value);
        }

        public ListSortDirection? SortDirection
        {
            get => _sortDirection;
            private set => SetAndRaise(SortDirectionProperty, ref _sortDirection, value);
        }

        public void Realize(IColumns columns, int columnIndex)
        {
            if (_model is object)
                throw new InvalidOperationException("Column header is already realized.");

            _columns = columns;
            _model = columns[columnIndex];
            ColumnIndex = columnIndex;
            UpdatePropertiesFromModel();

            if (_model is INotifyPropertyChanged newInpc)
                newInpc.PropertyChanged += OnModelPropertyChanged;
        }

        public void UpdateColumnIndex(int columnIndex)
        {
            ColumnIndex = columnIndex;
        }

        public void Unrealize()
        {
            EndResize();
            _previousResizerClick = false;
            if (_model is INotifyPropertyChanged oldInpc)
                oldInpc.PropertyChanged -= OnModelPropertyChanged;

            _columns = null;
            _model = null;
            ColumnIndex = -1;
            UpdatePropertiesFromModel();
        }

        protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
        {
            EndResize();
            _previousResizerClick = false;
            if (_resizer is not null)
            {
                _resizer.RemoveHandler(PointerMovedEvent, OnResizerMoved);
                _resizer.RemoveHandler(PointerReleasedEvent, OnResizerReleased);
                _resizer.PointerCaptureLost -= OnResizerCaptureLost;
            }
            base.OnApplyTemplate(e);

            _resizer = e.NameScope.Find<Control>("PART_Resizer");

            if (_resizer is not null)
            {
                _resizer.AddHandler(PointerMovedEvent, OnResizerMoved, RoutingStrategies.Tunnel);
                _resizer.AddHandler(PointerReleasedEvent, OnResizerReleased, RoutingStrategies.Tunnel);
                _resizer.PointerCaptureLost += OnResizerCaptureLost;
            }
        }

        private void OnResizerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (_resizer is not { IsEffectivelyVisible: true } grip || _resize is not null || !CanUserResize ||
                _model is not { ActualWidth: var width } || !double.IsFinite(width) ||
                TopLevel.GetTopLevel(this) is not { } root ||
                e.GetCurrentPoint(grip) is not { Properties.PointerUpdateKind: PointerUpdateKind.LeftButtonPressed } press ||
                !new Rect(grip.Bounds.Size).Contains(press.Position))
            {
                return;
            }

            e.Handled = true;
            e.PreventGestureRecognition();
            e.Pointer.Capture(grip);
            if (e.Pointer.Captured == grip)
            {
                // The grip moves with the width it changes; measure from the stationary root.
                _resize = new ResizeGesture(e.Pointer, root, e.GetPosition(root).X, width,
                    _previousResizerClick && e.ClickCount > 1 && e.ClickCount % 2 == 0);
            }
            _previousResizerClick = false;
        }

        private void OnResizerMoved(object? sender, PointerEventArgs e)
        {
            if (_resize?.Pointer == e.Pointer)
            {
                e.Handled = true;
                ApplyResize(e);
            }
        }

        private void OnResizerReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (_resize is not { } resize || resize.Pointer != e.Pointer || e.InitialPressMouseButton != MouseButton.Left)
                return;

            e.Handled = true;
            ApplyResize(e);
            if (!ReferenceEquals(_resize, resize))
                return;

            EndResize();
            if (!resize.HasMoved && CanUserResize)
            {
                if (resize.AutoFit)
                    _columns?.SetColumnWidth(ColumnIndex, GridLength.Auto);
                else
                    _previousResizerClick = true;
            }
        }

        private void OnResizerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
        {
            if (_resize?.Pointer == e.Pointer)
                EndResize();
        }

        private void ApplyResize(PointerEventArgs e)
        {
            if (_resize is not { } resize || _columns is null || !CanUserResize)
                return;

            var delta = e.GetPosition(resize.Root).X - resize.StartX;
            if (!double.IsFinite(delta) || (!resize.HasMoved && Math.Abs(delta) < 2))
                return;

            resize.HasMoved = true;
            var width = Math.Max(0, resize.StartWidth + delta);
            if (_model is IUpdateColumnLayout layout && layout.MinActualWidth <= layout.MaxActualWidth)
                width = Math.Clamp(width, layout.MinActualWidth, layout.MaxActualWidth);
            _columns.SetColumnWidth(ColumnIndex, new GridLength(width));
        }

        private void EndResize()
        {
            var resize = _resize;
            _resize = null;
            if (resize is not null && resize.Pointer.Captured == _resizer)
                resize.Pointer.Capture(null);
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            PointerClickModifiers = e.InitialPressMouseButton == MouseButton.Left ? e.KeyModifiers : null;
            try
            {
                base.OnPointerReleased(e);
            }
            finally
            {
                PointerClickModifiers = null;
            }
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var result = base.MeasureOverride(availableSize);

            // HACKFIX for #83. Seems that cells are getting truncated at times due to DPI scaling.
            // New text stack in Avalonia 11.0 should fix this but until then a hack to add a pixel
            // to cell size seems to fix it.
            result = result.Inflate(new Thickness(1, 0));

            return result;
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            if (change.Property == CanUserResizeProperty)
            {
                PseudoClasses.Set(":resizable", change.GetNewValue<bool>());
            }
            else if (change.Property == DataContextProperty)
            {
                var oldModel = change.GetOldValue<object?>() as IColumn;
                var newModel = change.GetNewValue<object?>() as IColumn;

                if (oldModel is INotifyPropertyChanged oldInpc)
                    oldInpc.PropertyChanged -= OnModelPropertyChanged;
                if (newModel is INotifyPropertyChanged newInpc)
                    newInpc.PropertyChanged += OnModelPropertyChanged;

                UpdatePropertiesFromModel();
            }
            else if (change.Property == ParentProperty)
            {
                if (_owner is not null)
                    _owner.PropertyChanged -= OnOwnerPropertyChanged;
                _owner = change.GetNewValue<StyledElement>()?.TemplatedParent as TreeDataGrid;
                if (_owner is not null)
                    _owner.PropertyChanged += OnOwnerPropertyChanged;
                UpdatePropertiesFromModel();
            }

            base.OnPropertyChanged(change);
        }

        private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(IColumn.CanUserResize) ||
                e.PropertyName == nameof(IColumn.Header) ||
                e.PropertyName == nameof(IColumn.SortDirection))
                UpdatePropertiesFromModel();
        }

        private void OnOwnerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (_owner is null)
                return;
            if (e.Property == TreeDataGrid.CanUserResizeColumnsProperty)
                CanUserResize = _model?.CanUserResize ?? _owner.CanUserResizeColumns;
        }

        private void UpdatePropertiesFromModel()
        {
            CanUserResize = _model?.CanUserResize ?? _owner?.CanUserResizeColumns ?? false;
            Header = _model?.Header;
            SortDirection = _model?.SortDirection;
        }

        private sealed record ResizeGesture(IPointer Pointer, TopLevel Root, double StartX, double StartWidth, bool AutoFit)
        {
            public bool HasMoved { get; set; }
        }
    }
}
