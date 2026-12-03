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
            DebugSessionsResume.ContextMenu?.Close();
            DebugSessionsResume.ContextMenu = null;
            _openSession = null;
            model.Dispose();
        };
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    private async void OnOpenDebuggerClick(object? sender, RoutedEventArgs e) => await OpenSelectedAsync(showStatement: false);
    private async void OnShowStatementClick(object? sender, RoutedEventArgs e) => await OpenSelectedAsync(showStatement: true);

    private void OnResumeClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not DebuggerSessionsViewModel model || model.CaptureSelectedStop() is not { } stop) return;

        var menu = new ContextMenu { Placement = PlacementMode.Bottom, PlacementTarget = DebugSessionsResume };
        menu.Closed += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(DebugSessionsResume.ContextMenu, menu)) DebugSessionsResume.ContextMenu = null;
        }, DispatcherPriority.Background);
        foreach (var action in new[] { DebugResumeActionKind.Continue, DebugResumeActionKind.StepOver,
            DebugResumeActionKind.StepInto, DebugResumeActionKind.StepOut })
        {
            var item = new MenuItem { Header = DebuggerSessionsViewModel.ActionLabel(action), StaysOpenOnClick = true };
            item.Click += async (_, _) =>
            {
                if (!menu.IsOpen) return;
                menu.Close();
                if (IsVisible && ReferenceEquals(DataContext, model)) await model.TryResumeAsync(stop, action);
            };
            menu.Items.Add(item);
        }
        DebugSessionsResume.ContextMenu = menu;
        menu.Open(DebugSessionsResume);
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
            if (DebugSessionsResume.ContextMenu is { IsOpen: true } resumeMenu) resumeMenu.Close();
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
