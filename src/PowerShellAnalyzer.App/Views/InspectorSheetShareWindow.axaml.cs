using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.Views;

public partial class InspectorSheetShareWindow : Window
{
    private readonly Func<Window, CancellationToken, Task<string?>>? _save;
    private readonly CancellationToken _lifetime;
    private bool _working;
    internal bool IsShareOperationRunning => _working;

    public InspectorSheetShareWindow()
    {
        InitializeComponent();
        Opened += (_, _) => ShareClose.Focus(NavigationMethod.Tab);
        AddHandler(KeyDownEvent, OnShareKeyDown, RoutingStrategies.Tunnel);
    }

    internal InspectorSheetShareWindow(InspectorSheetShare report, Func<Window, CancellationToken, Task<string?>> save,
        CancellationToken lifetime) : this()
    {
        DataContext = report;
        _save = save;
        _lifetime = lifetime;
    }

    internal void Retire()
    {
        ShareCopy.IsEnabled = ShareSave.IsEnabled = false;
        ShareNotice.Text = "Properties changed. Close this preview and share again.";
    }

    private async void OnCopyClick(object? sender, RoutedEventArgs e) => await RunAsync(CopyAsync);
    private async void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        if (_save is not null) await RunAsync(token => _save(this, token));
    }

    private async Task<string?> CopyAsync(CancellationToken token)
    {
        if (DataContext is not InspectorSheetShare report || Clipboard is not { } clipboard) return "Clipboard unavailable.";
        var text = await Task.Run(() =>
        {
            using var writer = new StringWriter(CultureInfo.InvariantCulture);
            ResultsCsvWriter.WriteTabSeparated(writer, InspectorSheetShare.Columns, report.ToTableRows(), token);
            return writer.ToString();
        }, token);
        if (!IsVisible || token.IsCancellationRequested) return null;
        await clipboard.SetTextAsync(text);
        await clipboard.FlushAsync();
        return $"Copied {report.Rows.Count:N0} property rows.";
    }

    private async Task RunAsync(Func<CancellationToken, Task<string?>> action)
    {
        if (!IsVisible || _working || _lifetime.IsCancellationRequested) return;
        _working = true;
        ShareSave.IsEnabled = ShareCopy.IsEnabled = false;
        try
        {
            if (await action(_lifetime) is { } notice && IsVisible && !_lifetime.IsCancellationRequested)
                ShareNotice.Text = notice;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or
            ArgumentException or InvalidOperationException)
        {
            if (IsVisible && !_lifetime.IsCancellationRequested) ShareNotice.Text = $"Could not share the properties. {error.Message}";
        }
        finally
        {
            _working = false;
            if (IsVisible && !_lifetime.IsCancellationRequested) ShareSave.IsEnabled = ShareCopy.IsEnabled = true;
        }
    }

    private async void OnShareKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None })
        {
            e.Handled = true;
            Close();
        }
        else if (e is { Key: Key.C, KeyModifiers: KeyModifiers.Control or KeyModifiers.Meta } && SharePropertyGrid.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            await RunAsync(CopyAsync);
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
