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

    private void OnProblemsKeyDown(object? sender, KeyEventArgs e)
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
                GoTo(ProblemsList.SelectedItem);
            }
        }
    }

    private void OnGoToProblemClick(object? sender, RoutedEventArgs e) => GoTo(ProblemsList.SelectedItem);
    private void OnCloseProblemsClick(object? sender, RoutedEventArgs e) => Close();

    private void OnProblemDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source && (source as ListBoxItem ?? source.FindAncestorOfType<ListBoxItem>()) is { } row &&
            ReferenceEquals(row.FindAncestorOfType<ListBox>(), ProblemsList))
        {
            GoTo(row.DataContext);
        }
    }

    private void GoTo(object? item)
    {
        if (item is WorkspaceProblemsViewModel.WorkspaceProblem problem &&
            DataContext is WorkspaceProblemsViewModel model && model.Owns(problem))
        {
            Close(problem);
        }
    }
}
