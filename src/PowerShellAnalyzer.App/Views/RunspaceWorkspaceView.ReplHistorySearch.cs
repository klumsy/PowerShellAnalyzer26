using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private ReplHistoryScope? _replHistory;
    private TopLevel? _replRecallKeyRoot;

    private void ConfigureReplHistorySearch()
    {
        QuickHistorySearch.AddHandler(KeyDownEvent, OnQuickHistoryKeyDown, RoutingStrategies.Tunnel);
        QuickHistorySearch.AddHandler(LostFocusEvent, (_, _) =>
        {
            var scope = _replHistory;
            if (scope is not null) Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_replHistory, scope) && !QuickHistorySearch.IsKeyboardFocusWithin)
                    CloseQuickCommandHistory(restoreFocus: false);
            }, DispatcherPriority.Input);
        });
        QuickHistorySearch.DetachedFromVisualTree += (_, _) =>
        {
            CloseQuickCommandHistory(restoreFocus: false);
            ReleaseRecallEnter();
        };
    }

    internal bool CanSearchQuickCommandHistory => _trackedRunspace is
        { IsRetired: false, IsBusy: false, IsDebuggerStopped: false, IsStartingProfile: false, PendingHostPrompt: null };

    internal bool OpenQuickCommandHistory()
    {
        if (!CanSearchQuickCommandHistory || _viewModel is not { } owner || _trackedRunspace is not { } runspace) return false;
        if (_replHistory is not null) return QuickHistoryQuery.Focus();

        RevealRunspaceRequested?.Invoke();
        DismissCommandEntryAssist();
        var archive = owner.SavedHistory;
        var search = new ReplHistorySearchViewModel(runspace.CaptureCommandHistory(),
            owner.CanManageSavedCommandHistory && archive.Enabled ? archive.Commands : []);
        _replHistory = new(owner, runspace, runspace.CommandTextRevision,
            CommandBox.CaretIndex, CommandBox.SelectionStart, CommandBox.SelectionEnd, search);
        QuickHistoryQuery.Text = string.Empty;
        RenderQuickHistoryMatch();
        QuickHistorySearch.IsVisible = true;
        if (QuickHistoryQuery.Focus()) return true;
        CloseQuickCommandHistory(restoreFocus: true);
        return false;
    }

    private bool IsCurrentQuickCommandHistory(ReplHistoryScope scope) =>
        ReferenceEquals(_replHistory, scope) && ReferenceEquals(_viewModel, scope.Owner) &&
        ReferenceEquals(_trackedRunspace, scope.Runspace) && ReferenceEquals(scope.Owner.SelectedRunspace, scope.Runspace) &&
        CanSearchQuickCommandHistory && scope.DraftRevision == scope.Runspace.CommandTextRevision;

    private void CloseQuickCommandHistory(bool restoreFocus)
    {
        if (_replHistory is not { } scope) return;
        var restoreSelection = restoreFocus && IsCurrentQuickCommandHistory(scope);
        _replHistory = null;
        QuickHistorySearch.IsVisible = false;
        QuickHistoryQuery.Text = string.Empty;
        QuickHistoryPreview.Text = string.Empty;
        QuickHistorySource.Text = string.Empty;
        QuickHistoryPosition.Text = string.Empty;
        if (!restoreFocus || !ReferenceEquals(_trackedRunspace, scope.Runspace)) return;
        FocusRecalledCommand();
        if (restoreSelection)
        {
            CommandBox.SelectionStart = scope.SelectionStart;
            CommandBox.SelectionEnd = scope.SelectionEnd;
            CommandBox.CaretIndex = scope.Caret;
        }
    }

    internal bool TryRouteQuickHistoryShortcut()
    {
        if (_replHistory is not null && QuickHistorySearch.IsKeyboardFocusWithin)
        {
            MoveQuickHistory(1);
            return true;
        }
        if (!CommandBox.IsKeyboardFocusWithin) return false;
        OpenQuickCommandHistory();
        return true;
    }

    private void OnQuickHistoryKeyDown(object? sender, KeyEventArgs e)
    {
        if (_replHistory is not { } scope) return;
        if (e is { Key: Key.Up, KeyModifiers: KeyModifiers.None })
        {
            MoveQuickHistory(1);
            e.Handled = true;
        }
        else if (e is { Key: Key.Down, KeyModifiers: KeyModifiers.None } || e.Key == Key.R &&
            e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Shift) or (KeyModifiers.Meta | KeyModifiers.Shift))
        {
            MoveQuickHistory(-1);
            e.Handled = true;
        }
        else if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None })
        {
            CloseQuickCommandHistory(restoreFocus: true);
            e.Handled = true;
        }
        else if (e is { Key: Key.Enter, KeyModifiers: KeyModifiers.None })
        {
            if (QuickHistoryCancelButton.IsFocused) Act(() => CloseQuickCommandHistory(restoreFocus: true));
            else if (QuickHistoryOlderButton.IsFocused) Act(() => FocusAndMoveQuickHistory(1));
            else if (QuickHistoryNewerButton.IsFocused) Act(() => FocusAndMoveQuickHistory(-1));
            else if (scope.Search.Selected is not null) Act(RecallQuickHistory);
            e.Handled = true;

            void Act(Action action)
            {
                if (TopLevel.GetTopLevel(this) is { } root && _replRecallKeyRoot is null)
                {
                    _replRecallKeyRoot = root;
                    root.AddHandler(KeyDownEvent, OnRecallEnterDown, RoutingStrategies.Tunnel);
                    root.AddHandler(KeyUpEvent, OnRecallEnterUp, RoutingStrategies.Tunnel, handledEventsToo: true);
                    if (root is Window window) window.Deactivated += OnRecallWindowDeactivated;
                }
                action();
            }
        }
    }

    private void OnRecallEnterDown(object? sender, KeyEventArgs e)
    {
        // A repeated key-down must not become a second action after focus moves.
        if (e.Key == Key.Enter) e.Handled = true;
    }

    private void OnRecallEnterUp(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) ReleaseRecallEnter();
    }

    private void OnRecallWindowDeactivated(object? sender, EventArgs e) => ReleaseRecallEnter();

    private void ReleaseRecallEnter()
    {
        if (_replRecallKeyRoot is not { } root) return;
        _replRecallKeyRoot = null;
        root.RemoveHandler(KeyDownEvent, OnRecallEnterDown);
        root.RemoveHandler(KeyUpEvent, OnRecallEnterUp);
        if (root is Window window) window.Deactivated -= OnRecallWindowDeactivated;
    }

    private void OnQuickHistoryQueryChanged(object? sender, TextChangingEventArgs e)
    {
        if (_replHistory is not { } scope) return;
        scope.Search.Find(QuickHistoryQuery.Text ?? string.Empty);
        RenderQuickHistoryMatch();
    }

    private void MoveQuickHistory(int direction)
    {
        if (_replHistory is not { } scope) return;
        scope.Search.Move(direction);
        RenderQuickHistoryMatch();
    }

    private void RenderQuickHistoryMatch()
    {
        if (_replHistory is not { } scope) return;
        QuickHistoryPreview.Text = scope.Search.Preview;
        QuickHistoryPosition.Text = scope.Search.Position;
        QuickHistorySource.Text = scope.Search.Selected?.SourceLabel;
        QuickHistoryRecallButton.IsEnabled = scope.Search.Selected is not null;
        QuickHistoryOlderButton.IsEnabled = scope.Search.HasOlderMatch;
        QuickHistoryNewerButton.IsEnabled = scope.Search.HasNewerMatch;
    }

    private void OnQuickHistoryOlder(object? sender, RoutedEventArgs e) => FocusAndMoveQuickHistory(1);

    private void OnQuickHistoryNewer(object? sender, RoutedEventArgs e) => FocusAndMoveQuickHistory(-1);

    private void FocusAndMoveQuickHistory(int direction)
    {
        QuickHistoryQuery.Focus();
        MoveQuickHistory(direction);
    }

    private void OnQuickHistoryRecall(object? sender, RoutedEventArgs e) => RecallQuickHistory();

    private void OnQuickHistoryCancel(object? sender, RoutedEventArgs e) => CloseQuickCommandHistory(restoreFocus: true);

    private void RecallQuickHistory()
    {
        if (_replHistory is not { } scope || scope.Search.Selected is not { } entry) return;
        if (!IsCurrentQuickCommandHistory(scope))
        {
            CloseQuickCommandHistory(restoreFocus: false);
            return;
        }
        CloseQuickCommandHistory(restoreFocus: false);
        if (!(entry.Saved is { } saved ? scope.Owner.TryRecallSavedCommand(scope.Runspace, saved) : scope.Runspace.TryRecallCommand(entry)))
            scope.Owner.StatusText = "That command is no longer in history. Open Quick Command History again.";
        FocusRecalledCommand();
    }

    private sealed record ReplHistoryScope(MainWindowViewModel Owner, RunspaceTabViewModel Runspace,
        long DraftRevision, int Caret, int SelectionStart, int SelectionEnd, ReplHistorySearchViewModel Search);
}
