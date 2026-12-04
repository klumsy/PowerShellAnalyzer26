using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.Views;

public partial class ComparedFieldValuesWindow : Window
{
    private readonly CapturedOutputComparison.ComparedOutputField? _field;
    private bool _copying;

    public ComparedFieldValuesWindow()
    {
        InitializeComponent();
        Opened += (_, _) => (_field?.After is null ? ComparedFieldBaselineValue : ComparedFieldCurrentValue).Focus();
        AddHandler(KeyDownEvent, OnKeyPressed, RoutingStrategies.Tunnel);
        UpdateCopyButtons();
    }

    internal ComparedFieldValuesWindow(string identity, CapturedOutputComparison.ComparedOutputField field) : this()
    {
        _field = field;
        ComparedFieldContext.Text = identity;
        ComparedFieldPath.Text = field.Name;
        ComparedFieldState.Text = field.State;
        SetSide(ComparedFieldBaselineValue, ComparedFieldBaselineType, field.Before, field.BeforeText);
        SetSide(ComparedFieldCurrentValue, ComparedFieldCurrentType, field.After, field.AfterText);
        UpdateCopyButtons();
    }

    private static void SetSide(TextBox editor, TextBlock type, CapturedOutputScalar? scalar, string display)
    {
        editor.Text = display;
        editor.PlaceholderText = scalar is { Text.Length: 0 } ? "(empty captured text)" : null;
        type.Text = scalar?.TypeName ?? (display == "(not present)" ? "Absent" : "Unavailable");
        ToolTip.SetTip(type, type.Text);
    }

    private void UpdateCopyButtons()
    {
        ComparedFieldCopyPath.IsEnabled = !_copying && _field is not null;
        ComparedFieldCopyBaseline.IsEnabled = !_copying && _field?.Before is not null;
        ComparedFieldCopyCurrent.IsEnabled = !_copying && _field?.After is not null;
    }

    private async void OnCopyPath(object? sender, RoutedEventArgs e) => await CopyAsync(_field?.Name, "field path");
    private async void OnCopyBaseline(object? sender, RoutedEventArgs e) => await CopyAsync(_field?.Before?.Text, "baseline value");
    private async void OnCopyCurrent(object? sender, RoutedEventArgs e) => await CopyAsync(_field?.After?.Text, "current value");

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
}
