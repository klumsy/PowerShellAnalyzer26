using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace PowerShellAnalyzer.App.Views;

internal enum RunspaceAction { Rename, Close, Reset }

public partial class RunspaceActionWindow : Window
{
    private Func<string, string?>? _validate;

    public RunspaceActionWindow() => InitializeComponent();

    internal RunspaceActionWindow(RunspaceAction action, string name, Func<string, string?>? validate = null) : this()
    {
        _validate = validate;
        Title = $"{action} Runspace";
        ActionTarget.Text = name;
        ActionDescription.Text = action switch
        {
            RunspaceAction.Rename => "Change the tab label without restarting the PowerShell session.",
            RunspaceAction.Reset => "Start a fresh session in this tab. Live variables, output, history, and watches will be cleared. Shared documents and saved breakpoints are kept.",
            _ => "End this PowerShell session and discard its live variables, output, history, and watches. Shared documents and saved breakpoints are kept."
        };
        var rename = action == RunspaceAction.Rename;
        NameInput.IsVisible = NameValidation.IsVisible = rename;
        ConfirmRunspaceActionButton.Content = action.ToString();
        ConfirmRunspaceActionButton.IsDefault = rename;
        if (rename) NameInput.Text = name;
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (rename)
            {
                NameInput.Focus();
                NameInput.SelectAll();
            }
            else CancelRunspaceActionButton.Focus();
        }, DispatcherPriority.Loaded);
    }

    private void OnRunspaceNameChanged(object? sender, TextChangedEventArgs e)
    {
        if (_validate is null) return;
        var error = _validate(NameInput.Text ?? string.Empty);
        NameValidation.Text = error ?? " ";
        ConfirmRunspaceActionButton.IsEnabled = error is null;
    }

    private void OnConfirmClick(object? sender, RoutedEventArgs e)
    {
        var name = NameInput.Text ?? string.Empty;
        if (_validate?.Invoke(name) is null) Close(name);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);
}
