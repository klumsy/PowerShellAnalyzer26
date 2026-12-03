using Avalonia;
using Avalonia.Collections;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentAreaView : UserControl
{
    private const double DocumentTabEdgeTolerance = 0.5;
    private Grid? _tabStrip;
    private ScrollViewer? _tabViewport;
    private Button? _tabOverflow;
    private Button? _splitButton;
    private bool _tabRevealQueued;
    private bool _revealDocumentTab;

    internal event Func<DocumentTabViewModel, Task>? CompareWithDiskRequested;
    internal event Action? RevealEditorRequested;

    internal void RequestEditorSurface() => RevealEditorRequested?.Invoke();

    public DocumentAreaView()
    {
        InitializeComponent();
        DocumentTabs.ContextRequested += OnDocumentContextRequested;
        ConfigureDocumentTabArrangement();
        DocumentTabs.TemplateApplied += OnDocumentTabsTemplateApplied;
        DocumentTabs.SelectionChanged += (_, e) =>
        {
            if (e.Source == DocumentTabs)
            {
                QueueDocumentTabReveal();
            }
        };
    }

    private void OnDocumentTabsTemplateApplied(object? sender, TemplateAppliedEventArgs e)
    {
        EndDocumentTabDrag();
        if (_tabViewport is not null)
        {
            _tabViewport.ScrollChanged -= OnDocumentTabScrollChanged;
        }

        _tabStrip = e.NameScope.Get<Grid>("DocumentTabStrip");
        _tabViewport = e.NameScope.Get<ScrollViewer>("DocumentTabViewport");
        _tabOverflow = e.NameScope.Get<Button>("DocumentTabOverflow");
        _splitButton = e.NameScope.Get<Button>("DocumentSplitButton");
        _tabDropMarker = e.NameScope.Get<Border>("DocumentTabDropMarker");
        UpdateSplitButton();
        // MenuFlyout's presenter retains the backing list it first sees.
        var items = new AvaloniaList<MenuItem> { ResetBehavior = ResetBehavior.Remove };
        var flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight, ItemsSource = items };
        flyout.Opening += (_, _) => PopulateDocumentOverflow(items);
        _tabOverflow.Flyout = flyout;
        _tabViewport.ScrollChanged += OnDocumentTabScrollChanged;
        QueueDocumentTabReveal();
    }

    private void OnDocumentTabScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_tabDrag is { Active: true } && e.OffsetDelta.X != 0) UpdateDocumentTabDropHint();
        var resized = e.ExtentDelta.X != 0 || e.ViewportDelta.X != 0;
        if (resized || e.OffsetDelta.X != 0)
        {
            QueueDocumentTabReveal(revealActive: resized);
        }
    }

    private void QueueDocumentTabReveal(bool revealActive = true)
    {
        _revealDocumentTab |= revealActive;
        if (_tabRevealQueued)
        {
            return;
        }

        _tabRevealQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _tabRevealQueued = false;
            var reveal = _revealDocumentTab;
            _revealDocumentTab = false;
            if (_tabDrag is { Active: true } || _tabStrip is null || _tabViewport is null || _tabOverflow is null ||
                _tabViewport.Viewport.Width <= 0)
            {
                return;
            }

            // Compare with the whole strip so the overflow button cannot keep itself visible.
            var needsOverflow = _tabViewport.Extent.Width > _tabStrip.Bounds.Width - (_splitButton?.Bounds.Width ?? 0) + DocumentTabEdgeTolerance;
            var active = DocumentTabs.ContainerFromIndex(DocumentTabs.SelectedIndex);
            if (_tabOverflow.IsVisible != needsOverflow)
            {
                if (!needsOverflow)
                {
                    var recoverFocus = _tabOverflow.IsFocused || _tabOverflow.Flyout?.IsOpen == true;
                    _tabOverflow.Flyout?.Hide();
                    if (recoverFocus) active?.Focus();
                }
                _tabOverflow.IsVisible = needsOverflow;
                return; // The resulting viewport change will reveal the tab after layout.
            }

            if (reveal) active?.BringIntoView();
            MaskPartialDocumentHeaders(_tabViewport);
        }, DispatcherPriority.Loaded);
    }

    private static void MaskPartialDocumentHeaders(ScrollViewer viewport)
    {
        var width = viewport.Viewport.Width;
        foreach (var tab in viewport.GetVisualDescendants().OfType<TabItem>())
        {
            var partial = false;
            if (!tab.IsSelected && tab.TranslatePoint(default, viewport) is { X: var left })
            {
                var right = left + tab.Bounds.Width;
                partial = left < width && right > 0 && (left < -DocumentTabEdgeTolerance || right > width + DocumentTabEdgeTolerance);
            }
            // Leave the tab in the strip's keyboard order, but never expose a fragment of its title or close button.
            tab.Classes.Set("clipped-document-header", partial);
        }
    }

    private void PopulateDocumentOverflow(AvaloniaList<MenuItem> items)
    {
        items.Clear();
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        foreach (var document in viewModel.Documents)
        {
            var item = new MenuItem
            {
                Header = document.IsDirty ? $"{document.TabTitleLabel} (unsaved)" : document.TabTitleLabel,
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = ReferenceEquals(document, viewModel.SelectedDocument)
            };
            item.Click += (_, _) =>
            {
                if (viewModel.Documents.Contains(document))
                {
                    viewModel.SelectedDocument = document;
                    QueueDocumentTabReveal();
                }
            };
            items.Add(item);
        }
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
        OpenDocumentTabMenu(tab, document, viewModel);
    }

    private void OpenDocumentTabMenu(TabItem tab, DocumentTabViewModel document, MainWindowViewModel viewModel)
    {
        if (tab.ContextMenu?.IsOpen == true || !viewModel.Documents.Contains(document)) return;
        var menu = new ContextMenu();
        if (document.IsPreview)
        {
            var keep = new MenuItem { Header = "Keep Open" };
            keep.Click += (_, _) =>
            {
                if (menu.IsOpen && ReferenceEquals(tab.DataContext, document) && ReferenceEquals(DataContext, viewModel) &&
                    viewModel.Documents.Contains(document))
                {
                    document.KeepOpen();
                }
            };
            menu.Items.Add(keep);
            menu.Items.Add(new Separator());
        }
        if (document.SourcePath is { Length: > 0 } path)
        {
            var compare = new MenuItem { Header = "Compare with Disk..." };
            compare.Click += async (_, _) =>
            {
                if (menu.IsOpen && ReferenceEquals(tab.DataContext, document) && ReferenceEquals(DataContext, viewModel) &&
                    document.SourcePath == path && viewModel.Documents.Contains(document) && CompareWithDiskRequested is { } open)
                {
                    await open(document);
                }
            };
            menu.Items.Add(compare);
            menu.Items.Add(new Separator());
        }
        AddDocumentArrangementActions(menu, tab, document, viewModel);
        menu.Items.Add(new MenuItem { Header = "Close File", Command = viewModel.CloseDocumentCommand, CommandParameter = document });
        menu.Items.Add(new MenuItem { Header = "Close Other Files", Command = viewModel.CloseOtherDocumentsCommand, CommandParameter = document });
        menu.Closed += (_, _) => tab.ClearValue(ContextMenuProperty);
        tab.ContextMenu = menu;
        menu.Open(tab);
    }

    private void OnDocumentTabDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: DocumentTabViewModel { IsPreview: true } document } &&
            DataContext is MainWindowViewModel owner && owner.Documents.Contains(document) &&
            e.Source is Control origin && origin is not Button && origin.FindAncestorOfType<Button>() is null)
        {
            document.KeepOpen();
            e.Handled = true;
        }
    }

    public bool FocusActiveEditor()
    {
        RequestEditorSurface();
        var editorView = GetActiveEditorView();
        return editorView?.FocusEditor() == true;
    }

    public bool ActiveEditorHasFocus() => GetActiveEditorView()?.IsEditorFocused == true;

    internal Task DebugActiveSelectionAsync(MainWindowViewModel owner) =>
        GetActiveEditorView()?.DebugSelectionAsync(owner) ?? Task.CompletedTask;

    internal bool CanRunActiveSelection(MainWindowViewModel owner) => GetActiveEditorView()?.CanRunSelection(owner) == true;

    internal Task RunActiveSelectionAsync(MainWindowViewModel owner) =>
        GetActiveEditorView()?.RunSelectionAsync(owner) ?? Task.CompletedTask;

    internal bool RevealProblem(WorkspaceProblemsViewModel.ProblemNavigation problem)
    {
        RequestEditorSurface();
        return GetActiveEditorView() is { } editor && ReferenceEquals(editor.DataContext, problem.Document) &&
            (problem.Correction is { } correction ? editor.ApplyRuleCorrection(correction)
                : problem.Issue.RuleId is null ? editor.NavigateToParseIssue(problem.Issue, focusEditor: true)
                : editor.NavigateToRuleIssue(problem.Issue));
    }

    internal void FocusActiveSearchMatch(DocumentTabViewModel document, int offset, int length)
    {
        RequestEditorSurface();
        if (GetActiveEditorView() is { } editor && ReferenceEquals(editor.DataContext, document))
        {
            editor.FocusSearchMatch(offset, length);
        }
    }

    internal void RevealSourceLocation(DocumentTabViewModel document, int offset, Func<bool> isCurrent)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!isCurrent()) return;
            RequestEditorSurface();
            if (GetActiveEditorView() is { } editor && ReferenceEquals(editor.DataContext, document))
            {
                editor.FocusSourceLocation(offset);
            }
        }, DispatcherPriority.Loaded);
    }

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

    internal void ApplyOutlineAction(EditorOutlineAction action)
    {
        if (GetActiveEditorView() is { } editor && editor.ApplyOutlineAction(action))
        {
            editor.FocusEditor();
        }
    }

    internal Task ExpandActiveEditorAliasAsync() =>
        GetActiveEditorView() is { } editor && editor.FocusEditor()
            ? editor.ExpandAliasAtCaretAsync()
            : Task.CompletedTask;

    internal Task InsertActiveEditorFunctionHelpAsync() =>
        GetActiveEditorView() is { } editor && editor.FocusEditor()
            ? editor.InsertFunctionHelpAsync()
            : Task.CompletedTask;

    public void ShowFindInActiveEditor() => ShowSearchBar(withReplace: false);

    internal bool NavigateFindInActiveEditor(bool forward)
    {
        if (DataContext is not MainWindowViewModel { SelectedDocument: { } document } ||
            GetActiveEditorView() is not { } editor || !ReferenceEquals(editor.DataContext, document))
        {
            return false;
        }
        editor.NavigateFindMatch(forward);
        return true;
    }

    public void ShowReplaceInActiveEditor() => ShowSearchBar(withReplace: true);

    private void ShowSearchBar(bool withReplace)
    {
        RequestEditorSurface();
        GetActiveEditorView()?.ShowFindBar(withReplace);
    }

    public void ShowGotoLineInActiveEditor()
    {
        RequestEditorSurface();
        GetActiveEditorView()?.ShowGotoLineBar();
    }

    internal Task GoToActiveEditorDefinitionAsync() => GetActiveEditorView()?.GoToDefinitionAtCaretAsync() ?? Task.CompletedTask;

    internal Task NavigateActiveEditorDelimiterAsync(bool select) =>
        GetActiveEditorView()?.NavigateMatchingDelimiterAsync(select) ?? Task.CompletedTask;

    public void InsertSnippetIntoActiveEditor(SnippetDefinition snippet)
    {
        if (snippet is null)
        {
            return;
        }

        GetActiveEditorView()?.InsertSnippet(snippet);
    }

    internal SnippetEditorTarget? GetSnippetEditorTarget() => GetActiveEditorView()?.GetSnippetEditorTarget();

    internal ContextHelpSource? GetActiveEditorHelpSource() => GetActiveEditorView()?.GetHelpSource();

    internal string? GetActiveQuickWatchExpression() =>
        DataContext is MainWindowViewModel { SelectedDocument: { } document } &&
        GetActiveEditorView() is { } editor && ReferenceEquals(editor.DataContext, document)
            ? editor.GetQuickWatchExpression()
            : null;

    internal DocumentEditorView? GetActiveEditorView()
    {
        var selectedDocument = (DataContext as MainWindowViewModel)?.SelectedDocument;
        var editor = GetEditorSplitHost()?.ActiveEditor;
        return editor is not null && ReferenceEquals(editor.DataContext, selectedDocument) ? editor : null;
    }

    internal bool IsEditorSplit { get; private set; }
    internal double PrimaryEditorFraction { get; private set; } = 0.5;
    internal event Action? EditorLayoutChanged;

    internal bool SetEditorSplit(bool enabled, bool focusEditor = false)
    {
        if (focusEditor) RequestEditorSurface();
        var host = GetEditorSplitHost();
        if (enabled && host is null) return false;
        var changed = IsEditorSplit != enabled;
        IsEditorSplit = enabled;
        host?.SetSplit(enabled, focusEditor, PrimaryEditorFraction);
        UpdateSplitButton();
        if (changed) EditorLayoutChanged?.Invoke();
        return true;
    }

    internal void RestoreEditorLayout(bool split, double primaryFraction)
    {
        PrimaryEditorFraction = primaryFraction;
        IsEditorSplit = split;
        var host = GetEditorSplitHost();
        host?.SetSplit(split, primaryFraction: primaryFraction);
        host?.ApplyPrimaryEditorFraction(primaryFraction);
        UpdateSplitButton();
    }

    internal void RequestEditorFraction(double fraction)
    {
        if (fraction == PrimaryEditorFraction) return;
        PrimaryEditorFraction = fraction;
        EditorLayoutChanged?.Invoke();
    }

    private DocumentEditorSplitView? GetEditorSplitHost() => this.GetVisualDescendants()
        .OfType<DocumentEditorSplitView>().FirstOrDefault(view => view.IsEffectivelyVisible);

    internal void StashEditorOutlines()
    {
        foreach (var split in this.GetVisualDescendants().OfType<DocumentEditorSplitView>())
            split.StashPaneOutlines();
    }

    private void OnDocumentSplitClick(object? sender, RoutedEventArgs e) =>
        SetEditorSplit(!IsEditorSplit, focusEditor: true);

    internal void UpdateSplitButton()
    {
        if (_splitButton is not { } button) return;
        var label = IsEditorSplit ? "Close Second Editor Pane" : "Split Editor";
        AutomationProperties.SetName(button, label);
        var help = IsEditorSplit && GetEditorSplitHost() is { IsSecondaryEditorVisible: false }
            ? "The second pane returns when the editor area is wider. Toggle to close the saved split."
            : $"{label} (Cmd/Ctrl+Alt+Backslash)";
        ToolTip.SetTip(button, help);
        AutomationProperties.SetHelpText(button, help);
    }
}
