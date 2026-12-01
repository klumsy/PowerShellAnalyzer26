using Avalonia.Controls;
using Avalonia.Interactivity;

namespace PowerShellAnalyzer.App.Views;

public partial class DebuggerToolView
{
    private async void OnSetDebuggerLocalValueClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not Window window || _owner is not { } owner ||
            owner.SelectedRunspace is not { IsDebuggerStopped: true, IsWatchResumePending: false,
                CurrentDebuggerStop: { } stop, SelectedCallStackFrame: { } frame,
                SelectedDebuggerLocal: { CanSetValue: true } local } runspace)
        {
            return;
        }

        ViewLocalValueButton.Flyout?.Hide();
        var dialog = new DebuggerLocalValueWindow(local, frame,
            (text, token) => owner.SetDebuggerLocalValueAsync(runspace, stop, frame, local, text, token));
        await dialog.ShowDialog(window);
        if (IsEffectivelyVisible && ReferenceEquals(owner.SelectedRunspace, runspace) &&
            ReferenceEquals(runspace.CurrentDebuggerStop, stop) && ReferenceEquals(runspace.SelectedCallStackFrame, frame) &&
            ViewLocalValueButton.IsEffectivelyVisible && ViewLocalValueButton.IsEnabled)
        {
            ViewLocalValueButton.Focus();
        }
    }
}
