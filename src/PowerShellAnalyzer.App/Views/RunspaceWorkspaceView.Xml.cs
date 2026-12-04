using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Folding;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private readonly ConditionalWeakTable<RunspaceTabViewModel, XmlViewportState> _xmlViewports = new();
    private FoldingManager _xmlFolds = null!;
    private RunspaceTabViewModel? _shownXmlOwner;
    private XmlPresentationResult? _shownXml;
    private XmlPresentationResult? _outlineSource;
    private CancellationTokenSource? _xmlQuery;
    private string? _xmlQueryResultText;

    private void ConfigureXmlViewer()
    {
        XmlEditor.SyntaxHighlighting = XmlSyntaxHighlighting.GetDefinition();
        XmlEditor.Options.HighlightCurrentLine = true;
        _xmlFolds = FoldingManager.Install(XmlEditor.TextArea);
        XmlOutlineQuery.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty) RefreshXmlOutline();
        };
        XmlOutlinePane.AddHandler(KeyDownEvent, OnXmlOutlineKeyDown, RoutingStrategies.Tunnel);
    }

    private void SyncXmlSurface()
    {
        var owner = _trackedRunspace;
        var preview = owner?.XmlPreview;
        if (ReferenceEquals(owner, _shownXmlOwner) && ReferenceEquals(preview, _shownXml)) return;

        if (_shownXmlOwner is { } previous && _shownXml is { } old && !ReferenceEquals(previous, owner))
            _xmlViewports.AddOrUpdate(previous, new(old, XmlEditor.CaretOffset,
                _xmlFolds.AllFoldings.Where(fold => fold.IsFolded).Select(fold => fold.StartOffset).ToHashSet()));

        XmlOutlineButton.Flyout?.Hide();
        XmlExportButton.Flyout?.Hide();
        _shownXmlOwner = owner;
        _shownXml = preview;
        _xmlFolds.Clear();
        XmlEditor.Text = preview?.Text ?? "";
        XmlEditor.Select(0, 0);
        XmlEditor.CaretOffset = 0;
        XmlViewportState? saved = owner is not null && _xmlViewports.TryGetValue(owner, out var state) &&
            ReferenceEquals(state.Preview, preview) ? state : null;

        if (preview is not null)
        {
            _xmlFolds.UpdateFoldings(preview.Elements.Where(element => element.CanFold).Select(element =>
                new NewFolding(element.Start, element.End) { Name = $"<{element.Name}> ... </{element.Name}>" }), -1);
            foreach (var fold in _xmlFolds.AllFoldings)
                fold.IsFolded = saved?.Collapsed.Contains(fold.StartOffset) == true;
        }
        XmlOutlineButton.IsEnabled = preview?.Elements.Count > 0;
        XmlExportButton.IsEnabled = preview?.Text.Length > 0;
        XmlSaveDocument.IsEnabled = preview?.IsWellFormed == true;
        XmlCollapseAll.IsEnabled = XmlExpandAll.IsEnabled = _xmlFolds.AllFoldings.Any();
        if (saved is not null)
        {
            var offset = Math.Clamp(saved.Caret, 0, XmlEditor.Document.TextLength);
            XmlEditor.CaretOffset = offset;
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_shownXmlOwner, owner) && ReferenceEquals(_shownXml, preview) &&
                    XmlEditor.IsEffectivelyVisible && XmlEditor.CaretOffset == offset)
                    XmlEditor.TextArea.Caret.BringCaretToView();
            }, DispatcherPriority.Loaded);
        }
    }

    private void OnXmlOutlineOpened(object? sender, EventArgs e)
    {
        _outlineSource = _shownXml;
        XmlXPathMode.IsChecked = false;
        XmlXPathMode.IsEnabled = XmlElementQuery.IsAvailable(_outlineSource);
        XmlOutlineQuery.Text = "";
        RefreshXmlOutline();
        XmlOutlineQuery.Focus();
        var source = _outlineSource;
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_outlineSource, source) && source is not null && XmlOutlineButton.Flyout is Flyout { IsOpen: true } &&
                !XmlOutlineQuery.IsFocused) XmlOutlineQuery.Focus();
        }, DispatcherPriority.Loaded);
    }

    private void OnXmlOutlineClosed(object? sender, EventArgs e)
    {
        _outlineSource = null;
        ResetXPathResults();
    }

    private bool IsXPathMode => XmlXPathMode.IsChecked == true;

    private void OnXmlXPathModeClick(object? sender, RoutedEventArgs e)
    {
        XmlOutlineQuery.Text = "";
        RefreshXmlOutline();
        XmlOutlineQuery.Focus();
    }

    private void RefreshXmlOutline()
    {
        if (_outlineSource is not { } source) return;
        ResetXPathResults();
        XmlXPathRun.IsVisible = IsXPathMode;
        XmlOutlineQuery.PlaceholderText = IsXPathMode ? "e.g. //item[@state='ready']" : "Find name, path, or ID";
        if (IsXPathMode)
        {
            XmlXPathRun.IsEnabled = XmlElementQuery.IsAvailable(source) && !string.IsNullOrWhiteSpace(XmlOutlineQuery.Text);
            XmlOutlineStatus.Text = "Enter an XPath and choose Run.";
        }
        else FilterXmlOutline();
    }

    private void ResetXPathResults()
    {
        var request = _xmlQuery;
        _xmlQuery = null;
        request?.Cancel();
        _xmlQueryResultText = null;
        XmlOutlineList.ItemsSource = null;
        XmlXPathNamespaces.Text = string.Empty;
        XmlXPathNamespaces.IsVisible = false;
        XmlGo.IsEnabled = false;
        SyncElementTransferActions();
    }

    private async void OnXmlXPathRunClick(object? sender, RoutedEventArgs e) => await RunXmlXPathAsync();

    private async Task RunXmlXPathAsync()
    {
        if (!IsXPathMode || _xmlQuery is not null || _outlineSource is not { } source ||
            !XmlElementQuery.IsAvailable(source) || string.IsNullOrWhiteSpace(XmlOutlineQuery.Text)) return;

        var query = XmlOutlineQuery.Text;
        ResetXPathResults();
        using var request = new CancellationTokenSource();
        _xmlQuery = request;
        XmlXPathRun.IsEnabled = false;
        XmlOutlineStatus.Text = "Finding XML elements...";
        try
        {
            var result = await Task.Run(() => XmlElementQuery.Find(source, query, request.Token), request.Token);
            if (!ReferenceEquals(_xmlQuery, request) || request.IsCancellationRequested || !ReferenceEquals(_outlineSource, source) ||
                !ReferenceEquals(_shownXml, source) || !ReferenceEquals(_trackedRunspace, _shownXmlOwner) ||
                _trackedRunspace?.SelectedWorkspaceTab != RunspaceWorkspaceTab.Xml || XmlOutlineQuery.Text != query) return;

            _xmlQueryResultText = result.Error is null ? query : null;
            XmlXPathNamespaces.Text = result.NamespaceHint;
            XmlXPathNamespaces.IsVisible = !string.IsNullOrEmpty(result.NamespaceHint);
            XmlOutlineList.ItemsSource = result.Matches;
            XmlOutlineList.SelectedIndex = result.Matches.Count > 0 ? 0 : -1;
            XmlGo.IsEnabled = result.Matches.Count > 0;
            XmlOutlineStatus.Text = result.Error ?? (result.Matches.Count == 0 ? "No XPath matches"
                : $"{result.Matches.Count:N0}{(result.IsLimited ? "+" : "")} XPath matches");
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_xmlQuery, request))
            {
                _xmlQuery = null;
                XmlXPathRun.IsEnabled = true;
            }
        }
    }

    private void FilterXmlOutline()
    {
        if (_outlineSource is not { } source) return;
        var query = XmlOutlineQuery.Text?.Trim();
        var rows = string.IsNullOrEmpty(query) ? source.Elements : source.Elements.Where(element =>
            element.Path.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            element.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            element.Key?.Contains(query, StringComparison.OrdinalIgnoreCase) == true).ToArray();
        XmlOutlineList.ItemsSource = rows;
        XmlOutlineList.SelectedIndex = rows.Count > 0 ? 0 : -1;
        XmlOutlineStatus.Text = rows.Count == 0 ? "No indexed elements match"
            : $"{rows.Count:N0}{(source.IsOutlineLimited ? "+" : "")} matching elements";
        XmlGo.IsEnabled = rows.Count > 0;
    }

    private async void OnXmlOutlineKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            XmlOutlineButton.Flyout?.Hide();
            XmlOutlineButton.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && (XmlOutlineQuery.IsFocused || XmlOutlineList.IsKeyboardFocusWithin))
        {
            e.Handled = true;
            if (IsXPathMode && !HasCurrentXPathResult()) await RunXmlXPathAsync();
            else GoToXmlElement();
        }
        else if (XmlOutlineQuery.IsFocused && e.Key is Key.Up or Key.Down && XmlOutlineList.ItemCount > 0)
        {
            XmlOutlineList.SelectedIndex = Math.Clamp(XmlOutlineList.SelectedIndex + (e.Key == Key.Down ? 1 : -1),
                0, XmlOutlineList.ItemCount - 1);
            XmlOutlineList.ScrollIntoView(XmlOutlineList.SelectedIndex);
            e.Handled = true;
        }
    }

    private void OnXmlGoClick(object? sender, RoutedEventArgs e) => GoToXmlElement();

    private void OnXmlOutlineDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control control && control.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null)
            GoToXmlElement();
    }

    private void GoToXmlElement()
    {
        if (_outlineSource is not { } source || !ReferenceEquals(source, _shownXml) ||
            !ReferenceEquals(_trackedRunspace, _shownXmlOwner) || _trackedRunspace?.SelectedWorkspaceTab != RunspaceWorkspaceTab.Xml ||
            IsXPathMode && !HasCurrentXPathResult() ||
            XmlOutlineList.SelectedItem is not XmlElementSpan element || element.Start >= XmlEditor.Document.TextLength)
            return;
        XmlOutlineButton.Flyout?.Hide();
        foreach (var fold in _xmlFolds.GetFoldingsContaining(element.Start))
            if (element.Start < fold.EndOffset) fold.IsFolded = false;
        XmlEditor.CaretOffset = element.Start;
        XmlEditor.Select(element.Start, element.Name.Length + 1);
        XmlEditor.ScrollToLine(element.Line);
        XmlEditor.TextArea.Caret.BringCaretToView();
        XmlEditor.TextArea.Focus();
    }

    private bool HasCurrentXPathResult() => _xmlQueryResultText is not null && _xmlQueryResultText == XmlOutlineQuery.Text;

    private void OnXmlCollapseAllClick(object? sender, RoutedEventArgs e)
    {
        XmlEditor.CaretOffset = 0;
        XmlEditor.Select(0, 0);
        foreach (var fold in _xmlFolds.AllFoldings) fold.IsFolded = true;
        XmlEditor.ScrollToLine(1);
    }

    private void OnXmlExpandAllClick(object? sender, RoutedEventArgs e)
    {
        foreach (var fold in _xmlFolds.AllFoldings) fold.IsFolded = false;
    }

    private sealed record XmlViewportState(XmlPresentationResult Preview, int Caret, HashSet<int> Collapsed);
}
