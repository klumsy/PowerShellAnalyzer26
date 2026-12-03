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
            TracepointUsePlaceholders.IsChecked = tracepoint.UseCapturePlaceholders;
            RemoveTracepointButton.IsVisible = allowConversion;
        }
    }

    private async void OnApplyClick(object? sender, RoutedEventArgs e)
    {
        var variables = SplitCaptures(TracepointVariablesInput.Text ?? string.Empty);
        if (variables is null)
        {
            ShowError("Enter a complete capture between commas, or leave the list blank.", TracepointVariablesInput);
            return;
        }

        var message = TracepointMessageInput.Text ?? string.Empty;
        var usePlaceholders = TracepointUsePlaceholders.IsChecked == true;
        if (usePlaceholders && !TracepointMessageTemplate.TryCreate(message, variables.Length, out _, out var error))
        {
            ShowError(error!, TracepointMessageInput);
            return;
        }
        await SaveAsync(new TracepointInfo(message, variables) { UseCapturePlaceholders = usePlaceholders }, TracepointVariablesInput);
    }

    private static string[]? SplitCaptures(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var captures = new List<string>();
        var start = 0;
        char close = '\0';
        for (var index = 0; index < text.Length; index++)
        {
            var current = text[index];
            if (close != '\0')
            {
                if (current == '`' && close is '"' or '}' && index + 1 < text.Length) index++;
                else if (current == close)
                {
                    if (close is '\'' or '"' && index + 1 < text.Length && text[index + 1] == close) index++;
                    else close = '\0';
                }
            }
            else if (current is '\'' or '"') close = current;
            else if (current == '{' && index > 0 && text[index - 1] == '$') close = '}';
            else if (current == ',')
            {
                var capture = text[start..index].Trim();
                if (capture.Length == 0) return null;
                captures.Add(capture);
                start = index + 1;
            }
        }
        var tail = text[start..].Trim();
        if (close != '\0' || tail.Length == 0) return null;
        captures.Add(tail);
        return captures.ToArray();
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
        TracepointUsePlaceholders.IsEnabled = enabled;
        RemoveTracepointButton.IsEnabled = enabled;
        ApplyTracepointButton.IsEnabled = enabled;
        CancelTracepointButton.IsEnabled = enabled;
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
}
