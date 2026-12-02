using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentDiskComparisonWindow : Window
{
    private (int Start, int End)[] _changes = [];

    public DocumentDiskComparisonWindow()
    {
        InitializeComponent();
        Opened += OnComparisonOpened;
        ComparisonRows.SelectionChanged += (_, _) => UpdateChangeButtons();
        AddHandler(KeyDownEvent, OnComparisonKeyDown, RoutingStrategies.Tunnel);
    }

    private async void OnComparisonOpened(object? sender, EventArgs e)
    {
        CloseComparisonButton.Focus(NavigationMethod.Tab);
        if (DataContext is not DocumentDiskComparisonViewModel comparison)
        {
            return;
        }
        await comparison.LoadAsync();
        if (!IsVisible)
        {
            return;
        }
        var rows = comparison.Rows;
        var changes = new List<(int Start, int End)>();
        for (var i = 0; i < rows.Count; i++)
        {
            if (!rows[i].IsChange)
            {
                continue;
            }
            var start = i;
            while (i + 1 < rows.Count && rows[i + 1].IsChange)
            {
                i++;
            }
            changes.Add((start, i));
        }
        _changes = [.. changes];
        MoveToChange(next: true);
        UpdateChangeButtons();
    }

    private void UpdateChangeButtons()
    {
        var index = ComparisonRows.SelectedIndex;
        PreviousChangeButton.IsEnabled = _changes.Length > 0 && _changes[0].End < index;
        NextChangeButton.IsEnabled = _changes.Length > 0 && _changes[^1].Start > index;
    }

    private void MoveToChange(bool next)
    {
        var current = ComparisonRows.SelectedIndex;
        var none = (Start: -1, End: -1);
        var target = next ? _changes.FirstOrDefault(change => change.Start > current, none) :
            _changes.LastOrDefault(change => change.End < current, none);
        if (target.Start >= 0)
        {
            ComparisonRows.SelectedIndex = target.Start;
            ComparisonRows.ScrollIntoView(target.Start);
            Dispatcher.UIThread.Post(() =>
            {
                if (IsVisible && ComparisonRows.SelectedIndex == target.Start &&
                    ComparisonRows.ContainerFromIndex(target.Start)?.Focus(NavigationMethod.Tab) != true)
                {
                    ComparisonRows.Focus(NavigationMethod.Tab);
                }
            }, DispatcherPriority.Loaded);
        }
    }

    private void OnPreviousChangeClick(object? sender, RoutedEventArgs e) => MoveToChange(next: false);
    private void OnNextChangeClick(object? sender, RoutedEventArgs e) => MoveToChange(next: true);
    private void OnMergeChangesClick(object? sender, RoutedEventArgs e) => Close(true);
    private void OnCloseComparisonClick(object? sender, RoutedEventArgs e) => Close();

    private async void OnComparisonKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == Key.C && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta &&
                 ComparisonRows.IsKeyboardFocusWithin && Clipboard is { } clipboard &&
                 ComparisonRows.SelectedItem is DocumentTextComparison.Line { IsGap: false } line)
        {
            e.Handled = true;
            await clipboard.SetTextAsync(line.Text);
        }
    }
}
