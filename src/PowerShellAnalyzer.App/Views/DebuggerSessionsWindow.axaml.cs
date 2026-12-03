using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class DebuggerSessionsWindow : Window
{
    private Func<DebuggerSessionRow, bool, Task>? _openSession;

    public DebuggerSessionsWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnSessionKeyDown, RoutingStrategies.Tunnel);
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible && !DebugSessionsList.IsKeyboardFocusWithin)
            {
                var row = DebugSessionsList.SelectedItem is { } selected ? DebugSessionsList.ContainerFromItem(selected) : null;
                (row ?? DebugSessionsList).Focus(NavigationMethod.Tab);
            }
        }, DispatcherPriority.Loaded);
    }

    internal DebuggerSessionsWindow(DebuggerSessionsViewModel model, Func<DebuggerSessionRow, bool, Task> openSession) : this()
    {
        DataContext = model;
        _openSession = openSession;
        Closed += (_, _) =>
        {
            DebugSessionsActions.ContextMenu?.Close();
            DebugSessionsActions.ContextMenu = null;
            _openSession = null;
            model.Dispose();
        };
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    private async void OnOpenDebuggerClick(object? sender, RoutedEventArgs e) => await OpenSelectedAsync(showStatement: false);
    private async void OnShowStatementClick(object? sender, RoutedEventArgs e) => await OpenSelectedAsync(showStatement: true);

    private void OnActionsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not DebuggerSessionsViewModel model) return;
        var stop = model.CaptureSelectedStop();
        var snapshot = model.CaptureSelectedSnapshot();
        if (stop is null && snapshot is null) return;

        var menu = new ContextMenu { Placement = PlacementMode.Bottom, PlacementTarget = DebugSessionsActions };
        menu.Closed += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(DebugSessionsActions.ContextMenu, menu)) DebugSessionsActions.ContextMenu = null;
        }, DispatcherPriority.Background);
        if (snapshot is not null)
        {
            AddAction("Inspect Stop...", async () =>
            {
                if (model.OpenSnapshot(snapshot) is not { } capture) return;
                var window = new DebuggerStopHistoryWindow { DataContext = capture };
                await window.ShowDialog(this);
            });
            if (stop is not null) menu.Items.Add(new Separator());
        }
        if (stop is not null)
        {
            foreach (var action in new[] { DebugResumeActionKind.Continue, DebugResumeActionKind.StepOver,
                DebugResumeActionKind.StepInto, DebugResumeActionKind.StepOut })
                AddAction(DebuggerSessionsViewModel.ActionLabel(action), () => model.TryResumeAsync(stop, action));
            if (DebuggerSessionsViewModel.AllowsStop(stop))
            {
                menu.Items.Add(new Separator());
                AddAction("Stop Execution...", () => ConfirmStopAsync(model, stop));
            }
        }

        DebugSessionsActions.ContextMenu = menu;
        menu.Open(DebugSessionsActions);

        void AddAction(string label, Func<Task> perform)
        {
            var item = new MenuItem { Header = label, StaysOpenOnClick = true };
            item.Click += async (_, _) =>
            {
                if (!menu.IsOpen) return;
                menu.Close();
                if (IsVisible && ReferenceEquals(DataContext, model)) await perform();
            };
            menu.Items.Add(item);
        }
    }

    private async Task ConfirmStopAsync(DebuggerSessionsViewModel model, DebuggerSessionsViewModel.ResumeTicket target)
    {
        var review = new DebuggerSessionStopReviewWindow(target.Row.Name, target.Row.Kind, target.Row.FullLocation);
        review.SetStopAvailable(model.CanStop(target));
        model.PropertyChanged += Update;
        try
        {
            if (await review.ShowDialog<bool>(this) && IsVisible && ReferenceEquals(DataContext, model))
                await model.TryStopReviewedAsync(target);
        }
        finally { model.PropertyChanged -= Update; }

        void Update(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => review.SetStopAvailable(model.CanStop(target));
    }

    private async void OnSessionDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control control && (control as ListBoxItem ?? control.FindAncestorOfType<ListBoxItem>()) is
            { DataContext: DebuggerSessionRow row } && ReferenceEquals(DebugSessionsList.SelectedItem, row))
            await OpenSelectedAsync(showStatement: false);
    }

    private async void OnSessionKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (DebugSessionsActions.ContextMenu is { IsOpen: true } actions) actions.Close();
            else Close();
        }
        else if (e.Key == Key.Enter && DebugSessionsList.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            await OpenSelectedAsync(showStatement: false);
        }
    }

    private Task OpenSelectedAsync(bool showStatement) => DataContext is DebuggerSessionsViewModel
        { SelectedSession: { } row } model && model.ContainsCurrent(row) && (!showStatement || row.CanRevealSource) &&
        _openSession is { } open ? open(row, showStatement) : Task.CompletedTask;
}
