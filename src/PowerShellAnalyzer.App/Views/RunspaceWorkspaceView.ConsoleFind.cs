using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private static readonly IBrush ConsoleMatchBrush = new SolidColorBrush(Color.Parse("#F1BC60"));
    private static readonly IBrush ConsoleMatchText = new SolidColorBrush(Color.Parse("#1A1410"));
    private readonly DispatcherTimer _consoleFindTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private CancellationTokenSource? _consoleFindScan;
    private ConsoleFindHit[] _consoleFindMatches = [];
    private ConsoleFindHit? _consoleFindHit;
    private SelectableTextBlock? _consoleFindHighlight;
    private bool _consoleFindPartial;
    private int _consoleFindPosition = -1;
    private bool _consoleFindPending;
    private bool _consoleFindPreviousAutoScroll;
    private long _consoleFindReveal;

    private void ConfigureConsoleFind()
    {
        ConsoleFindInput.TextChanged += (_, _) => QueueConsoleFind(reset: true);
        ConsoleFindBar.AddHandler(KeyDownEvent, OnConsoleFindKeyDown, RoutingStrategies.Tunnel);
        _consoleFindTimer.Tick += (_, _) =>
        {
            _consoleFindTimer.Stop();
            if (_consoleFindPending && _consoleFindScan is null && _trackedRunspace is { } runspace &&
                IsCurrentConsoleFind(runspace) && ConsoleFindInput.Text is { Length: > 0 } query)
                _ = ScanConsoleAsync(runspace, query);
        };
        DetachedFromVisualTree += (_, _) => CloseConsoleFind(restoreFocus: false);
    }

    internal bool TryFocusConsoleFind() => ConsoleSurface.IsKeyboardFocusWithin && OpenConsoleFind();

    internal bool OpenConsoleFind()
    {
        if (_trackedRunspace is not { IsRetired: false } owner) return false;
        RevealRunspaceRequested?.Invoke();
        owner.SelectedWorkspaceTab = RunspaceWorkspaceTab.Console;
        if (!ConsoleFindBar.IsVisible)
        {
            _consoleFindPreviousAutoScroll = TranscriptHistoryList.AutoScrollToSelectedItem;
            TranscriptHistoryList.AutoScrollToSelectedItem = false;
        }
        ConsoleFindBar.IsVisible = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (IsCurrentConsoleFind(owner) && ConsoleFindInput.IsEffectivelyVisible)
            {
                ConsoleFindInput.Focus();
                ConsoleFindInput.SelectAll();
            }
        }, DispatcherPriority.Loaded);
        return true;
    }

    internal bool TryNavigateConsoleFind(bool forward)
    {
        if (!ConsoleFindBar.IsVisible || !ConsoleSurface.IsKeyboardFocusWithin) return false;
        MoveConsoleFind(forward);
        return true;
    }

    private void OnConsoleFindKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            CloseConsoleFind(restoreFocus: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && ConsoleFindInput.IsFocused && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
        {
            MoveConsoleFind(e.KeyModifiers == KeyModifiers.None);
            e.Handled = true;
        }
    }

    private void OnConsoleFindPreviousClick(object? sender, RoutedEventArgs e) => MoveConsoleFind(forward: false);
    private void OnConsoleFindNextClick(object? sender, RoutedEventArgs e) => MoveConsoleFind(forward: true);
    private void OnConsoleFindCloseClick(object? sender, RoutedEventArgs e) => CloseConsoleFind(restoreFocus: true);

    private bool IsCurrentConsoleFind(RunspaceTabViewModel owner) =>
        ConsoleFindBar.IsVisible && ReferenceEquals(owner, _trackedRunspace) && !owner.IsRetired &&
        owner.SelectedWorkspaceTab == RunspaceWorkspaceTab.Console;

    private void OnConsoleFindCorpusChanged(NotifyCollectionChangedEventArgs args) =>
        QueueConsoleFind(reset: args.Action != NotifyCollectionChangedAction.Add);

    private void QueueConsoleFind(bool reset = false)
    {
        if (!ConsoleFindBar.IsVisible) return;
        if (reset)
        {
            RetireConsoleFindScan();
            UpdateConsoleFindStatus(string.IsNullOrEmpty(ConsoleFindInput.Text) ? "" : "Finding...");
        }
        if (string.IsNullOrEmpty(ConsoleFindInput.Text)) return;
        _consoleFindPending = true;
        if (_consoleFindScan is null && !_consoleFindTimer.IsEnabled) _consoleFindTimer.Start();
    }

    private async Task ScanConsoleAsync(RunspaceTabViewModel owner, string query)
    {
        _consoleFindPending = false;
        using var request = new CancellationTokenSource();
        _consoleFindScan = request;
        var token = request.Token;
        try
        {
            var capture = ConsoleFindCorpus.Capture(owner);
            var (matches, partial) = await Task.Run(() => capture.Find(query, token), token);
            if (!ReferenceEquals(_consoleFindScan, request) || !IsCurrentConsoleFind(owner) || ConsoleFindInput.Text != query)
                return;
            var prior = _consoleFindHit;
            _consoleFindMatches = matches;
            _consoleFindPartial = partial;
            _consoleFindPosition = prior is null ? -1 : Array.IndexOf(matches, prior);
            if (matches.Length == 0)
            {
                ClearConsoleMatch();
                UpdateConsoleFindStatus(partial ? "No recent hits" : "No matches");
                return;
            }
            if (_consoleFindPosition < 0)
            {
                _consoleFindPosition = matches.Length - 1;
                RevealConsoleMatch(owner, matches[_consoleFindPosition]);
            }
            UpdateConsoleFindCount();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_consoleFindScan, request))
            {
                _consoleFindScan = null;
                if (_consoleFindPending && IsCurrentConsoleFind(owner)) _consoleFindTimer.Start();
            }
        }
    }

    private bool MoveConsoleFind(bool forward)
    {
        var count = _consoleFindMatches.Length;
        if (count == 0 || _trackedRunspace is not { } owner || !IsCurrentConsoleFind(owner)) return false;
        _consoleFindPosition = (_consoleFindPosition + (forward ? 1 : -1) + count) % count;
        RevealConsoleMatch(owner, _consoleFindMatches[_consoleFindPosition]);
        UpdateConsoleFindCount();
        return true;
    }

    private void RevealConsoleMatch(RunspaceTabViewModel owner, ConsoleFindHit hit)
    {
        ClearConsoleMatch();
        if (!owner.TranscriptBlocks.Contains(hit.Block)) return;
        _consoleFindHit = hit;
        var reveal = ++_consoleFindReveal;
        hit.Block.IsExpanded = true;
        owner.SelectTranscriptBlock(hit.Block);
        TranscriptHistoryList.ScrollIntoView(hit.Block);
        Dispatcher.UIThread.Post(() =>
        {
            if (reveal != _consoleFindReveal || !IsCurrentConsoleFind(owner) ||
                TranscriptHistoryList.ContainerFromIndex(owner.TranscriptBlocks.IndexOf(hit.Block)) is not { } container ||
                ConsoleFindInput.Text is not { Length: > 0 } query)
                return;
            var name = hit.Section switch
            {
                ConsoleFindSection.Command => "TranscriptInputText",
                ConsoleFindSection.Prompt => "TranscriptCompletionPrompt",
                _ => "TranscriptOutputText"
            };
            var text = container.GetVisualDescendants().OfType<SelectableTextBlock>().FirstOrDefault(control => control.Name == name);
            var offset = ConsoleFindCorpus.LocateOffset(hit);
            if (text?.Text is not { } rendered || offset < 0 || offset > rendered.Length - query.Length ||
                !rendered.AsSpan(offset, query.Length).Equals(query.AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                QueueConsoleFind(reset: true);
                return;
            }
            text.SelectionBrush = ConsoleMatchBrush;
            text.SelectionForegroundBrush = ConsoleMatchText;
            text.SelectionStart = offset;
            text.SelectionEnd = offset + query.Length;
            _consoleFindHighlight = text;
            var at = text.TextLayout.HitTestTextPosition(offset);
            var context = Math.Min(54, (FindTranscriptScrollViewer()?.Viewport.Height ?? 0) / 4);
            var top = Math.Max(0, at.Y - context);
            var bottom = Math.Min(text.Bounds.Height, at.Bottom + context);
            text.BringIntoView(new Rect(at.X, top, Math.Max(1, at.Width), Math.Max(1, bottom - top)));
        }, DispatcherPriority.Loaded);
    }

    private void UpdateConsoleFindCount() =>
        UpdateConsoleFindStatus($"{_consoleFindPosition + 1} / {_consoleFindMatches.Length}{(_consoleFindPartial ? "+" : "")}");

    private void UpdateConsoleFindStatus(string text)
    {
        ConsoleFindStatus.Text = text;
        ToolTip.SetTip(ConsoleFindStatus, _consoleFindPartial ? $"{text}. Search is limited to recent transcript text." : text);
        ConsoleFindNext.IsEnabled = ConsoleFindPrevious.IsEnabled = _consoleFindMatches.Length > 0;
    }

    private void ClearConsoleMatch()
    {
        _consoleFindReveal++;
        _consoleFindHit = null;
        if (_consoleFindHighlight is { } old) old.SelectionStart = old.SelectionEnd = 0;
        _consoleFindHighlight = null;
    }

    private void RetireConsoleFindScan()
    {
        _consoleFindTimer.Stop();
        _consoleFindPending = false;
        _consoleFindScan?.Cancel();
        _consoleFindScan = null;
        _consoleFindMatches = [];
        _consoleFindPosition = -1;
        _consoleFindPartial = false;
        ClearConsoleMatch();
    }

    private void CloseConsoleFind(bool restoreFocus)
    {
        if (!ConsoleFindBar.IsVisible) return;
        ConsoleFindBar.IsVisible = false;
        TranscriptHistoryList.AutoScrollToSelectedItem = _consoleFindPreviousAutoScroll;
        RetireConsoleFindScan();
        ConsoleFindInput.Text = "";
        UpdateConsoleFindStatus("");
        if (restoreFocus && TranscriptHistoryList.IsEffectivelyVisible) TranscriptHistoryList.Focus();
    }
}
