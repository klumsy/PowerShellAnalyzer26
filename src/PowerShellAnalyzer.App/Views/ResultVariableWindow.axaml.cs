using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class ResultVariableWindow : Window
{
    private readonly CancellationTokenSource _lifetime = new();
    private Func<string, CancellationToken, Task<ResultVariableAssignment>>? _store;
    private bool _busy;

    public ResultVariableWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            VariableInput.Focus();
            VariableInput.SelectAll();
        };
        Closed += (_, _) =>
        {
            _lifetime.Cancel();
            _lifetime.Dispose();
        };
    }

    internal ResultVariableWindow(string summary, bool group, Func<string, CancellationToken, Task<ResultVariableAssignment>> store,
        bool property = false, string? title = null)
        : this()
    {
        _store = store;
        if (group) Title = "Store Result Group in Variable";
        if (property) Title = "Store Inspector Value in Variable";
        if (title is not null) Title = title;
        ResultSummary.Text = summary;
        VariableInput.Text = property ? "$value" : group ? "$results" : "$result";
    }

    private void OnVariableNameChanged(object? sender, TextChangedEventArgs e)
    {
        if (_busy || StoreResultButton is null || VariableFeedback is null) return;
        var valid = ResultVariableName.Normalize(VariableInput.Text ?? string.Empty) is not null;
        StoreResultButton.IsEnabled = valid;
        SetFeedback(valid ? null : "Use a letter or underscore first, then letters, digits, or underscores.");
    }

    private async void OnStoreClick(object? sender, RoutedEventArgs e)
    {
        if (_busy || _store is null || ResultVariableName.Normalize(VariableInput.Text ?? string.Empty) is not { } name) return;
        var token = _lifetime.Token;
        _busy = true;
        StoreResultButton.IsEnabled = false;
        VariableInput.IsReadOnly = true;
        SetFeedback(null);
        try
        {
            var result = await _store(name, token);
            if (!IsVisible || token.IsCancellationRequested) return;
            if (result == ResultVariableAssignment.Stored)
                Close(name);
            else
            {
                SetFeedback(result switch
                {
                    ResultVariableAssignment.ExistingVariable => $"A variable named ${name} already exists. Choose a new name.",
                    ResultVariableAssignment.InvalidName => "Enter a valid PowerShell variable name.",
                    _ => "The capture or idle runspace changed. Close this dialog and select the value again."
                });
                VariableInput.Focus();
                VariableInput.SelectAll();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Cancellation while the runspace gate was busy.
        }
        finally
        {
            _busy = false;
            if (IsVisible)
            {
                VariableInput.IsReadOnly = false;
                StoreResultButton.IsEnabled = true;
            }
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();

    private void SetFeedback(string? message)
    {
        VariableFeedback.Text = message;
        VariableFeedback.IsVisible = message is not null;
    }
}
