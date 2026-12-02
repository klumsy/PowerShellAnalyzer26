using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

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
            _openSession = null;
            model.Dispose();
        };
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
    private async void OnOpenDebuggerClick(object? sender, RoutedEventArgs e) => await OpenSelectedAsync(showStatement: false);
    private async void OnShowStatementClick(object? sender, RoutedEventArgs e) => await OpenSelectedAsync(showStatement: true);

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
            Close();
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
