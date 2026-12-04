using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.Views;

public partial class ComparedFieldValuesWindow : Window
{
    private readonly string? _path;
    private readonly Side _baseline;
    private readonly Side _current;
    private readonly OutputHistoryComparisonViewModel.SnapshotInspection? _baselineLocation;
    private readonly OutputHistoryComparisonViewModel.SnapshotInspection? _currentLocation;
    private bool _copying;
    private bool _revealing;

    public ComparedFieldValuesWindow()
    {
        InitializeComponent();
        Opened += (_, _) => (_current.CopyText is null && _baseline.CopyText is not null
            ? ComparedFieldBaselineValue : ComparedFieldCurrentValue).Focus();
        AddHandler(KeyDownEvent, OnKeyPressed, RoutingStrategies.Tunnel);
        UpdateCopyButtons();
    }

    internal ComparedFieldValuesWindow(string identity, CapturedOutputComparison.ComparedOutputField field,
        OutputHistoryComparisonViewModel.SnapshotInspection? baselineLocation = null,
        OutputHistoryComparisonViewModel.SnapshotInspection? currentLocation = null) : this(identity,
        field.Name, field.State, Describe(field.Before, field.BeforeText, field.Difference == CapturedOutputComparison.Status.Added),
        Describe(field.After, field.AfterText, field.Difference == CapturedOutputComparison.Status.Removed))
    {
        _baselineLocation = baselineLocation;
        _currentLocation = currentLocation;
        ComparedFieldRevealBaseline.IsVisible = baselineLocation is not null;
        ComparedFieldRevealCurrent.IsVisible = currentLocation is not null;
    }

    internal ComparedFieldValuesWindow(string identity, CapturedPropertyComparison.Row field) : this(identity,
        field.Path, field.Status, Describe(field.BaselineScalar, field.BaselineValue, field.BaselineAbsent, field.BaselineType),
        Describe(field.CurrentScalar, field.CurrentValue, field.CurrentAbsent, field.CurrentType))
    {
    }

    private ComparedFieldValuesWindow(string identity, string path, string state, Side baseline, Side current) : this()
    {
        _path = path;
        _baseline = baseline;
        _current = current;
        ComparedFieldContext.Text = identity;
        ComparedFieldPath.Text = path;
        ComparedFieldState.Text = state;
        SetSide(ComparedFieldBaselineValue, ComparedFieldBaselineType, baseline);
        SetSide(ComparedFieldCurrentValue, ComparedFieldCurrentType, current);
        UpdateCopyButtons();
    }

    private static Side Describe(CapturedOutputScalar? scalar, string display, bool absent, string? previewType = null) =>
        scalar is not null ? new(scalar.Text, scalar.TypeName, scalar.Text) :
            new(display, absent ? "Absent" : previewType is null ? "Unavailable" : $"{previewType} (preview only)", null);

    private static void SetSide(TextBox editor, TextBlock type, Side side)
    {
        editor.Text = side.Display;
        editor.PlaceholderText = side.CopyText is "" ? "(empty captured text)" : null;
        type.Text = side.Type;
        ToolTip.SetTip(type, type.Text);
    }

    private void UpdateCopyButtons()
    {
        ComparedFieldCopyPath.IsEnabled = !_copying && _path is not null;
        ComparedFieldCopyBaseline.IsEnabled = !_copying && _baseline.CopyText is not null;
        ComparedFieldCopyCurrent.IsEnabled = !_copying && _current.CopyText is not null;
    }

    private async void OnCopyPath(object? sender, RoutedEventArgs e) => await CopyAsync(_path, "field path");
    private async void OnCopyBaseline(object? sender, RoutedEventArgs e) => await CopyAsync(_baseline.CopyText, "baseline value");
    private async void OnCopyCurrent(object? sender, RoutedEventArgs e) => await CopyAsync(_current.CopyText, "current value");

    private async void OnRevealBaseline(object? sender, RoutedEventArgs e) => await RevealAsync(_baselineLocation, ComparedFieldRevealBaseline);
    private async void OnRevealCurrent(object? sender, RoutedEventArgs e) => await RevealAsync(_currentLocation, ComparedFieldRevealCurrent);

    private async Task RevealAsync(OutputHistoryComparisonViewModel.SnapshotInspection? location, Button origin)
    {
        if (_revealing || !IsVisible || location is null) return;
        _revealing = true;
        try { await KeyboardDialog.ShowAsync<object?>(this, new ResultsSnapshotWindow(location)); }
        finally
        {
            _revealing = false;
            if (IsVisible) origin.Focus();
        }
    }

    private async Task CopyAsync(string? text, string label)
    {
        if (_copying || text is null || !IsVisible) return;
        if (Clipboard is not { } clipboard)
        {
            ComparedFieldNotice.Text = "Clipboard unavailable.";
            return;
        }
        _copying = true;
        UpdateCopyButtons();
        try
        {
            await clipboard.SetTextAsync(text);
            await clipboard.FlushAsync();
            if (IsVisible) ComparedFieldNotice.Text = $"Copied {label}.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            if (IsVisible) ComparedFieldNotice.Text = $"Could not copy {label}. {error.Message}";
        }
        finally
        {
            _copying = false;
            if (IsVisible) UpdateCopyButtons();
        }
    }

    private void OnKeyPressed(object? sender, KeyEventArgs e)
    {
        if (e is not { Key: Key.Escape, KeyModifiers: KeyModifiers.None }) return;
        e.Handled = true;
        Close();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    private readonly record struct Side(string Display, string Type, string? CopyText);
}
