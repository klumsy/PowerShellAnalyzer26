using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class TracepointWindow : Window
{
    private readonly Func<TracepointInfo?, Task<string?>>? _applyTracepoint;
    private bool _isApplying;

    public TracepointWindow()
    {
        InitializeComponent();
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible)
            {
                TracepointMessageInput.Focus();
                TracepointMessageInput.SelectAll();
            }
        }, DispatcherPriority.Input);
        Closing += (_, args) => args.Cancel |= _isApplying;
    }

    internal TracepointWindow(RunspaceTabViewModel runspace, BreakpointViewModel breakpoint,
        Func<TracepointInfo?, Task<string?>> applyTracepoint) : this(runspace.Name,
            $"{breakpoint.FileName}:{breakpoint.Location}", breakpoint.Path, breakpoint.Tracepoint, applyTracepoint, allowConversion: true) { }

    internal TracepointWindow(string runspaceName, string location, string? path, TracepointInfo? existing,
        Func<TracepointInfo?, Task<string?>> applyTracepoint, bool allowConversion = false) : this()
    {
        _applyTracepoint = applyTracepoint;
        Title = existing is not null ? "Edit Tracepoint" : "Add Tracepoint";
        TracepointLocation.Text = $"{runspaceName} / {location}";
        ToolTip.SetTip(TracepointLocation, path);
        if (existing is { } tracepoint)
        {
            TracepointMessageInput.Text = tracepoint.Message;
            TracepointVariablesInput.Text = string.Join(", ", tracepoint.Variables);
            RemoveTracepointButton.IsVisible = allowConversion;
        }
    }

    private async void OnApplyClick(object? sender, RoutedEventArgs e)
    {
        var variablesText = TracepointVariablesInput.Text;
        string[] variables = string.IsNullOrWhiteSpace(variablesText) ? [] : variablesText.Split(',', StringSplitOptions.TrimEntries);
        if (Array.Exists(variables, static name => name.Length == 0))
        {
            ShowError("Enter a variable name between commas, or leave the list blank.", TracepointVariablesInput);
            return;
        }

        await SaveAsync(new TracepointInfo(TracepointMessageInput.Text ?? string.Empty, variables), TracepointVariablesInput);
    }

    private async void OnRemoveClick(object? sender, RoutedEventArgs e) => await SaveAsync(null, RemoveTracepointButton);

    private async Task SaveAsync(TracepointInfo? tracepoint, Control errorFocus)
    {
        if (_isApplying || _applyTracepoint is null)
        {
            return;
        }

        _isApplying = true;
        TracepointError.IsVisible = false;
        SetEditingEnabled(false);
        string? error;
        try
        {
            error = await _applyTracepoint(tracepoint);
        }
        finally
        {
            _isApplying = false;
            SetEditingEnabled(true);
        }

        if (error is null)
        {
            Close();
        }
        else
        {
            ShowError(error, errorFocus);
        }
    }

    private void ShowError(string error, Control focus)
    {
        TracepointError.IsVisible = true;
        TracepointError.Text = error;
        focus.Focus();
    }

    private void SetEditingEnabled(bool enabled)
    {
        TracepointMessageInput.IsEnabled = enabled;
        TracepointVariablesInput.IsEnabled = enabled;
        RemoveTracepointButton.IsEnabled = enabled;
        ApplyTracepointButton.IsEnabled = enabled;
        CancelTracepointButton.IsEnabled = enabled;
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
}
