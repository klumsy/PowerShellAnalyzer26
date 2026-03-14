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
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            return;
        }

        if (e.Key == Key.E)
        {
            e.Handled = DocumentArea.FocusActiveEditor();
        }
        else if (e.Key == Key.P)
        {
            e.Handled = RunspaceWorkspace.FocusCommandEntry();
        }
    }
}
