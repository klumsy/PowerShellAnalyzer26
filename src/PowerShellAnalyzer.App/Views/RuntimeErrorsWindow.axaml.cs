using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RuntimeErrorsWindow : Window
{
    private CancellationTokenSource? _navigation;

    public RuntimeErrorsWindow()
    {
        InitializeComponent();
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (!IsVisible) return;
            var item = RuntimeErrorList.SelectedItem;
            (item is null ? RuntimeErrorList : RuntimeErrorList.ContainerFromItem(item) ?? RuntimeErrorList).Focus();
        }, DispatcherPriority.Loaded);
        Closed += (_, _) => _navigation?.Cancel();
        RuntimeErrorList.SelectionChanged += (_, _) => _navigation?.Cancel();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e is not { Key: Key.Escape, KeyModifiers: KeyModifiers.None }) return;
            e.Handled = true;
            Close();
        }, RoutingStrategies.Tunnel);
    }

    private async void OnGoToSourceClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not RuntimeErrorsViewModel { CanGoToSource: true, SelectedError: { } row, Navigate: { } navigate } model ||
            row.Error.Source is not { } source) return;
        using var request = new CancellationTokenSource();
        _navigation = request;
        model.IsNavigating = true;
        model.Status = "Checking source...";
        try
        {
            var target = await navigate(source, IsCurrent, request.Token);
            if (!IsCurrent()) return;
            if (target is not null)
                Close(target);
            else
                model.Status = "The live source changed or is unavailable. The captured line is unchanged.";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (IsCurrent()) model.Status = "The live source could not be read. The captured line is unchanged.";
        }
        finally
        {
            _navigation = null;
            model.IsNavigating = false;
        }

        bool IsCurrent() => IsVisible && !request.IsCancellationRequested && ReferenceEquals(DataContext, model) &&
            ReferenceEquals(model.SelectedError, row);
    }

    private async void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not RuntimeErrorsViewModel { SelectedError: { } row } model || Clipboard is not { } clipboard) return;
        await clipboard.SetTextAsync(row.CopyText);
        if (IsVisible && ReferenceEquals(model.SelectedError, row)) model.Status = "Copied the captured error details.";
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
