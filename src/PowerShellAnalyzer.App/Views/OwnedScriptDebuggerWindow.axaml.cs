using Avalonia.Controls;
using Avalonia.Interactivity;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class OwnedScriptDebuggerWindow : Window
{
    private bool _allowClose;

    public OwnedScriptDebuggerWindow() => InitializeComponent();

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (!_allowClose && e.CloseReason == WindowCloseReason.WindowClosing)
        {
            e.Cancel = true;
            Hide();
        }
    }

    internal void ClosePermanently()
    {
        _allowClose = true;
        Close();
    }

    private void OnLaunchClick(object? sender, RoutedEventArgs e) => (DataContext as OwnedScriptDebuggerViewModel)?.Launch();
    private void OnApproveConditionsClick(object? sender, RoutedEventArgs e) => (DataContext as OwnedScriptDebuggerViewModel)?.DecideConditionReview(true);
    private void OnCancelConditionsClick(object? sender, RoutedEventArgs e) => (DataContext as OwnedScriptDebuggerViewModel)?.DecideConditionReview(false);
    private void OnHideClick(object? sender, RoutedEventArgs e) => Hide();

    private async void OnContinueClick(object? sender, RoutedEventArgs e) => await ResumeAsync(DebugResumeActionKind.Continue);
    private async void OnStepIntoClick(object? sender, RoutedEventArgs e) => await ResumeAsync(DebugResumeActionKind.StepInto);
    private async void OnStepOverClick(object? sender, RoutedEventArgs e) => await ResumeAsync(DebugResumeActionKind.StepOver);
    private async void OnStepOutClick(object? sender, RoutedEventArgs e) => await ResumeAsync(DebugResumeActionKind.StepOut);
    private async void OnStopClick(object? sender, RoutedEventArgs e) => await ResumeAsync(DebugResumeActionKind.Stop);
    private async void OnDetachClick(object? sender, RoutedEventArgs e) =>
        await ((DataContext as OwnedScriptDebuggerViewModel)?.DetachAsync() ?? Task.CompletedTask);

    private Task ResumeAsync(DebugResumeActionKind action) =>
        (DataContext as OwnedScriptDebuggerViewModel)?.ResumeAsync(action) ?? Task.CompletedTask;
}
