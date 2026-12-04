using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private const int HelpFindMaxBlocks = 4096;
    private const int HelpFindMaxCharacters = 1_000_000;
    private const int HelpFindMaxMatches = 4096;
    private HelpFindSession? _helpFind;
    private CancellationTokenSource? _helpFindScan;
    private HelpFindBlock[] _helpFindBlocks = [];
    private HelpFindMatch[] _helpFindMatches = [];
    private bool _helpFindPartial;
    private int _helpFindPosition = -1;

    private void ConfigureHelpFind()
    {
        HelpFindInput.TextChanged += (_, _) => QueueHelpFind();
        HelpSurface.AddHandler(KeyDownEvent, OnHelpFindKeyDown, RoutingStrategies.Tunnel);
        HelpArticleScrollViewer.ScrollChanged += (_, _) =>
        {
            if (HelpFindHighlight.Target is not null) HelpFindHighlight.InvalidateVisual();
        };
        HelpArticleScrollViewer.SizeChanged += (_, _) => HelpFindHighlight.InvalidateVisual();
        DetachedFromVisualTree += (_, _) => CloseHelpFind(restoreFocus: false);
    }

    internal bool TryFocusHelpFind()
    {
        if (!OwnsHelpFindShortcut()) return false;
        if (HelpTopicsFilterBox.IsEffectivelyVisible)
        {
            HelpTopicsFilterBox.Focus(NavigationMethod.Tab);
            HelpTopicsFilterBox.SelectAll();
            return true;
        }
        return OpenHelpFind();
    }

    internal bool TryNavigateHelpFind(bool forward)
    {
        if (_helpFind is not { } find || !OwnsHelpFindShortcut() || !IsCurrentHelpFind(find)) return false;
        MoveHelpFind(forward);
        return true;
    }

    private bool OwnsHelpFindShortcut() => _trackedRunspace?.SelectedWorkspaceTab == RunspaceWorkspaceTab.Help &&
        (HelpSurface.IsKeyboardFocusWithin || HelpTab.IsFocused || ResultTabControl.IsFocused);

    private bool OpenHelpFind()
    {
        if (GetDisplayedHelpArticle() is not { } displayed) return false;
        if (_helpFind is null)
        {
            _helpFind = new(displayed.Runspace, displayed.Article,
                TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control);
            HelpFindBar.IsVisible = true;
        }

        var owner = _helpFind;
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsCurrentHelpFind(owner)) return;
            HelpFindInput.Focus(NavigationMethod.Tab);
            HelpFindInput.SelectAll();
        }, DispatcherPriority.Loaded);
        return true;
    }

    private void OnHelpFindClick(object? sender, RoutedEventArgs e) => OpenHelpFind();
    private void OnHelpFindPreviousClick(object? sender, RoutedEventArgs e) => MoveHelpFind(forward: false);
    private void OnHelpFindNextClick(object? sender, RoutedEventArgs e) => MoveHelpFind(forward: true);
    private void OnHelpFindCloseClick(object? sender, RoutedEventArgs e) => CloseHelpFind(restoreFocus: true);

    private void OnHelpFindKeyDown(object? sender, KeyEventArgs e)
    {
        if (_helpFind is null) return;
        if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None })
        {
            CloseHelpFind(restoreFocus: true);
            e.Handled = true;
        }
        else if (HelpFindInput.IsFocused && e.Key == Key.Enter && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
        {
            MoveHelpFind(e.KeyModifiers == KeyModifiers.None);
            e.Handled = true;
        }
    }

    private bool IsCurrentHelpFind(HelpFindSession find) => ReferenceEquals(find, _helpFind) &&
        GetDisplayedHelpArticle() is { } displayed && ReferenceEquals(displayed.Runspace, find.Runspace) &&
        ReferenceEquals(displayed.Article, find.Article);

    private void QueueHelpFind()
    {
        RetireHelpFindScan();
        if (_helpFind is not { } find || !IsCurrentHelpFind(find) || HelpFindInput.Text is not { } query ||
            string.IsNullOrWhiteSpace(query)) return;
        UpdateHelpFindStatus("Finding...");
        var scan = _helpFindScan = new CancellationTokenSource();
        _ = ScanHelpArticleAsync(find, query, scan);
    }

    private async Task ScanHelpArticleAsync(HelpFindSession find, string query, CancellationTokenSource scan)
    {
        using (scan)
        {
            var token = scan.Token;
            try
            {
                await Task.Delay(100, token);
                if (!IsCurrentHelpFind(find) || !ReferenceEquals(scan, _helpFindScan)) return;
                var blocks = new List<HelpFindBlock>();
                var remaining = HelpFindMaxCharacters;
                var partial = false;
                foreach (var block in HelpArticleBody.GetVisualDescendants().OfType<TextBlock>())
                {
                    if (!block.IsEffectivelyVisible || block.FindAncestorOfType<Button>() is not null ||
                        ReferenceEquals(block.FindAncestorOfType<Expander>(), HelpRawSection) ||
                        ReadHelpFindText(block) is not { Length: > 0 } text)
                        continue;
                    if (blocks.Count >= HelpFindMaxBlocks || remaining <= 0)
                    {
                        partial = true;
                        break;
                    }
                    var length = Math.Min(remaining, text.Length);
                    blocks.Add(new(block, text, length));
                    remaining -= length;
                    if (length < text.Length)
                    {
                        partial = true;
                        break;
                    }
                }
                var inputs = blocks.Select(block => block.Text.AsMemory(0, block.Length)).ToArray();
                var (matches, capped) = await Task.Run(() => FindHelpText(inputs, query, token), token);
                if (!ReferenceEquals(scan, _helpFindScan) || !IsCurrentHelpFind(find) || HelpFindInput.Text != query) return;
                _helpFindBlocks = blocks.ToArray();
                _helpFindMatches = matches;
                _helpFindPartial = partial || capped;
                if (matches.Length > 0) MoveHelpFind(forward: true);
                else UpdateHelpFindStatus(_helpFindPartial ? "No indexed matches" : "No matches");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally
            {
                if (ReferenceEquals(scan, _helpFindScan)) _helpFindScan = null;
            }
        }
    }

    private static string? ReadHelpFindText(TextBlock block) => block.Inlines is { Count: > 0 } inlines
        ? inlines.Text : block.Text;

    private static (HelpFindMatch[] Matches, bool Capped) FindHelpText(ReadOnlyMemory<char>[] inputs, string query,
        CancellationToken token)
    {
        var matches = new List<HelpFindMatch>();
        for (var block = 0; block < inputs.Length; block++)
        {
            var span = inputs[block].Span;
            for (var offset = 0; offset <= span.Length - query.Length;)
            {
                token.ThrowIfCancellationRequested();
                var found = span[offset..].IndexOf(query.AsSpan(), StringComparison.OrdinalIgnoreCase);
                if (found < 0) break;
                if (matches.Count == HelpFindMaxMatches) return (matches.ToArray(), true);
                matches.Add(new(block, offset + found));
                offset += found + query.Length;
            }
        }
        return (matches.ToArray(), false);
    }

    private void MoveHelpFind(bool forward)
    {
        var count = _helpFindMatches.Length;
        if (count == 0 || _helpFind is not { } find || !IsCurrentHelpFind(find) ||
            HelpFindInput.Text is not { Length: > 0 } query)
            return;
        _helpFindPosition = _helpFindPosition < 0 ? (forward ? 0 : count - 1)
            : (_helpFindPosition + (forward ? 1 : count - 1)) % count;
        var match = _helpFindMatches[_helpFindPosition];
        var block = _helpFindBlocks[match.Block];
        if (!block.Control.IsEffectivelyVisible || ReadHelpFindText(block.Control) != block.Text ||
            !RevealHelpFindMatch(find, block.Control, match.Start))
        {
            QueueHelpFind();
            return;
        }

        HelpFindHighlight.SetMatch(block.Control, match.Start, query.Length);
        UpdateHelpFindStatus($"{_helpFindPosition + 1} / {count}{(_helpFindPartial ? "+" : "")}");
    }

    private bool RevealHelpFindMatch(HelpFindSession find, TextBlock text, int start, bool onlyIfHidden = false)
    {
        if (text.TranslatePoint(default, HelpArticleBody) is not { } position) return false;
        var rect = text.TextLayout.HitTestTextPosition(start);
        var lineTop = position.Y + text.Padding.Top + rect.Y;
        var offset = HelpArticleScrollViewer.Offset.Y;
        if (onlyIfHidden && lineTop >= offset && lineTop + rect.Height <= offset + HelpArticleScrollViewer.Viewport.Height)
            return true;
        var context = Math.Min(64, Math.Max(0, HelpArticleScrollViewer.Viewport.Height - rect.Height) / 3);
        ScrollHelpTo(lineTop - context);
        find.Runspace.HelpBrowser.RememberArticleOffset(find.Article, HelpArticleScrollViewer.Offset.Y);
        return true;
    }

    private void UpdateHelpFindViewport(bool resized)
    {
        if (_helpFind is not { } find || HelpFindHighlight.Target is not { } text) return;
        HelpFindHighlight.InvalidateVisual();
        if (!resized) return;
        var start = HelpFindHighlight.Start;
        Dispatcher.UIThread.Post(() =>
        {
            if (IsCurrentHelpFind(find) && ReferenceEquals(text, HelpFindHighlight.Target) && start == HelpFindHighlight.Start)
                RevealHelpFindMatch(find, text, start, onlyIfHidden: true);
        }, DispatcherPriority.Loaded);
    }

    private void UpdateHelpFindStatus(string status)
    {
        HelpFindStatus.Text = status;
        ToolTip.SetTip(HelpFindStatus, _helpFindPartial ? $"{status}. Search is limited to the indexed article text." : status);
        HelpFindPrevious.IsEnabled = HelpFindNext.IsEnabled = _helpFindMatches.Length > 0;
    }

    private void RetireHelpFindScan()
    {
        _helpFindScan?.Cancel();
        _helpFindScan = null;
        _helpFindBlocks = [];
        _helpFindMatches = [];
        _helpFindPosition = -1;
        _helpFindPartial = false;
        HelpFindHighlight.SetMatch(null);
        UpdateHelpFindStatus("");
    }

    private void CloseHelpFind(bool restoreFocus)
    {
        if (_helpFind is not { } find) return;
        _helpFind = null;
        RetireHelpFindScan();
        HelpFindBar.IsVisible = false;
        HelpFindInput.Text = "";
        if (restoreFocus)
        {
            if (find.Origin is { IsEffectivelyVisible: true } origin && origin.Focus(NavigationMethod.Tab)) return;
            HelpArticleScrollViewer.Focus(NavigationMethod.Tab);
        }
    }

    private sealed record HelpFindSession(RunspaceTabViewModel Runspace, HelpContent Article, Control? Origin);
    private sealed record HelpFindBlock(TextBlock Control, string Text, int Length);
    private readonly record struct HelpFindMatch(int Block, int Start);
}
