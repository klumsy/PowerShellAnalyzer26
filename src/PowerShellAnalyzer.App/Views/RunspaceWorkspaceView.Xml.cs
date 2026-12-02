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

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView
{
    private readonly ConditionalWeakTable<RunspaceTabViewModel, XmlViewportState> _xmlViewports = new();
    private FoldingManager _xmlFolds = null!;
    private RunspaceTabViewModel? _shownXmlOwner;
    private XmlPresentationResult? _shownXml;
    private XmlPresentationResult? _outlineSource;

    private void ConfigureXmlViewer()
    {
        XmlEditor.SyntaxHighlighting = XmlSyntaxHighlighting.GetDefinition();
        XmlEditor.Options.HighlightCurrentLine = true;
        _xmlFolds = FoldingManager.Install(XmlEditor.TextArea);
        XmlOutlineQuery.TextChanged += (_, _) => FilterXmlOutline();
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
        XmlOutlineQuery.Text = "";
        FilterXmlOutline();
        XmlOutlineQuery.Focus();
    }

    private void OnXmlOutlineClosed(object? sender, EventArgs e)
    {
        _outlineSource = null;
        XmlOutlineList.ItemsSource = null;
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

    private void OnXmlOutlineKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            XmlOutlineButton.Flyout?.Hide();
            XmlOutlineButton.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && (XmlOutlineQuery.IsFocused || XmlOutlineList.IsKeyboardFocusWithin))
        {
            GoToXmlElement();
            e.Handled = true;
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
