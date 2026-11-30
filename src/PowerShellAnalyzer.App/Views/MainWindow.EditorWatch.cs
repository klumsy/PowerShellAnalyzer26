using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    internal void ShowEditorWatch(MainWindowViewModel owner, MainWindowViewModel.EditorWatchTarget target,
        DebuggerWatchEntryViewModel entry)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsCurrent())
            {
                return;
            }

            ShowDebuggerPane();
            Dispatcher.UIThread.Post(() => Reveal(retry: true), DispatcherPriority.Loaded);
        }, DispatcherPriority.Input);

        void Reveal(bool retry)
        {
            if (CanReveal() && !InspectorDebuggerView.RevealWatch(target.Runspace, entry, CanReveal) && retry)
            {
                Dispatcher.UIThread.Post(() => Reveal(retry: false), DispatcherPriority.ApplicationIdle);
            }
        }

        bool IsCurrent() => IsVisible && ReferenceEquals(DataContext, owner) && owner.IsCurrentEditorWatch(target) &&
            target.Runspace.WatchEntries.Contains(entry);

        bool CanReveal() => IsCurrent() && target.Runspace.EditingWatchEntry is null &&
            ReferenceEquals(target.Runspace.SelectedWatchEntry, entry);
    }
}
