using Avalonia.Controls;
using Avalonia.Input;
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
}
