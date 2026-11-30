using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentConfirmationWindow : Window
{
    public DocumentConfirmationWindow()
    {
        InitializeComponent();
        Opened += (_, _) => CancelChangesButton.Focus();
    }

    internal DocumentConfirmationWindow(string title, string? path, bool isRevert) : this()
    {
        DocumentName.Text = title;
        ToolTip.SetTip(DocumentName, title);
        DocumentPath.Text = path;
        DocumentPath.IsVisible = path is not null;
        ToolTip.SetTip(DocumentPath, path);

        if (isRevert)
        {
            Title = "Revert File";
            PromptMessage.Text = "Reload this file from disk? Unsaved changes will be discarded.";
            SaveChangesButton.IsVisible = false;
            DiscardChangesButton.Content = "Revert";
        }
        else
        {
            PromptMessage.Text = path is null
                ? "Save this draft before closing? Discarding it will lose your changes."
                : "Save changes before closing? Discarding will lose your unsaved changes.";
        }
    }

    private void OnSaveClick(object? sender, RoutedEventArgs e) => Close(UnsavedDocumentChoice.Save);
    private void OnDiscardClick(object? sender, RoutedEventArgs e) => Close(UnsavedDocumentChoice.Discard);
    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(UnsavedDocumentChoice.Cancel);
}
