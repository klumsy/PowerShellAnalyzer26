using System.Collections.Specialized;
using System.Management.Automation.Language;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private ProviderRowTarget? _providerRightPress;
    private ContextMenu? _providerRowMenu;
    private CancellationTokenSource? _providerValueRequest;

    private void ConfigureProviderRowActions(Control grid)
    {
        grid.AddHandler(PointerPressedEvent, OnProviderRowPointerPressed, RoutingStrategies.Tunnel);
        grid.AddHandler(PointerReleasedEvent, OnProviderRowPointerReleased, RoutingStrategies.Tunnel);
        grid.AddHandler(KeyDownEvent, OnProviderRowActionKeyDown, RoutingStrategies.Tunnel);
        KeyboardContextMenu.Attach(grid, origin =>
        {
            if (_providerRowMenu?.IsOpen == true ||
                FindProviderRowTarget(grid, origin, fromKeyboard: true) is not { } target || !IsCurrentProviderRow(target))
                return null;
            return () =>
            {
                if (IsCurrentProviderRow(target) && FindProviderRowTarget(grid, origin, fromKeyboard: true) == target)
                    OpenProviderRowMenu(target, fromPointer: false);
            };
        });
    }

    private void OnProviderRowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control grid && e.GetCurrentPoint(grid).Properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed)
        {
            _providerRightPress = FindProviderRowTarget(grid, e.Source as Control, fromKeyboard: false);
            // The tree normally selects on right press; neither grid should select for a copy gesture.
            e.Handled = _providerRightPress is not null;
        }
    }

    private void OnProviderRowPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is not Control grid || e.InitialPressMouseButton != MouseButton.Right)
        {
            return;
        }

        var pressed = _providerRightPress;
        _providerRightPress = null;
        var released = FindProviderRowTarget(grid, e.Source as Control, fromKeyboard: false);
        e.Handled = pressed is not null || released is not null;
        if (released is not null && released == pressed)
        {
            OpenProviderRowMenu(released, fromPointer: true);
        }
    }

    private async void OnProviderRowActionKeyDown(object? sender, KeyEventArgs e)
    {
        if (ReferenceEquals(sender, ProviderTreeGrid) && e is { Key: Key.Enter, KeyModifiers: KeyModifiers.None, Source: Control origin } &&
            TryActivateProviderTreeRow(origin, fromKeyboard: true) is { } activation)
        {
            e.Handled = true;
            await activation;
            return;
        }

        var copy = e.Key == Key.C && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta;
        if (!copy || sender is not Control grid ||
            FindProviderRowTarget(grid, e.Source as Control, fromKeyboard: true) is not { } target)
        {
            return;
        }

        e.Handled = true;
        if (IsCurrentProviderRow(target) && ProviderDefaultCopyText(target) is { } text)
        {
            await CopyCapturedRowTextAsync(text);
        }
    }

    private async void OnProviderTreeDoubleTapped(object? sender, TappedEventArgs e)
    {
        // The expander owns clicks on the chevron.
        if (e.Source is Control origin && origin.FindAncestorOfType<Button>(includeSelf: true) is null &&
            TryActivateProviderTreeRow(origin, fromKeyboard: false) is { } activation)
        {
            e.Handled = true;
            await activation;
        }
    }

    private Task? TryActivateProviderTreeRow(Control origin, bool fromKeyboard)
    {
        if (_viewModel is not { } owner ||
            FindProviderRowTarget(ProviderTreeGrid, origin, fromKeyboard) is not { TreePath: { } path } target ||
            !IsCurrentProviderRow(target) || target.Source.RowSelection is not { } selection ||
            !target.Item.IsContainer && !target.Item.CanOpenInEditor) return null;

        if (!ReferenceEquals(target.Item, selection.SelectedItem))
        {
            if (ProviderTreeGrid.QueryCancelSelection() || !IsCurrentProviderRow(target)) return null;
            selection.SelectedIndex = path;
        }
        if (!IsCurrentProviderRow(target) || !ReferenceEquals(target.Runspace.SelectedProvider, target.Item)) return null;

        if (target.Item.IsContainer)
        {
            if (target.Item.HasChildren)
            {
                if (target.Item.IsExpanded) target.Source.Collapse(path);
                else target.Source.Expand(path);
            }
            return Task.CompletedTask;
        }

        return target.Runspace.SelectedProviderChild is null && owner.OpenSelectedProviderItemCommand.CanExecute(null)
            ? owner.OpenSelectedProviderItemCommand.ExecuteAsync(null) : null;
    }

    private ProviderRowTarget? FindProviderRowTarget(Control grid, Control? origin, bool fromKeyboard)
    {
        if (origin is null || !grid.IsEffectivelyVisible ||
            _trackedRunspace is not { SelectedWorkspaceTab: RunspaceWorkspaceTab.ProviderExplorer } runspace ||
            _trackedProviderSource is not { } source || !ReferenceEquals(ProviderTreeGrid.Source, source))
        {
            return null;
        }

        if (ReferenceEquals(grid, ProviderTreeGrid))
        {
            ProviderTreeGrid.TryGetRow(origin, out var row);
            if (row is null && fromKeyboard && ReferenceEquals(origin, grid) && source.RowSelection is { } selection)
            {
                row = ProviderTreeGrid.TryGetRow(source.Rows.ModelIndexToRowIndex(selection.SelectedIndex));
            }

            if (row is not { IsEffectivelyVisible: true, RowIndex: >= 0, Model: ProviderItemViewModel
                    { IsPlaceholder: false, LiteralProviderPath: not null } item } ||
                !ReferenceEquals(row.Rows, source.Rows) || row.RowIndex >= source.Rows.Count ||
                !ReferenceEquals(row.FindAncestorOfType<TreeDataGrid>(), grid) ||
                source.Rows[row.RowIndex] is not IModelIndexableRow indexed ||
                !ReferenceEquals(source.Rows[row.RowIndex].Model, item))
            {
                return null;
            }

            return new ProviderRowTarget(grid, row, runspace, source, item, indexed.ModelIndexPath);
        }

        if (!ReferenceEquals(grid, ProviderChildGrid) || !ReferenceEquals(ProviderChildGrid.ItemsSource, runspace.ProviderChildrenView))
        {
            return null;
        }

        var childRow = origin.FindAncestorOfType<DataGridRow>(includeSelf: true);
        if (childRow is { IsEffectivelyVisible: true, DataContext: ProviderItemViewModel { IsPlaceholder: false } child } &&
            ReferenceEquals(childRow.FindAncestorOfType<DataGrid>(), grid) && runspace.HasVisibleProviderChild(child))
        {
            return new ProviderRowTarget(grid, childRow, runspace, source, child);
        }

        // DataGrid can itself hold focus while its current cell belongs to the selected row.
        if (fromKeyboard && ReferenceEquals(origin, grid) &&
            ProviderChildGrid.SelectedItem is ProviderItemViewModel { IsPlaceholder: false } selected &&
            runspace.HasVisibleProviderChild(selected))
        {
            var anchor = grid.GetVisualDescendants().OfType<DataGridRow>()
                .FirstOrDefault(candidate => candidate.IsEffectivelyVisible && ReferenceEquals(candidate.DataContext, selected));
            return new ProviderRowTarget(grid, (Control?)anchor ?? grid, runspace, source, selected);
        }

        return null;
    }

    private bool IsCurrentProviderRow(ProviderRowTarget target) =>
        ReferenceEquals(_trackedRunspace, target.Runspace) &&
        ReferenceEquals(_viewModel?.SelectedRunspace, target.Runspace) &&
        ReferenceEquals(_trackedProviderSource, target.Source) &&
        ReferenceEquals(ProviderTreeGrid.Source, target.Source) &&
        target.Runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.ProviderExplorer &&
        target.Grid.IsEffectivelyVisible &&
        (target.TreePath is { } path
            ? target.Source.Rows.ModelIndexToRowIndex(path) >= 0 &&
              target.Source.TryGetModelAt(path, out var item) && ReferenceEquals(item, target.Item)
            : ReferenceEquals(ProviderChildGrid.ItemsSource, target.Runspace.ProviderChildrenView) &&
              target.Runspace.HasVisibleProviderChild(target.Item));

    private static string? ProviderDefaultCopyText(ProviderRowTarget target) => target.TreePath is not null
        ? target.Item.LiteralProviderPath
        : CapturedRowClipboardText.Format(target.Item);

    internal string? GetFocusedProviderHelpQuery()
    {
        if (_trackedRunspace is not { SelectedWorkspaceTab: RunspaceWorkspaceTab.ProviderExplorer } runspace ||
            !ReferenceEquals(_viewModel?.SelectedRunspace, runspace) ||
            TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not Control origin)
            return null;

        var grid = ProviderTreeGrid.IsKeyboardFocusWithin ? (Control)ProviderTreeGrid :
            ProviderChildGrid.IsKeyboardFocusWithin ? ProviderChildGrid : null;
        if (grid is not null)
            return FindProviderRowTarget(grid, origin, fromKeyboard: true) is { } target && IsCurrentProviderRow(target)
                ? ProviderHelpQuery(target.Item) : null;
        return ProviderDetailsPane.IsKeyboardFocusWithin && runspace.SelectedProvider is { IsPlaceholder: false } item
            ? ProviderHelpQuery(item) : null;
    }

    private static string? ProviderHelpQuery(ProviderItemViewModel item)
    {
        // Use the captured qualifier when available, never the item path or its value.
        if (item.LiteralProviderPath is { } path && path.IndexOf("::", StringComparison.Ordinal) is > 0 and var end)
        {
            var provider = path[..end];
            var slash = provider.IndexOf('\\');
            if (slash > 0 && provider.AsSpan(slash + 1).Equals(item.ProviderName, StringComparison.OrdinalIgnoreCase))
                return PowerShellProviderTopics.CreateQuery(item.ProviderName, provider[..slash]);
        }
        return PowerShellProviderTopics.CreateQuery(item.ProviderName);
    }

    private void OpenProviderRowMenu(ProviderRowTarget target, bool fromPointer)
    {
        if (!IsCurrentProviderRow(target) || _providerRowMenu?.IsOpen == true)
        {
            return;
        }

        var menu = new ContextMenu { Placement = fromPointer ? PlacementMode.Pointer : PlacementMode.Bottom };
        var copyGesture = new KeyGesture(Key.C, OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
        if (target.Item.LiteralProviderPath is { } path)
        {
            AddCopyAction("Copy Path", path, target.TreePath is not null ? copyGesture : null);
        }

        if (target.TreePath is null)
        {
            AddCopyAction("Copy Row", CapturedRowClipboardText.Format(target.Item), copyGesture);
        }

        _providerRowMenu = menu;
        if (ProviderHelpQuery(target.Item) is { } providerQuery)
        {
            var help = new MenuItem { Header = "Provider Help", IsEnabled = CanUseProviderSession(target.Runspace), StaysOpenOnClick = true };
            help.Click += async (_, _) =>
            {
                if (!ReferenceEquals(_providerRowMenu, menu) || !menu.IsOpen) return;
                var owner = IsCurrentProviderRow(target) ? _viewModel : null;
                menu.Close();
                if (owner is not null && CanUseProviderSession(target.Runspace)) await owner.LoadHelpForQueryAsync(providerQuery);
            };
            menu.Items.Add(help);
        }
        if (target.Runspace.SelectedProvider is { IsContainer: true } container &&
            (target.TreePath is null || ReferenceEquals(target.Item, container)))
        {
            var filter = new MenuItem { Header = "Filter Children", StaysOpenOnClick = true };
            filter.Click += (_, _) =>
            {
                if (!ReferenceEquals(_providerRowMenu, menu) || !menu.IsOpen) return;
                var current = IsCurrentProviderRow(target) && ReferenceEquals(target.Runspace.SelectedProvider, container);
                menu.Close();
                if (current) OpenProviderChildFilter();
            };
            menu.Items.Add(filter);
        }
        if (!target.Item.IsContainer && target.Item.LiteralProviderPath is { } valuePath &&
            ProviderValueCapture.KindOf(valuePath) is { } kind)
        {
            var inspect = new MenuItem
            {
                Header = kind switch
                {
                    ProviderValueKind.Environment => "Reveal Environment Value",
                    ProviderValueKind.Alias or ProviderValueKind.Function => "Inspect Definition",
                    _ => "Inspect Stored Value"
                },
                IsEnabled = _providerValueRequest is null && CanUseProviderSession(target.Runspace),
                StaysOpenOnClick = true
            };
            inspect.Click += async (_, _) =>
            {
                if (!ReferenceEquals(_providerRowMenu, menu) || !menu.IsOpen) return;
                menu.Close();
                await InspectProviderValueAsync(target, valuePath, kind);
            };
            menu.Items.Add(inspect);
        }
        if (target.Item is { IsContainer: true, LocationPath: { Length: > 0 } })
        {
            var location = new MenuItem
            {
                Header = "Set as Runspace Location",
                IsEnabled = _viewModel?.CanSetProviderLocation(target.Runspace, target.Item) == true,
                StaysOpenOnClick = true
            };
            location.Click += async (_, _) =>
            {
                if (!ReferenceEquals(_providerRowMenu, menu) || !menu.IsOpen) return;
                var change = IsCurrentProviderRow(target) && _viewModel is { } owner
                    ? owner.SetProviderLocationAsync(target.Runspace, target.Item) : Task.CompletedTask;
                menu.Close();
                await change;
            };
            menu.Items.Add(location);
        }
        if (target.Item.LiteralProviderPath is { Length: > 0 } literalPath)
        {
            var command = FormatProviderGetItem(literalPath);
            var runspace = target.Runspace;
            var revision = runspace.CommandTextRevision;
            menu.Items.Add(new Separator());
            var draft = new MenuItem
            {
                Header = "Draft Get-Item in REPL",
                IsEnabled = CanDraftProviderCommand(runspace),
                StaysOpenOnClick = true
            };
            draft.Click += (_, _) =>
            {
                if (!ReferenceEquals(_providerRowMenu, menu) || !menu.IsOpen) return;
                var canDraft = IsCurrentProviderRow(target) && revision == runspace.CommandTextRevision &&
                               CanDraftProviderCommand(runspace);
                menu.Close();
                if (!canDraft) return;

                runspace.CommandText = command;
                runspace.CommandCaretIndex = command.Length;
                var draftRevision = runspace.CommandTextRevision;
                Dispatcher.UIThread.Post(() =>
                {
                    if (IsCurrentProviderRow(target) && runspace.CommandTextRevision == draftRevision)
                        FocusRecalledCommand();
                }, DispatcherPriority.Loaded);
            };
            menu.Items.Add(draft);
            AddCopyAction("Copy Get-Item Command", command, null);
        }
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_providerRowMenu, menu))
            {
                _providerRowMenu = null;
            }
            if (ReferenceEquals(target.Anchor.ContextMenu, menu))
            {
                target.Anchor.ClearValue(ContextMenuProperty);
            }
        };
        target.Anchor.ContextMenu = menu;
        menu.Open(target.Anchor);

        void AddCopyAction(string title, string text, KeyGesture? gesture)
        {
            var item = new MenuItem { Header = title, InputGesture = gesture, StaysOpenOnClick = true };
            item.Click += async (_, _) =>
            {
                if (!ReferenceEquals(_providerRowMenu, menu) || !menu.IsOpen)
                {
                    return;
                }

                var copy = IsCurrentProviderRow(target) ? CopyCapturedRowTextAsync(text) : Task.CompletedTask;
                menu.Close();
                await copy;
            };
            menu.Items.Add(item);
        }
    }

    private static bool CanDraftProviderCommand(RunspaceTabViewModel runspace) =>
        CanUseProviderSession(runspace) && string.IsNullOrEmpty(runspace.CommandText);

    private static bool CanUseProviderSession(RunspaceTabViewModel runspace) =>
        !runspace.IsRetired && !runspace.IsStartingProfile && !runspace.IsBusy && !runspace.IsDebuggerStopped &&
        !runspace.HasPendingHostPrompt;

    private async Task InspectProviderValueAsync(ProviderRowTarget target, string path, ProviderValueKind kind)
    {
        var runspace = target.Runspace;
        if (_providerValueRequest is not null || !IsCurrentProviderRow(target) ||
            !CanUseProviderSession(runspace) || TopLevel.GetTopLevel(this) is not Window owner ||
            runspace.Session.CaptureProviderLocationContext() is not { } context)
            return;

        using var request = new CancellationTokenSource();
        _providerValueRequest = request;
        var execution = runspace.LatestExecutionRequestId;
        try
        {
            var result = await runspace.Session.TryCaptureProviderValueAsync(context, path, request.Token);
            if (request.IsCancellationRequested || runspace.LatestExecutionRequestId != execution ||
                !CanUseProviderSession(runspace) || !IsCurrentProviderRow(target) || !owner.IsVisible)
                return;
            if (result.Snapshot is not { } snapshot)
            {
                if (result.Error is { } error && _viewModel is { } vm) vm.StatusText = error;
                return;
            }

            await new ResultsSnapshotWindow(target.Item.Name, runspace.Name, kind, snapshot).ShowDialog(owner);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            _providerValueRequest = null;
        }
    }

    internal static string FormatProviderGetItem(string path)
    {
        var escaped = CodeGeneration.EscapeSingleQuotedStringContent(path);
        // Keep filenames with line breaks intact in the single-line REPL entry.
        var argument = path.Contains('\r') || path.Contains('\n')
            ? "('" + escaped.Replace("\r", "' + \"`r\" + '", StringComparison.Ordinal)
                .Replace("\n", "' + \"`n\" + '", StringComparison.Ordinal) + "')"
            : "'" + escaped + "'";
        return @"Microsoft.PowerShell.Management\Get-Item -LiteralPath " + argument;
    }

    private void InvalidateProviderRowActions()
    {
        _providerValueRequest?.Cancel();
        _providerRightPress = null;
        var menu = _providerRowMenu;
        _providerRowMenu = null;
        menu?.Close();
    }

    private void OnProviderChildrenChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        InvalidateProviderRowActions();

    private sealed record ProviderRowTarget(Control Grid, Control Anchor, RunspaceTabViewModel Runspace,
        HierarchicalTreeDataGridSource<ProviderItemViewModel> Source, ProviderItemViewModel Item, IndexPath? TreePath = null);
}
