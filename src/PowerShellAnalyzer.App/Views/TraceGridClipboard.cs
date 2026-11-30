using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

internal static class TraceGridClipboard
{
    internal readonly record struct Projection(object Owner, IReadOnlyList<TracepointHitViewModel> Hits, TracepointHitViewModel? Selected);

    private readonly record struct Capture(object Owner, TracepointHitViewModel Hit, TracepointValue? Value);

    internal static void Attach(DataGrid grid, bool values, Func<Projection?> getProjection)
    {
        grid.AddHandler(InputElement.KeyDownEvent, CopyOnKeyDown, RoutingStrategies.Tunnel);
        grid.AddHandler(InputElement.KeyUpEvent, OpenKeyboardMenu, RoutingStrategies.Tunnel);
        grid.AddHandler(InputElement.PointerPressedEvent, PreserveSelectionOnContextPress, RoutingStrategies.Tunnel);
        grid.AddHandler(InputElement.ContextRequestedEvent, OpenContextMenu, RoutingStrategies.Tunnel);

        void PreserveSelectionOnContextPress(object? sender, PointerPressedEventArgs e)
        {
            if (e.GetCurrentPoint(grid).Properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed &&
                FindRow(e.Source) is { } row && FindCapture(row.DataContext) is not null)
            {
                // The DataGrid picks the row on right press, before the context gesture on release.
                e.Handled = true;
            }
        }

        async void CopyOnKeyDown(object? sender, KeyEventArgs e)
        {
            var details = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            if (e.Key is not (Key.C or Key.Insert) ||
                (e.KeyModifiers & ~KeyModifiers.Shift) is not (KeyModifiers.Control or KeyModifiers.Meta) || !grid.IsKeyboardFocusWithin)
            {
                return;
            }

            e.Handled = true;
            if (FindCapture(grid.SelectedItem) is { } capture &&
                (values || ReferenceEquals(getProjection()?.Selected, capture.Hit)) &&
                TopLevel.GetTopLevel(grid)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(Format(capture, details));
            }
        }

        void OpenKeyboardMenu(object? sender, KeyEventArgs e)
        {
            if (grid.IsKeyboardFocusWithin && (e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.Shift ||
                e.Key == Key.Apps && e.KeyModifiers == KeyModifiers.None))
            {
                e.Handled = ShowMenu(FindSelectedRow(), pointer: false);
            }
        }

        void OpenContextMenu(object? sender, ContextRequestedEventArgs e)
        {
            var pointer = e.TryGetPosition(grid, out _);
            e.Handled = ShowMenu(pointer ? FindRow(e.Source) : FindSelectedRow(), pointer);
        }

        bool ShowMenu(DataGridRow? row, bool pointer)
        {
            if (grid.ContextMenu is not null || row is null || !ReferenceEquals(row.FindAncestorOfType<DataGrid>(), grid) ||
                FindCapture(row.DataContext) is not { } capture ||
                TopLevel.GetTopLevel(grid)?.Clipboard is not { } clipboard)
            {
                return false;
            }

            var menu = new ContextMenu { Placement = pointer ? PlacementMode.Pointer : PlacementMode.Bottom, PlacementTarget = row };
            if (capture.Value is not null)
            {
                AddAction("Copy Value", details: false);
                AddAction("Copy Value Details", details: true);
            }
            else
            {
                AddAction("Copy Capture Details", details: true);
            }

            grid.DataContextChanged += Retire;
            row.DataContextChanged += Retire;
            row.DetachedFromVisualTree += Retire;
            grid.PropertyChanged += CheckSource;
            menu.Closed += (_, _) =>
            {
                grid.DataContextChanged -= Retire;
                row.DataContextChanged -= Retire;
                row.DetachedFromVisualTree -= Retire;
                grid.PropertyChanged -= CheckSource;
                grid.ClearValue(Control.ContextMenuProperty);
            };
            grid.ContextMenu = menu;
            menu.Open(grid);
            return true;

            void Retire(object? sender, EventArgs args) => menu.Close();
            void CheckSource(object? sender, AvaloniaPropertyChangedEventArgs args)
            {
                if ((args.Property == DataGrid.ItemsSourceProperty || args.Property == Visual.IsVisibleProperty) && !IsCurrent())
                {
                    menu.Close();
                }
            }

            bool IsCurrent() => menu.IsOpen && ReferenceEquals(grid.ContextMenu, menu) && row.IsEffectivelyVisible &&
                FindCapture(row.DataContext) is { } current &&
                ReferenceEquals(current.Owner, capture.Owner) && ReferenceEquals(current.Hit, capture.Hit) &&
                ReferenceEquals(current.Value, capture.Value);

            void AddAction(string header, bool details)
            {
                var item = new MenuItem { Header = header };
                item.Click += async (_, _) =>
                {
                    if (IsCurrent())
                    {
                        await clipboard.SetTextAsync(Format(capture, details));
                    }
                };
                menu.Items.Add(item);
            }
        }

        static DataGridRow? FindRow(object? source) => source as DataGridRow ?? (source as Control)?.FindAncestorOfType<DataGridRow>();
        DataGridRow? FindSelectedRow() => grid.GetVisualDescendants().OfType<DataGridRow>().FirstOrDefault(candidate =>
            ReferenceEquals(candidate.DataContext, grid.SelectedItem) && candidate.IsEffectivelyVisible);

        Capture? FindCapture(object? item)
        {
            if (!grid.IsEffectivelyVisible || getProjection() is not { } projection)
            {
                return null;
            }
            if (!values && ReferenceEquals(grid.ItemsSource, projection.Hits) && item is TracepointHitViewModel hit && projection.Hits.Contains(hit))
            {
                return new(projection.Owner, hit, null);
            }
            if (values && projection.Selected is { } selected && projection.Hits.Contains(selected) &&
                ReferenceEquals(grid.ItemsSource, selected.Values) && item is TracepointValue value &&
                selected.Values.Any(candidate => ReferenceEquals(candidate, value)))
            {
                return new(projection.Owner, selected, value);
            }
            return null;
        }
    }

    private static string Format(Capture capture, bool details)
    {
        if (capture.Value is { } value)
        {
            return details ? FormatValueDetails(value) : value.DisplayValue;
        }

        var hit = capture.Hit;
        var source = hit.CanNavigate ? $"{hit.Path}:{hit.Line}" : hit.Location;
        return string.Join("\n", new[] { $"Capture {hit.Number}: {hit.Description}", hit.HitDetails, $"Source: {source}", $"Time: {hit.Time}" }
            .Concat(hit.Values.Select(FormatValueDetails)));
    }

    private static string FormatValueDetails(TracepointValue value) =>
        $"Variable: {value.Name}\nType: {value.TypeName}\nValue: {value.DisplayValue}";
}
