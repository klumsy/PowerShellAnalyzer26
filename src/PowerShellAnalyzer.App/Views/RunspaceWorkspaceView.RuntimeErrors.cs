using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private RuntimeErrorsWindow? _runtimeErrorsWindow;

    private async void OnTranscriptRuntimeErrorsClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ConsoleTranscriptBlockViewModel block } ||
            DataContext is not MainWindowViewModel owner || _trackedRunspace is not { } runspace ||
            !ReferenceEquals(owner.SelectedRunspace, runspace) || !runspace.TranscriptBlocks.Contains(block) ||
            TopLevel.GetTopLevel(this) is not MainWindow main || _runtimeErrorsWindow is not null) return;
        var errors = block.CaptureRuntimeErrors();
        if (errors.Length == 0) return;

        e.Handled = true;
        var window = _runtimeErrorsWindow = new RuntimeErrorsWindow
        {
            DataContext = new RuntimeErrorsViewModel(errors, owner.CreateRuntimeErrorNavigator(runspace, block))
        };
        try
        {
            var target = await window.ShowDialog<WorkspaceSymbolNavigation?>(main);
            if (target is not null)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (main.IsVisible && ReferenceEquals(main.DataContext, owner) && target.IsCurrent(owner))
                    {
                        main.FindControl<DocumentAreaView>("DocumentArea")?.FocusActiveEditor();
                        target.Document.RevealDebuggerCaret();
                    }
                }, DispatcherPriority.Loaded);
            }
        }
        finally { _runtimeErrorsWindow = null; }
    }
}
