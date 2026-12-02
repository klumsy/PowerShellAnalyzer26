using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentDiskMergeWindow : Window
{
    public DocumentDiskMergeWindow()
    {
        InitializeComponent();
        MergeConflictPicker.SelectionChanged += (_, _) => UpdateNavigation();
        Opened += OnOpened;
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        MergeTabs.SelectedItem = MergePreviewTab;
        CancelMergeButton.Focus(NavigationMethod.Tab);
        if (DataContext is not DocumentDiskMergeViewModel merge) return;
        await merge.PrepareAsync();
        if (!IsVisible) return;
        if (merge.HasConflicts)
        {
            MergeTabs.SelectedItem = ConflictTab;
            MergeConflictPicker.Focus(NavigationMethod.Tab);
        }
        UpdateNavigation();
    }

    private void UpdateNavigation()
    {
        PreviousMergeConflictButton.IsEnabled = MergeConflictPicker.SelectedIndex > 0;
        NextMergeConflictButton.IsEnabled = MergeConflictPicker.SelectedIndex >= 0 &&
            MergeConflictPicker.SelectedIndex + 1 < MergeConflictPicker.ItemCount;
    }

    private void OnPreviousConflictClick(object? sender, RoutedEventArgs e) => MoveConflict(-1);
    private void OnNextConflictClick(object? sender, RoutedEventArgs e) => MoveConflict(1);
    private void MoveConflict(int direction)
    {
        var index = MergeConflictPicker.SelectedIndex + direction;
        if (index >= 0 && index < MergeConflictPicker.ItemCount) MergeConflictPicker.SelectedIndex = index;
    }

    private void OnKeepEditorClick(object? sender, RoutedEventArgs e) =>
        (DataContext as DocumentDiskMergeViewModel)?.Resolve(DocumentTextMerge.Choice.Editor);
    private void OnUseDiskClick(object? sender, RoutedEventArgs e) =>
        (DataContext as DocumentDiskMergeViewModel)?.Resolve(DocumentTextMerge.Choice.Disk);
    private async void OnApplyClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is DocumentDiskMergeViewModel merge && await merge.ApplyAsync() && IsVisible) Close(true);
    }
    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
