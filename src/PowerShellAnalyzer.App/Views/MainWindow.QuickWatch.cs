using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow
{
    private QuickWatchWindow? _quickWatchWindow;
    private QuickWatchPinReveal? _quickWatchPinReveal;

    private sealed record QuickWatchPinReveal(
        MainWindowViewModel Owner, RunspaceTabViewModel Runspace, MainWindowViewModel.WatchContext Context,
        DebuggerWatchEntryViewModel Entry, DocumentTabViewModel? OriginDocument);

    private void OnQuickWatchMenuItemClick(object? sender, RoutedEventArgs e) => ShowQuickWatch(useEditorContext: true);

    private void ShowQuickWatch(bool useEditorContext)
    {
        if (DataContext is not MainWindowViewModel { CanOpenQuickWatch: true } viewModel)
        {
            return;
        }

        if (_quickWatchWindow is { } existing)
        {
            existing.Activate();
            return;
        }

        var originDocument = DocumentArea.ActiveEditorHasFocus() ? viewModel.SelectedDocument : null;
        var expression = useEditorContext ? DocumentArea.GetActiveQuickWatchExpression() : null;
        if (viewModel.OpenQuickWatch(expression) is not { } quickWatch)
        {
            return;
        }

        var window = new QuickWatchWindow { DataContext = quickWatch };
        _quickWatchWindow = window;
        window.Closed += (_, _) =>
        {
            _quickWatchWindow = null;
            // Pin dismisses the view model before its owned window closes.
            var closedByUser = quickWatch.PinnedEntry is not null || ReferenceEquals(viewModel.QuickWatch, quickWatch);
            viewModel.DismissQuickWatch(quickWatch);
            if (quickWatch.PinnedEntry is { } entry)
            {
                ClearQuickWatchPinReveal();
                _quickWatchPinReveal = new(viewModel, quickWatch.Runspace, quickWatch.Context, entry, originDocument);
                quickWatch.Runspace.PropertyChanged += OnQuickWatchPinRunspaceChanged;
                quickWatch.Runspace.PinnedWatchEntries.CollectionChanged += OnQuickWatchPinsChanged;
                PresentQuickWatchPinReveal();
            }
            if (closedByUser && originDocument is not null)
            {
                var focusOnClose = FocusManager?.GetFocusedElement();
                Dispatcher.UIThread.Post(() =>
                {
                    var currentFocus = FocusManager?.GetFocusedElement();
                    if (IsVisible && _quickWatchWindow is null && ReferenceEquals(DataContext, viewModel) &&
                        ReferenceEquals(viewModel.SelectedDocument, originDocument) &&
                        ReferenceEquals(viewModel.SelectedRunspace, quickWatch.Runspace) &&
                        viewModel.CanOpenQuickWatch && quickWatch.Context.IsCurrent(quickWatch.Runspace) &&
                        (currentFocus is null || ReferenceEquals(currentFocus, focusOnClose)))
                    {
                        DocumentArea.FocusActiveEditor();
                    }
                }, DispatcherPriority.Input);
            }
        };
        window.Show(this);
    }

    private void CloseInvalidatedQuickWatch()
    {
        if (_quickWatchWindow is { } window &&
            !ReferenceEquals(window.DataContext, (DataContext as MainWindowViewModel)?.QuickWatch))
        {
            window.Close();
        }
    }

    private bool IsCurrentQuickWatchPin(QuickWatchPinReveal pin) =>
        IsVisible && ReferenceEquals(DataContext, pin.Owner) && ReferenceEquals(pin.Owner.SelectedRunspace, pin.Runspace) &&
        pin.Context.IsCurrent(pin.Runspace) && pin.Entry.IsPinned && pin.Runspace.PinnedWatchEntries.Contains(pin.Entry);

    private bool IsPinnedWatchPaneVisible => InspectorPane.IsVisible && InspectorDebuggerView.IsVisible;

    private void PresentQuickWatchPinReveal()
    {
        if (_quickWatchPinReveal is not { } pin || !IsCurrentQuickWatchPin(pin))
        {
            ClearQuickWatchPinReveal();
            return;
        }

        ShowQuickWatchPinButton.IsVisible = !IsPinnedWatchPaneVisible;
        if (!IsPinnedWatchPaneVisible)
        {
            return;
        }

        // Let a queued Stop/Continue claim the paused context before cosmetic scrolling.
        Dispatcher.UIThread.Post(() => Reveal(afterLayout: false), DispatcherPriority.Background);

        void Reveal(bool afterLayout)
        {
            bool IsPending() => ReferenceEquals(_quickWatchPinReveal, pin) && IsCurrentQuickWatchPin(pin);
            bool CanScroll() => IsPending() && _quickWatchWindow is null && IsPinnedWatchPaneVisible;
            if (!IsPending())
            {
                return;
            }

            if (CanScroll())
            {
                if (InspectorDebuggerView.RevealPinnedWatch(pin.Runspace, pin.Entry, CanScroll))
                {
                    if (IsPending())
                    {
                        ClearQuickWatchPinReveal();
                    }
                    return;
                }
                if (!afterLayout && CanScroll())
                {
                    // The inner list may need a layout pass to realize an offscreen row.
                    Dispatcher.UIThread.Post(() => Reveal(afterLayout: true), DispatcherPriority.ApplicationIdle);
                    return;
                }
            }

            if (IsPending())
            {
                ShowQuickWatchPinButton.IsVisible = true;
            }
        }
    }

    private void OnShowQuickWatchPinClick(object? sender, RoutedEventArgs e)
    {
        if (_quickWatchPinReveal is { } pin && IsCurrentQuickWatchPin(pin))
        {
            if (ShowQuickWatchPinButton.IsFocused && pin.OriginDocument is not null &&
                ReferenceEquals(pin.Owner.SelectedDocument, pin.OriginDocument))
            {
                DocumentArea.FocusActiveEditor();
            }
            ShowDebuggerPane();
            PresentQuickWatchPinReveal();
        }
    }

    private void OnQuickWatchPinRunspaceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RunspaceTabViewModel.WatchContextVersion))
        {
            ClearQuickWatchPinReveal();
        }
    }

    private void OnQuickWatchPinsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_quickWatchPinReveal is { } pin && !IsCurrentQuickWatchPin(pin))
        {
            ClearQuickWatchPinReveal();
        }
    }

    private void ClearQuickWatchPinReveal()
    {
        if (_quickWatchPinReveal is { } pin)
        {
            pin.Runspace.PropertyChanged -= OnQuickWatchPinRunspaceChanged;
            pin.Runspace.PinnedWatchEntries.CollectionChanged -= OnQuickWatchPinsChanged;
            _quickWatchPinReveal = null;
        }
        ShowQuickWatchPinButton.IsVisible = false;
    }
}
