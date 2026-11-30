using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentAreaView : UserControl
{
    public DocumentAreaView()
    {
        InitializeComponent();
        DocumentTabs.ContextRequested += OnDocumentContextRequested;
    }

    private async void OnDocumentCloseClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: DocumentTabViewModel document } && DataContext is MainWindowViewModel viewModel)
        {
            await viewModel.CloseDocumentCommand.ExecuteAsync(document);
        }
    }

    private void OnDocumentContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        var tab = e.Source as TabItem ?? (e.Source as Control)?.FindAncestorOfType<TabItem>();
        if (tab?.DataContext is not DocumentTabViewModel document || DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        e.Handled = true;
        var menu = new ContextMenu
        {
            ItemsSource = new[]
            {
                new MenuItem { Header = "Close File", Command = viewModel.CloseDocumentCommand, CommandParameter = document },
                new MenuItem { Header = "Close Other Files", Command = viewModel.CloseOtherDocumentsCommand, CommandParameter = document }
            }
        };
        menu.Closed += (_, _) => tab.ClearValue(ContextMenuProperty);
        tab.ContextMenu = menu;
        menu.Open(tab);
    }

    public bool FocusActiveEditor()
    {
        var editorView = GetActiveEditorView();
        return editorView?.FocusEditor() == true;
    }

    public bool ActiveEditorHasFocus() => GetActiveEditorView()?.IsEditorFocused == true;

    public void UndoActiveEditor() => GetActiveEditorView()?.Undo();

    public void RedoActiveEditor() => GetActiveEditorView()?.Redo();

    public void CutActiveEditor() => GetActiveEditorView()?.Cut();

    public void CopyActiveEditor() => GetActiveEditorView()?.Copy();

    public Task PasteActiveEditorAsync() => GetActiveEditorView()?.PasteAsync() ?? Task.CompletedTask;

    public void SelectAllInActiveEditor() => GetActiveEditorView()?.SelectAll();

    public void IndentActiveSelection() => GetActiveEditorView()?.IndentSelection();

    public void OutdentActiveSelection() => GetActiveEditorView()?.OutdentSelection();

    public void CommentActiveSelection() => GetActiveEditorView()?.CommentSelection();

    public void UncommentActiveSelection() => GetActiveEditorView()?.UncommentSelection();

    internal Task ExpandActiveEditorAliasAsync() =>
        GetActiveEditorView() is { } editor && editor.FocusEditor()
            ? editor.ExpandAliasAtCaretAsync()
            : Task.CompletedTask;

    internal Task InsertActiveEditorFunctionHelpAsync() =>
        GetActiveEditorView() is { } editor && editor.FocusEditor()
            ? editor.InsertFunctionHelpAsync()
            : Task.CompletedTask;

    public void ShowFindInActiveEditor() => GetActiveEditorView()?.ShowFindBar(withReplace: false);

    public void ShowReplaceInActiveEditor() => GetActiveEditorView()?.ShowFindBar(withReplace: true);

    public void ShowGotoLineInActiveEditor() => GetActiveEditorView()?.ShowGotoLineBar();

    public void InsertSnippetIntoActiveEditor(SnippetDefinition snippet)
    {
        if (snippet is null)
        {
            return;
        }

        GetActiveEditorView()?.InsertSnippet(snippet.ScriptText);
    }

    internal ContextHelpSource? GetActiveEditorHelpSource() => GetActiveEditorView()?.GetHelpSource();

    internal string? GetActiveQuickWatchExpression() =>
        DataContext is MainWindowViewModel { SelectedDocument: { } document } &&
        GetActiveEditorView() is { } editor && ReferenceEquals(editor.DataContext, document)
            ? editor.GetQuickWatchExpression()
            : null;

    private DocumentEditorView? GetActiveEditorView()
    {
        var selectedDocument = (DataContext as MainWindowViewModel)?.SelectedDocument;
        return this.GetVisualDescendants()
            .OfType<DocumentEditorView>()
            .FirstOrDefault(view => ReferenceEquals(view.DataContext, selectedDocument))
            ?? this.GetVisualDescendants().OfType<DocumentEditorView>().FirstOrDefault();
    }
}
