using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class SnippetImportReviewWindow : Window
{
    public SnippetImportReviewWindow()
    {
        InitializeComponent();
        SnippetImportPreview.SyntaxHighlighting = PowerShellSyntaxHighlighting.GetDefinition();
        Opened += (_, _) =>
        {
            if (SnippetImportRows.SelectedIndex < 0) SnippetImportRows.SelectedIndex = 0;
            UpdatePreview();
            SnippetImportRows.Focus();
        };
    }

    private void OnConfirm(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SnippetImportReview { CanConfirm: true } review)
            Close(review.Rows.Where(row => row.IsIncluded).ToArray());
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdatePreview();

    private void UpdatePreview()
    {
        if (SnippetImportPreview is not { } preview) return;
        preview.Text = (SnippetImportRows.SelectedItem as SnippetImportRow)?.Preview ?? "";
        preview.CaretOffset = 0;
        preview.Document.UndoStack.ClearAll();
        preview.ScrollTo(1, 1);
    }
}
