using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class ResultPropertiesWindow : Window
{
    private const string EditHint = "Changes the selected objects only. No expressions are evaluated.";
    private readonly Func<ResultSharedProperty, string, Task<ResultPropertyApplyResult>>? _apply;
    private bool _loadingLiteral;
    private bool _edited;
    private bool _working;
    private bool _retired;

    public ResultPropertiesWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            if (DataContext is ResultPropertyReview review && review.Properties.Count > 0)
            {
                SharedPropertiesGrid.SelectedIndex = 0;
                SharedPropertiesGrid.Focus(NavigationMethod.Tab);
            }
            else CloseResultProperties.Focus(NavigationMethod.Tab);
        };
        Closing += (_, e) => e.Cancel = _working;
        AddHandler(KeyDownEvent, OnReviewKeyDown, RoutingStrategies.Tunnel);
    }

    internal ResultPropertiesWindow(ResultPropertyReview review, Func<ResultSharedProperty, string, Task<ResultPropertyApplyResult>> apply)
        : this()
    {
        _apply = apply;
        Height = Math.Clamp(260 + review.Properties.Count * 25, 345, 560);
        DataContext = review;
        OutputCoverage.Text = $"{review.OutputCount:N0} rows selected";
        ObjectCoverage.Text = $"{review.ObjectCount:N0} distinct objects";
        ApplyResultProperties.Content = $"Apply to {review.ObjectCount:N0}";
        NoCommonProperties.IsVisible = review.Properties.Count == 0;
    }

    internal void Retire()
    {
        if (_retired) return;
        _retired = true;
        ResultPropertyNotice.Text = "The selection or its values changed. Close and reopen this review.";
        UpdateButtons();
    }

    private ResultSharedProperty? SelectedProperty => SharedPropertiesGrid.SelectedItem as ResultSharedProperty;

    private void OnPropertySelected(object? sender, SelectionChangedEventArgs e)
    {
        if (SharedPropertyLiteral is null || _retired || _working) return;
        var selected = SelectedProperty;
        _loadingLiteral = true;
        SharedPropertyLiteral.Text = selected?.InitialText;
        SharedPropertyLiteral.PlaceholderText = selected?.TypeName switch
        {
            "DateTime" or "DateTimeOffset" => "ISO 8601 round-trip date and time",
            "TimeSpan" => "Duration, e.g. 00:05:00",
            "Boolean" => "true or false",
            _ => "New literal value"
        };
        _loadingLiteral = false;
        _edited = false;
        SharedPropertyLabel.Text = selected switch
        {
            { CanEdit: true } property => $"New value for {property.Name} ({property.TypeName})",
            { } property => $"{property.Name} is read-only for this selection",
            _ => "Select a stored property to edit"
        };
        ResultPropertyNotice.Text = selected?.CanEdit == true
            ? EditHint
            : "Only stored scalar notes with matching types can be edited.";
        UpdateButtons();
    }

    private void OnLiteralChanged(object? sender, TextChangingEventArgs e)
    {
        if (_loadingLiteral || _retired || !SharedPropertyLiteral.IsFocused) return;
        _edited = true;
        ResultPropertyNotice.Text = EditHint;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var edit = _apply is not null && !_working && !_retired && SelectedProperty?.CanEdit == true;
        SharedPropertyLiteral.IsEnabled = edit;
        ApplyResultProperties.IsEnabled = edit && _edited;
        SharedPropertiesGrid.IsEnabled = CloseResultProperties.IsEnabled = !_working;
    }

    private async Task ApplyAsync()
    {
        if (!ApplyResultProperties.IsEnabled || _apply is null || SelectedProperty is not { CanEdit: true } selected) return;
        _working = true;
        UpdateButtons();
        var close = false;
        try
        {
            var result = await _apply(selected, SharedPropertyLiteral.Text ?? string.Empty);
            if (result.IsRetired) Retire();
            if (result.Error is { } error) ResultPropertyNotice.Text = error;
            else close = true;
        }
        catch (OperationCanceledException) { Retire(); }
        catch (InvalidOperationException error) { ResultPropertyNotice.Text = $"Could not apply the change. {error.Message}"; }
        finally
        {
            _working = false;
            UpdateButtons();
            if (close) Close(true);
            else if (!_retired) SharedPropertyLiteral.Focus(NavigationMethod.Tab);
        }
    }

    private async void OnApplyClick(object? sender, RoutedEventArgs e) => await ApplyAsync();
    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private async void OnReviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None })
        {
            e.Handled = true;
            if (!_working) Close();
        }
        else if (e is { Key: Key.Enter, KeyModifiers: KeyModifiers.Control or KeyModifiers.Meta })
        {
            e.Handled = true;
            await ApplyAsync();
        }
    }
}
