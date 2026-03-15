using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using PowerShellAnalyzer.App.ViewModels;
using System;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Opened += OnOpened;
        Closed += OnClosed;
        KeyDown += OnMainWindowKeyDown;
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
        if (DataContext is IAsyncDisposable asyncDisposable)
        {
            await asyncDisposable.DisposeAsync();
        }
    }

    private void OnMainWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        if (IsPrimaryModifierPressed(e.KeyModifiers))
        {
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
                _ = OpenFolderAsync();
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

    private async void OnOpenFileMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        await OpenFileAsync();
    }

    private async void OnSaveMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        await SaveSelectedDocumentAsync();
    }

    private async void OnSaveToolbarButtonClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        await SaveSelectedDocumentAsync();
    }

    private async void OnSaveAsMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        await SaveSelectedDocumentAsAsync();
    }

    private void OnResetLayoutMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        viewModel.IsFileExplorerVisible = true;
        viewModel.IsPropertyPaneVisible = true;
    }

    private void OnResetLayoutToolbarButtonClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        OnResetLayoutMenuItemClick(sender, e);
    }

    private void OnShowPropertiesPaneClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        viewModel.IsPropertyPaneVisible = true;
        InspectorModeTabs.SelectedIndex = 0;
    }

    private void OnShowDebuggerPaneClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        viewModel.IsPropertyPaneVisible = true;
        InspectorModeTabs.SelectedIndex = 1;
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
}
