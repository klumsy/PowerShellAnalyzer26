using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class BreakpointsWindow : Window
{
    private bool _adding;

    public BreakpointsWindow()
    {
        InitializeComponent();
        ConfigureBreakpointFilter();
        ConfigurePrivateSourceVerification();
        BreakpointGrid.SelectionChanged += (_, _) => RefreshBatchActions();
    }

    private void OnBreakpointKindChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (BreakpointTargetInput is null || VariableAccessPicker is null || AddBreakpointError is null)
        {
            return;
        }

        var isVariable = BreakpointKindPicker.SelectedIndex == 1;
        VariableAccessPicker.IsVisible = isVariable;
        BreakpointTargetInput.PlaceholderText = isVariable ? "Variable name, e.g. $config" : "Command name, e.g. Get-ChildItem";
        AddBreakpointError.IsVisible = false;
    }

    private async void OnAddBreakpointClick(object? sender, RoutedEventArgs e) => await AddBreakpointAsync();

    private async void OnBreakpointTargetKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await AddBreakpointAsync();
        }
    }

    private async Task AddBreakpointAsync()
    {
        if (_adding || DataContext is not MainWindowViewModel { SelectedRunspace: { } runspace } viewModel)
        {
            return;
        }

        var kind = BreakpointKindPicker.SelectedIndex == 1 ? BreakpointKind.Variable : BreakpointKind.Command;
        var target = BreakpointTargetInput.Text?.Trim();
        if (string.IsNullOrWhiteSpace(target))
        {
            ShowAddError(kind == BreakpointKind.Variable ? "Enter a variable name." : "Enter a command name.");
            return;
        }

        string? sourcePath = null;
        if (CurrentScriptOnlyBox.IsChecked == true)
        {
            if (viewModel.SelectedDocument is not { IsDirty: false, SourcePath: { Length: > 0 } savedPath })
            {
                ShowAddError("Save the current script before adding a script-scoped breakpoint.");
                return;
            }
            sourcePath = savedPath;
        }

        var access = VariableAccessPicker.SelectedIndex switch
        {
            1 => VariableBreakpointAccess.Read,
            2 => VariableBreakpointAccess.ReadWrite,
            _ => VariableBreakpointAccess.Write
        };
        _adding = true;
        AddBreakpointButton.IsEnabled = false;
        AddBreakpointError.IsVisible = false;
        try
        {
            var (row, error) = await viewModel.AddNamedBreakpointAsync(runspace, kind, target, access, sourcePath);
            if (!IsVisible || !ReferenceEquals(viewModel.SelectedRunspace, runspace))
            {
                return;
            }
            if (error is not null)
            {
                ShowAddError(error);
                return;
            }

            RefreshBreakpointFilter();
            if (row is not null && IsVisibleBreakpoint(row))
            {
                BreakpointGrid.SelectedItem = row;
                BreakpointGrid.ScrollIntoView(row, column: null);
            }
            if (BreakpointTargetInput.Text?.Trim() == target)
            {
                BreakpointTargetInput.Text = string.Empty;
            }
        }
        finally
        {
            _adding = false;
            AddBreakpointButton.IsEnabled = true;
        }
    }

    private void ShowAddError(string message)
    {
        AddBreakpointError.Text = message;
        AddBreakpointError.IsVisible = true;
        BreakpointTargetInput.Focus();
    }

    private async void OnEditConditionClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel { SelectedRunspace: { CanEditBreakpointActions: true } runspace } viewModel &&
            BreakpointGrid.SelectedItems.Count == 1 &&
            BreakpointGrid.SelectedItem is BreakpointViewModel { CanEditCondition: true } breakpoint &&
            runspace.Breakpoints.Contains(breakpoint))
        {
            if (viewModel.CaptureBreakpointEditContext(runspace) is not { } context)
            {
                runspace.StatusText = MainWindowViewModel.BreakpointEditorContextChanged;
                return;
            }
            var reviewed = breakpoint.NativeDefinition;
            var dialog = new BreakpointConditionWindow(runspace, breakpoint,
                (expression, hits) => viewModel.ApplyBreakpointPolicyAsync(runspace, breakpoint, expression, hits, context, reviewed));
            await ShowBreakpointEditorAsync(dialog);
            if (IsVisible)
            {
                EditBreakpointConditionButton.Focus();
            }
        }
    }

    private async void OnEditTracepointClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel { SelectedRunspace: { CanEditBreakpointActions: true } runspace } viewModel &&
            BreakpointGrid.SelectedItems.Count == 1 &&
            BreakpointGrid.SelectedItem is BreakpointViewModel { CanEditTracepoint: true } breakpoint &&
            runspace.Breakpoints.Contains(breakpoint))
        {
            if (viewModel.CaptureBreakpointEditContext(runspace) is not { } context)
            {
                runspace.StatusText = MainWindowViewModel.BreakpointEditorContextChanged;
                return;
            }
            var dialog = new TracepointWindow(runspace, breakpoint,
                tracepoint => viewModel.ApplyBreakpointTracepointAsync(runspace, breakpoint, tracepoint, context));
            await ShowBreakpointEditorAsync(dialog);
            if (IsVisible && !EditTracepointButton.Focus())
            {
                BreakpointGrid.Focus();
            }
        }
    }

    private Task ShowBreakpointEditorAsync(Window editor)
    {
        var requestActivation = IsActive && editor.ShowActivated;
        var result = editor.ShowDialog(this);
        // Mapping the owned modal is not an activation request on every window manager.
        if (requestActivation && editor.IsVisible && !editor.IsActive)
        {
            editor.Activate();
        }
        return result;
    }

    private async void OnGoToSourceClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel &&
            BreakpointGrid.SelectedItems.Count == 1 &&
            BreakpointGrid.SelectedItem is BreakpointViewModel breakpoint)
        {
            if (await viewModel.GoToBreakpointAsync(breakpoint, IsStillSelected) && IsStillSelected())
            {
                Owner?.Activate();
            }

            bool IsStillSelected() => IsVisible && ReferenceEquals(DataContext, viewModel) &&
                BreakpointGrid.SelectedItems.Count == 1 && ReferenceEquals(BreakpointGrid.SelectedItem, breakpoint);
        }
    }

    private async void OnRebindToCaretClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel { SelectedRunspace: { } runspace } viewModel &&
            BreakpointGrid.SelectedItems.Count == 1 &&
            BreakpointGrid.SelectedItem is BreakpointViewModel { CanRebindSource: true } breakpoint)
        {
            RebindSourceBreakpointButton.IsEnabled = false;
            try
            {
                await viewModel.RebindSourceBreakpointAtCaretAsync(runspace, breakpoint);
            }
            finally
            {
                RebindSourceBreakpointButton.IsEnabled = true;
                if (IsVisible && !RebindSourceBreakpointButton.IsVisible)
                {
                    BreakpointGrid.Focus();
                }
            }
        }
    }
}
