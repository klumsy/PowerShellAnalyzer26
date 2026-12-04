using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class OutputHistoryWindow : Window
{
    private OutputHistoryComparisonWindow? _comparison;

    internal OutputHistoryWindow(string label, OutputHistoryViewModel model, CapturedPipelineObject output) : this()
    {
        DataContext = model;
        Title = label;
        RecordedHistoryTitle.Text = label;
        OutputHistoryCompare.IsVisible = false;
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (!IsVisible || !ReferenceEquals(RecordedObjects.SelectedItem, output)) return;
            RecordedObjects.Focus(NavigationMethod.Tab);
            RecordedObjects.ScrollIntoView(output, column: null);
        }, DispatcherPriority.Loaded);
    }

    public OutputHistoryWindow()
    {
        InitializeComponent();
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible && !RecordedRunList.IsKeyboardFocusWithin)
            {
                var target = RecordedRunList.SelectedItem is { } selected
                    ? RecordedRunList.ContainerFromItem(selected) ?? RecordedRunList : RecordedRunList;
                target.Focus(NavigationMethod.Tab);
            }
        }, DispatcherPriority.Loaded);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e is not { Key: Key.Escape, KeyModifiers: KeyModifiers.None }) return;
            e.Handled = true;
            Close();
        }, RoutingStrategies.Tunnel);
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private void OnShowCommandClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is OutputHistoryViewModel { CanRevealCommand: true, SelectedRun: { } run }) Close(run);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (!e.Cancel) _comparison?.Close();
    }

    private async void OnCompareClick(object? sender, RoutedEventArgs e)
    {
        if (_comparison is not null || DataContext is not OutputHistoryViewModel { CanCompareRuns: true } history) return;
        using var model = new OutputHistoryComparisonViewModel(history.Runspace, history.Runs, history.SelectedRun);
        var dialog = _comparison = new OutputHistoryComparisonWindow { DataContext = model };
        try { await KeyboardDialog.ShowAsync<object?>(this, dialog); }
        finally
        {
            _comparison = null;
            if (IsVisible) OutputHistoryCompare.Focus();
        }
    }
}
