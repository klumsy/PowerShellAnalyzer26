using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private ResultColumnChooserCapture? _resultColumnChooser;

    private void ConfigureResultColumnChooser()
    {
        ResultColumnChooser.AddHandler(KeyDownEvent, OnResultColumnChooserKeyDown, RoutingStrategies.Tunnel);
        DetachedFromVisualTree += (_, _) => CloseResultColumnChooser();
    }

    private void OnResultColumnsOpening(object? sender, EventArgs e)
    {
        if (_viewModel is not { } owner || _trackedRunspace is not { IsBusy: false, GroupedResultsTreeSource: { } source } runspace ||
            !IsActiveResultGrid(ResultsTreeGrid, runspace) || !ReferenceEquals(ResultsTreeGrid.Source, source) ||
            runspace.VisibleResultColumns.Count == 0 || runspace.VisibleResultRows.Count == 0)
        {
            if (e is CancelEventArgs cancel)
            {
                cancel.Cancel = true;
            }
            return;
        }

        var shown = runspace.GetDisplayedGroupedResultColumns().ToHashSet(StringComparer.Ordinal);
        var choices = runspace.VisibleResultColumns.Select(key => new ResultColumnChoice(key, shown.Contains(key))).ToArray();
        _resultColumnChooser = new(owner, runspace, runspace.ResultHistory, source, shown, choices);
        ResultColumnChooserFilter.Text = string.Empty;
        FilterResultColumnChoices();
        UpdateResultColumnChoiceState();
    }

    private void OnResultColumnsOpened(object? sender, EventArgs e) => ResultColumnChooserFilter.Focus(NavigationMethod.Tab);

    private void OnResultColumnsClosed(object? sender, EventArgs e)
    {
        _resultColumnChooser = null;
        ResultColumnChooserList.ItemsSource = null;
    }

    private void CloseResultColumnChooser()
    {
        _resultColumnChooser = null;
        ResultColumnChooserButton.Flyout?.Hide();
    }

    private bool IsCurrentColumnChooser(ResultColumnChooserCapture capture) =>
        ReferenceEquals(_viewModel, capture.Owner) && ReferenceEquals(capture.Runspace, _trackedRunspace) &&
        ReferenceEquals(capture.Runspace.ResultHistory, capture.History) &&
        ReferenceEquals(capture.Runspace.GroupedResultsTreeSource, capture.Source) &&
        ReferenceEquals(ResultsTreeGrid.Source, capture.Source) && !capture.Runspace.IsBusy &&
        capture.Runspace.VisibleResultColumns.SequenceEqual(capture.Choices.Select(choice => choice.Key)) &&
        IsActiveResultGrid(ResultsTreeGrid, capture.Runspace);

    private void OnResultColumnsFilterChanged(object? sender, TextChangedEventArgs e) => FilterResultColumnChoices();

    private void FilterResultColumnChoices()
    {
        if (_resultColumnChooser is not { } capture)
        {
            return;
        }

        var selected = ResultColumnChooserList.SelectedItem;
        var query = ResultColumnChooserFilter.Text?.Trim() ?? string.Empty;
        var rows = capture.Choices.Where(choice => choice.Label.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        ResultColumnChooserList.ItemsSource = rows;
        ResultColumnChooserList.SelectedItem = rows.Contains(selected) ? selected : rows.FirstOrDefault();
        ResultColumnChooserList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()?.ScrollToHome();
        ResultColumnChooserEmpty.IsVisible = rows.Length == 0;
    }

    private void UpdateResultColumnChoiceState()
    {
        if (_resultColumnChooser is not { } capture)
        {
            return;
        }

        var count = capture.Choices.Count(choice => choice.Shown);
        foreach (var choice in capture.Choices)
        {
            choice.CanToggle = !choice.Shown || count > 1;
        }
        ResultColumnChooserCount.Text = $"{count} of {capture.Choices.Length} shown";
        ResultColumnChooserApply.IsEnabled = capture.Choices.Any(choice => choice.Shown != capture.OriginallyShown.Contains(choice.Key));
        ResultColumnChooserShowAll.IsEnabled = count < capture.Choices.Length;
    }

    private void OnResultColumnChoiceClick(object? sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: ResultColumnChoice choice })
        {
            ToggleColumnChoice(choice);
        }
    }

    private void ToggleColumnChoice(ResultColumnChoice choice)
    {
        if (_resultColumnChooser is { } capture && IsCurrentColumnChooser(capture) &&
            capture.Choices.Contains(choice) && choice.CanToggle)
        {
            choice.Shown = !choice.Shown;
            ResultColumnChooserList.SelectedItem = choice;
            UpdateResultColumnChoiceState();
        }
    }

    private void OnResultColumnChooserShowAll(object? sender, RoutedEventArgs e)
    {
        if (_resultColumnChooser is { } capture && IsCurrentColumnChooser(capture))
        {
            foreach (var choice in capture.Choices)
            {
                choice.Shown = true;
            }
            UpdateResultColumnChoiceState();
        }
    }

    private void OnResultColumnChooserApply(object? sender, RoutedEventArgs e) => ApplyResultColumnChoices();

    private void ApplyResultColumnChoices()
    {
        if (_resultColumnChooser is not { } capture || !IsCurrentColumnChooser(capture) || !ResultColumnChooserApply.IsEnabled)
        {
            return;
        }
        var shown = capture.Choices.Where(choice => choice.Shown).Select(choice => choice.Key).ToHashSet(StringComparer.Ordinal);
        CloseResultColumnChooser();
        if (IsCurrentColumnChooser(capture))
        {
            capture.Owner.ApplyGroupedResultColumnVisibility(capture.Runspace, shown);
            if (ReferenceEquals(_trackedRunspace, capture.Runspace))
            {
                ResultColumnChooserButton.Focus(NavigationMethod.Tab);
            }
        }
    }

    private void OnResultColumnChooserCancel(object? sender, RoutedEventArgs e)
    {
        var restore = _resultColumnChooser is { } capture && IsCurrentColumnChooser(capture);
        CloseResultColumnChooser();
        if (restore)
        {
            ResultColumnChooserButton.Focus(NavigationMethod.Tab);
        }
    }

    private void OnResultColumnChooserKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None })
        {
            e.Handled = true;
            OnResultColumnChooserCancel(sender, e);
        }
        else if (e is { Key: Key.Enter, KeyModifiers: KeyModifiers.Control or KeyModifiers.Meta })
        {
            e.Handled = true;
            ApplyResultColumnChoices();
        }
        else if (e is { Key: Key.Down, KeyModifiers: KeyModifiers.None } && ResultColumnChooserFilter.IsKeyboardFocusWithin &&
            ResultColumnChooserList.SelectedItem is { } selected)
        {
            ResultColumnChooserList.ScrollIntoView(selected);
            if (ResultColumnChooserList.ContainerFromItem(selected) is ListBoxItem row)
            {
                row.Focus(NavigationMethod.Directional);
            }
            else
            {
                ResultColumnChooserList.Focus(NavigationMethod.Directional);
            }
            e.Handled = true;
        }
        else if (e is { Key: Key.Space, KeyModifiers: KeyModifiers.None } && ResultColumnChooserList.IsKeyboardFocusWithin &&
            ResultColumnChooserList.SelectedItem is ResultColumnChoice choice)
        {
            e.Handled = true;
            ToggleColumnChoice(choice);
        }
    }

    private sealed record ResultColumnChooserCapture(MainWindowViewModel Owner, RunspaceTabViewModel Runspace,
        CancellationTokenSource History, ITreeDataGridSource Source, HashSet<string> OriginallyShown, ResultColumnChoice[] Choices);
}
