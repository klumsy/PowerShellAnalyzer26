using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class WorkspaceProblemsWindow : Window
{
    public WorkspaceProblemsWindow()
    {
        InitializeComponent();
        Opened += (_, _) => ProblemsQuery.Focus();
        AddHandler(KeyDownEvent, OnProblemsKeyDown, RoutingStrategies.Tunnel);
    }

    private async void OnProblemsKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (ProblemsQuery.IsFocused || ProblemsList.IsKeyboardFocusWithin)
        {
            if (e.Key is Key.Down or Key.Up && ProblemsList.ItemCount > 0)
            {
                e.Handled = true;
                var delta = e.Key == Key.Down ? 1 : -1;
                var index = Math.Clamp(ProblemsList.SelectedIndex + delta, 0, ProblemsList.ItemCount - 1);
                ProblemsList.SelectedIndex = index;
                ProblemsList.ScrollIntoView(index);
            }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await GoToAsync(ProblemsList.SelectedItem);
            }
        }
    }

    private async void OnGoToProblemClick(object? sender, RoutedEventArgs e) => await GoToAsync(ProblemsList.SelectedItem);
    private void OnCloseProblemsClick(object? sender, RoutedEventArgs e) => Close();

    private async void OnReviewFixClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not WorkspaceProblemsViewModel model || model.Selected is not { } problem ||
            !model.Owns(problem) || problem.Issue.Correction is not { } correction) return;

        var review = new RuleCorrectionWindow(problem.Kind, correction);
        var accepted = await review.ShowDialog<bool>(this);
        if (!accepted || !IsVisible || !ReferenceEquals(DataContext, model) || !ReferenceEquals(model.Selected, problem))
            return;
        if (await model.NavigateAsync(problem, correction) is { } navigation && IsVisible && ReferenceEquals(DataContext, model))
            Close(navigation);
    }

    private async void OnScanFolderClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is WorkspaceProblemsViewModel model)
        {
            await model.ScanOrCancelAsync();
            if (IsVisible && ProblemsScanFolder.IsFocused)
                ProblemsQuery.Focus();
        }
    }

    private async void OnAnalyzeDraftsClick(object? sender, RoutedEventArgs e) => await AnalyzeAsync(folder: false);
    private async void OnAnalyzeFolderClick(object? sender, RoutedEventArgs e) => await AnalyzeAsync(folder: true);
    private async void OnCancelAnalysisClick(object? sender, RoutedEventArgs e) => await AnalyzeAsync(folder: false);

    private async Task AnalyzeAsync(bool folder)
    {
        if (DataContext is not WorkspaceProblemsViewModel model) return;
        var analysis = model.AnalyzeOrCancelAsync(folder);
        ProblemsQuery.Focus();
        await analysis;
    }

    private async void OnProblemDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source && (source as ListBoxItem ?? source.FindAncestorOfType<ListBoxItem>()) is { } row &&
            ReferenceEquals(row.FindAncestorOfType<ListBox>(), ProblemsList))
        {
            await GoToAsync(row.DataContext);
        }
    }

    private async Task GoToAsync(object? item)
    {
        if (item is WorkspaceProblemsViewModel.WorkspaceProblem problem &&
            DataContext is WorkspaceProblemsViewModel model &&
            await model.NavigateAsync(problem) is { } navigation && IsVisible && ReferenceEquals(DataContext, model))
        {
            Close(navigation);
        }
    }
}
