using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.App.ViewModels;
using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow : Window
{
    private const double MinimumSidebarWidth = 180d;
    private const double MinimumInspectorWidth = 220d;
    private MainWindowViewModel? _trackedViewModel;
    private ObservableCollection<SnippetDefinition>? _trackedSnippets;
    private AppHelpWindow? _appHelpWindow;
    private BreakpointsWindow? _breakpointsWindow;
    private double _lastSidebarPaneWidth = 236d;
    private double _lastInspectorPaneWidth = 240d;

    public MainWindow()
    {
        InitializeComponent();
        Opened += OnOpened;
        Closed += OnClosed;
        KeyDown += OnMainWindowKeyDown;
        DataContextChanged += OnDataContextChanged;
        WorkbenchSidebar.SizeChanged += OnSidebarPaneSizeChanged;
        InspectorPane.SizeChanged += OnInspectorPaneSizeChanged;
        SelectInspectorMode(0);
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            await viewModel.InitializeAsync();
        }
    }

    private async void OnClosed(object? sender, EventArgs e)
    {
        UnsubscribeFromViewModel(_trackedViewModel);
        _appHelpWindow = null;

        if (DataContext is IAsyncDisposable asyncDisposable)
        {
            await asyncDisposable.DisposeAsync();
        }
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        UnsubscribeFromViewModel(_trackedViewModel);
        _trackedViewModel = DataContext as MainWindowViewModel;
        SubscribeToViewModel(_trackedViewModel);
        TrackSnippetCollection(_trackedViewModel?.Snippets);
        SyncSidebarPaneLayout();
        SyncInspectorPaneLayout();
        RebuildSnippetMenu();
    }

    private void SubscribeToViewModel(MainWindowViewModel? viewModel)
    {
        if (viewModel is null)
        {
            return;
        }

        viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void UnsubscribeFromViewModel(MainWindowViewModel? viewModel)
    {
        if (viewModel is null)
        {
            return;
        }

        viewModel.PropertyChanged -= OnViewModelPropertyChanged;
    }

    private void TrackSnippetCollection(ObservableCollection<SnippetDefinition>? snippets)
    {
        if (_trackedSnippets is not null)
        {
            _trackedSnippets.CollectionChanged -= OnSnippetsCollectionChanged;
        }

        _trackedSnippets = snippets;

        if (_trackedSnippets is not null)
        {
            _trackedSnippets.CollectionChanged += OnSnippetsCollectionChanged;
        }
    }

    private void OnSnippetsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RebuildSnippetMenu();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.IsFileExplorerVisible))
        {
            SyncSidebarPaneLayout();
        }

        if (e.PropertyName == nameof(MainWindowViewModel.IsPropertyPaneVisible))
        {
            SyncInspectorPaneLayout();
        }
    }

    private void OnSidebarPaneSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (WorkbenchSidebar.IsVisible && WorkbenchSidebar.Bounds.Width > 0)
        {
            _lastSidebarPaneWidth = Math.Max(MinimumSidebarWidth, WorkbenchSidebar.Bounds.Width);
        }
    }

    private void OnInspectorPaneSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (InspectorPane.IsVisible && InspectorPane.Bounds.Width > 0)
        {
            _lastInspectorPaneWidth = Math.Max(MinimumInspectorWidth, InspectorPane.Bounds.Width);
        }
    }

    public void SetInspectorPaneWidth(double width)
    {
        _lastInspectorPaneWidth = Math.Max(MinimumInspectorWidth, width);
        SyncInspectorPaneLayout();
    }

    public void SetSidebarPaneWidth(double width)
    {
        _lastSidebarPaneWidth = Math.Max(MinimumSidebarWidth, width);
        SyncSidebarPaneLayout();
    }

    private void SyncSidebarPaneLayout()
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        var columns = RootWorkbenchGrid.ColumnDefinitions;
        if (columns.Count < 3)
        {
            return;
        }

        columns[1].MinWidth = viewModel.IsFileExplorerVisible ? MinimumSidebarWidth : 0d;
        columns[1].Width = viewModel.IsFileExplorerVisible
            ? new GridLength(_lastSidebarPaneWidth)
            : new GridLength(0);
        columns[2].Width = viewModel.IsFileExplorerVisible
            ? new GridLength(4)
            : new GridLength(0);
    }

    private void SyncInspectorPaneLayout()
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        var columns = RootWorkbenchGrid.ColumnDefinitions;
        if (columns.Count < 7)
        {
            return;
        }

        columns[4].Width = viewModel.IsPropertyPaneVisible
            ? new GridLength(4)
            : new GridLength(0);
        columns[5].MinWidth = viewModel.IsPropertyPaneVisible ? MinimumInspectorWidth : 0d;
        columns[5].Width = viewModel.IsPropertyPaneVisible
            ? new GridLength(_lastInspectorPaneWidth)
            : new GridLength(0);
        columns[6].Width = new GridLength(28);
    }

    private void OnMainWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        if (e.Key == Key.F1)
        {
            e.Handled = true;
            _ = OpenContextHelpAsync(viewModel);
            return;
        }

        if (IsPrimaryModifierPressed(e.KeyModifiers))
        {
            var editorHasFocus = DocumentArea.ActiveEditorHasFocus();

            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                if (IsTranscriptNavigationKey(e.Key, isShift: true))
                {
                    e.Handled = HandleTranscriptShortcut(viewModel, e.Key, shiftPressed: true);
                    return;
                }
            }
            else if (IsTranscriptNavigationKey(e.Key, isShift: false))
            {
                e.Handled = HandleTranscriptShortcut(viewModel, e.Key, shiftPressed: false);
                return;
            }

            if (e.Key == Key.E)
            {
                e.Handled = DocumentArea.FocusActiveEditor();
                return;
            }

            if (e.Key == Key.O)
            {
                e.Handled = true;
                _ = OpenFileAsync();
                return;
            }

            if (editorHasFocus && e.Key == Key.Z)
            {
                e.Handled = true;
                DocumentArea.UndoActiveEditor();
                return;
            }

            if (editorHasFocus && e.Key == Key.Y)
            {
                e.Handled = true;
                DocumentArea.RedoActiveEditor();
                return;
            }

            if (editorHasFocus && e.Key == Key.X)
            {
                e.Handled = true;
                DocumentArea.CutActiveEditor();
                return;
            }

            if (editorHasFocus && e.Key == Key.C)
            {
                e.Handled = true;
                DocumentArea.CopyActiveEditor();
                return;
            }

            if (editorHasFocus && e.Key == Key.V)
            {
                e.Handled = true;
                _ = DocumentArea.PasteActiveEditorAsync();
                return;
            }

            if (editorHasFocus && e.Key == Key.A)
            {
                e.Handled = true;
                DocumentArea.SelectAllInActiveEditor();
                return;
            }

            if (e.Key == Key.S)
            {
                e.Handled = true;
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                {
                    _ = SaveSelectedDocumentAsAsync();
                    return;
                }

                _ = SaveSelectedDocumentAsync();
                return;
            }

            if (e.Key == Key.P)
            {
                e.Handled = RunspaceWorkspace.FocusCommandEntry();
                return;
            }

            if (e.Key == Key.F)
            {
                e.Handled = true;
                DocumentArea.ShowFindInActiveEditor();
                return;
            }

            if (e.Key == Key.H)
            {
                e.Handled = true;
                DocumentArea.ShowReplaceInActiveEditor();
                return;
            }

            if (e.Key == Key.G)
            {
                e.Handled = true;
                DocumentArea.ShowGotoLineInActiveEditor();
                return;
            }
        }
    }

    private bool HandleTranscriptShortcut(MainWindowViewModel viewModel, Key key, bool shiftPressed)
    {
        if (shiftPressed)
        {
            if (key is Key.OemOpenBrackets or Key.Oem4)
            {
                return viewModel.TryCollapseSelectedTranscriptHistory();
            }

            if (key is Key.OemCloseBrackets or Key.Oem6)
            {
                return viewModel.TryExpandSelectedTranscriptHistory();
            }

            if (key is Key.OemBackslash or Key.Oem5)
            {
                return viewModel.TryFocusLatestTranscriptHistory() && RunspaceWorkspace.FocusTranscriptHistory(latest: true);
            }
        }

        if (key is Key.OemOpenBrackets or Key.Oem4)
        {
            return viewModel.TryMoveTranscriptHistory(-1) && RunspaceWorkspace.FocusTranscriptHistory();
        }

        if (key is Key.OemCloseBrackets or Key.Oem6)
        {
            return viewModel.TryMoveTranscriptHistory(1) && RunspaceWorkspace.FocusTranscriptHistory();
        }

        return false;
    }

    private static bool IsPrimaryModifierPressed(KeyModifiers modifiers)
    {
        return modifiers.HasFlag(KeyModifiers.Control) || modifiers.HasFlag(KeyModifiers.Meta);
    }

    private static bool IsTranscriptNavigationKey(Key key, bool isShift)
    {
        if (isShift)
        {
            return key is Key.OemOpenBrackets or Key.Oem4 or Key.OemCloseBrackets or Key.Oem6 or Key.OemBackslash or Key.Oem5;
        }

        return key is Key.OemOpenBrackets or Key.Oem4 or Key.OemCloseBrackets or Key.Oem6;
    }

    private async void OnOpenFolderMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        await OpenFolderAsync();
    }

    private async void OnOpenFolderToolbarButtonClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        await OpenFolderAsync();
    }

    private async void OnOpenFileToolbarButtonClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        await OpenFileAsync();
    }

    private async void OnOpenFileMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        await OpenFileAsync();
    }

    private async void OnOpenContainingFolderMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            await viewModel.OpenContainingFolderForSelectedDocumentAsync();
        }
    }

    private async void OnSaveMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        await SaveSelectedDocumentAsync();
    }

    private async void OnSaveToolbarButtonClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        await SaveSelectedDocumentAsync();
    }

    private async void OnSaveAsToolbarButtonClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        await SaveSelectedDocumentAsAsync();
    }

    private async void OnSaveAllMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            await viewModel.SaveAllDocumentsAsync();
        }
    }

    private async void OnSaveAsMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        await SaveSelectedDocumentAsAsync();
    }

    private async void OnRevertFileMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            await viewModel.RevertSelectedDocumentAsync();
        }
    }

    private void OnCloseOtherFilesMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.CloseOtherDocuments();
        }
    }

    private void OnResetLayoutMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        viewModel.IsFileExplorerVisible = true;
        viewModel.IsPropertyPaneVisible = true;
        _lastSidebarPaneWidth = 236d;
        _lastInspectorPaneWidth = 240d;
        SyncSidebarPaneLayout();
        SyncInspectorPaneLayout();
    }

    private void OnResetLayoutToolbarButtonClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        OnResetLayoutMenuItemClick(sender, e);
    }

    public void ShowOrActivateAppHelpWindow()
    {
        if (_appHelpWindow is { IsVisible: true })
        {
            _appHelpWindow.Activate();
            return;
        }

        _appHelpWindow = new AppHelpWindow();
        _appHelpWindow.Closed += (_, _) => _appHelpWindow = null;
        _appHelpWindow.Show(this);
        _appHelpWindow.Activate();
    }

    private void OnAppHelpMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ShowOrActivateAppHelpWindow();
    }

    private void OnBreakpointsMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_breakpointsWindow is { IsVisible: true })
        {
            _breakpointsWindow.Activate();
            return;
        }

        _breakpointsWindow = new BreakpointsWindow { DataContext = DataContext };
        _breakpointsWindow.Closed += (_, _) => _breakpointsWindow = null;
        _breakpointsWindow.Show(this);
    }

    private async void OnContextHelpMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            await OpenContextHelpAsync(viewModel);
        }
    }

    private void OnUndoMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        DocumentArea.UndoActiveEditor();
    }

    private void OnRedoMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        DocumentArea.RedoActiveEditor();
    }

    private void OnCutMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        DocumentArea.CutActiveEditor();
    }

    private void OnCopyMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        DocumentArea.CopyActiveEditor();
    }

    private async void OnPasteMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        await DocumentArea.PasteActiveEditorAsync();
    }

    private void OnSelectAllMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        DocumentArea.SelectAllInActiveEditor();
    }

    private void OnIndentMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        DocumentArea.IndentActiveSelection();
    }

    private void OnOutdentMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        DocumentArea.OutdentActiveSelection();
    }

    private void OnCommentMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        DocumentArea.CommentActiveSelection();
    }

    private void OnUncommentMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        DocumentArea.UncommentActiveSelection();
    }

    private void OnFindMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        DocumentArea.ShowFindInActiveEditor();
    }

    private void OnReplaceMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        DocumentArea.ShowReplaceInActiveEditor();
    }

    private void OnGotoLineMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        DocumentArea.ShowGotoLineInActiveEditor();
    }

    private async Task OpenContextHelpAsync(MainWindowViewModel viewModel)
    {
        var query = DocumentArea.ActiveEditorHasFocus()
            ? DocumentArea.GetActiveEditorHelpQuery()
            : RunspaceWorkspace.CommandEntryHasFocus
                ? RunspaceWorkspace.GetCommandEntryHelpQuery()
                : viewModel.SelectedRunspace?.HelpQuery;

        if (string.IsNullOrWhiteSpace(query))
        {
            viewModel.StatusText = "No PowerShell help topic found at the current caret.";
            if (viewModel.SelectedRunspace is not null)
            {
                viewModel.SelectedRunspace.HelpStatusText = viewModel.StatusText;
            }

            return;
        }

        await viewModel.LoadHelpForQueryAsync(query, activateHelpTab: true);
    }

    private void OnShowPropertiesPaneClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        viewModel.IsPropertyPaneVisible = true;
        SelectInspectorMode(0);
        SyncInspectorPaneLayout();
    }

    private void OnShowDebuggerPaneClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        viewModel.IsPropertyPaneVisible = true;
        SelectInspectorMode(1);
        SyncInspectorPaneLayout();
    }

    private void OnInspectorPropertiesModeButtonClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        SelectInspectorMode(0);
    }

    private void OnInspectorDebuggerModeButtonClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        SelectInspectorMode(1);
    }

    private void OnSnippetMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: SnippetDefinition snippet })
        {
            return;
        }

        DocumentArea.InsertSnippetIntoActiveEditor(snippet);
    }

    private void SelectInspectorMode(int index)
    {
        var showDebugger = index == 1;
        InspectorPropertiesModeButton.IsChecked = !showDebugger;
        InspectorDebuggerModeButton.IsChecked = showDebugger;
        InspectorPropertiesView.IsVisible = !showDebugger;
        InspectorDebuggerView.IsVisible = showDebugger;
    }

    private async Task OpenFolderAsync()
    {
        if (DataContext is not MainWindowViewModel viewModel || StorageProvider is null)
        {
            return;
        }

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Open Folder"
        });

        var folder = folders.FirstOrDefault();
        if (folder is null)
        {
            return;
        }

        await viewModel.OpenFolderAsync(folder.Path.LocalPath);
    }

    private async Task OpenFileAsync()
    {
        if (DataContext is not MainWindowViewModel viewModel || StorageProvider is null)
        {
            return;
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open File",
            AllowMultiple = false
        });

        var file = files.FirstOrDefault();
        if (file is null)
        {
            return;
        }

        await viewModel.OpenDocumentFromPathAsync(file.Path.LocalPath);
    }

    private async Task SaveSelectedDocumentAsync()
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        if (viewModel.SelectedDocument?.SourcePath is null)
        {
            await SaveSelectedDocumentAsAsync();
            return;
        }

        await viewModel.SaveSelectedDocumentAsync();
    }

    private async Task SaveSelectedDocumentAsAsync()
    {
        if (DataContext is not MainWindowViewModel viewModel || StorageProvider is null || viewModel.SelectedDocument is null)
        {
            return;
        }

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Script As",
            SuggestedFileName = viewModel.SelectedDocument.Title
        });

        if (file is null)
        {
            return;
        }

        await viewModel.SaveSelectedDocumentAsAsync(file.Path.LocalPath);
    }

    private void RebuildSnippetMenu()
    {
        InsertSnippetMenuItem.Items.Clear();

        if (_trackedSnippets is null || _trackedSnippets.Count == 0)
        {
            InsertSnippetMenuItem.Items.Add(new MenuItem
            {
                Header = "No snippets loaded",
                IsEnabled = false
            });
            return;
        }

        foreach (var snippet in _trackedSnippets.OrderBy(static snippet => snippet.Name, StringComparer.OrdinalIgnoreCase))
        {
            var item = new MenuItem
            {
                Header = string.IsNullOrWhiteSpace(snippet.Description)
                    ? snippet.Name
                    : $"{snippet.Name} - {snippet.Description}",
                Tag = snippet
            };
            item.Click += OnSnippetMenuItemClick;
            InsertSnippetMenuItem.Items.Add(item);
        }
    }
}
