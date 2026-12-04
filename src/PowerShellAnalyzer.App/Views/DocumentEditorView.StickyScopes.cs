using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class DocumentEditorView
{
    private const int MaximumStickyScopes = 3;
    private bool _showStickyScopes = EditorAppearance.Default.ShowStickyScopes;
    private bool _stickyRefreshQueued;
    private IReadOnlyList<SourceSymbol> _stickySymbols = [];
    private DocumentOutline? _stickyOutline;
    private int _stickyTopOffset = -1;
    private DispatcherTimer? _stickyRetirement;

    private void WireStickyScopes()
    {
        var view = Editor.TextArea.TextView;
        view.VisualLinesChanged += (_, _) => QueueStickyScopes();
        view.ScrollOffsetChanged += (_, _) => QueueStickyScopes();
        Loaded += (_, _) => QueueStickyScopes();
    }

    private void QueueStickyScopes()
    {
        if (!_showStickyScopes || _stickyRefreshQueued) return;
        _stickyRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _stickyRefreshQueued = false;
            UpdateStickyScopes();
        }, DispatcherPriority.Background);
    }

    private void UpdateStickyScopes()
    {
        var view = Editor.TextArea.TextView;
        if (!_showStickyScopes || !IsEffectivelyVisible || !this.IsAttachedToVisualTree() || _attachedDocument is not { } document)
        {
            ClearStickyScopes();
            return;
        }
        if (document.Outline is not { } outline || outline.Revision != document.TextRevision ||
            !view.VisualLinesValid || view.VisualLines.Count == 0) return;

        // Use this pane's first rendered line, not the shared document's caret.
        var first = view.VisualLines[0].FirstDocumentLine;
        var sameOutline = ReferenceEquals(outline, _stickyOutline);
        if (!sameOutline && Editor.Text != document.Text) return;
        if (sameOutline && first.Offset == _stickyTopOffset) return;
        var scopes = outline.Symbols.Where(symbol => symbol.Line < first.LineNumber &&
            symbol.ScopeStart < first.Offset && first.Offset < symbol.ScopeEnd).TakeLast(MaximumStickyScopes).ToArray();
        var repaint = !sameOutline || !_stickySymbols.SequenceEqual(scopes);
        if (repaint) ClearStickyScopes();
        _stickyOutline = outline;
        _stickyTopOffset = first.Offset;
        if (!repaint) return;
        _stickySymbols = scopes;
        for (var index = 0; index < scopes.Length; index++)
        {
            var symbol = scopes[index];
            var button = new Button
            {
                Tag = symbol,
                Classes = { "workbench", "toolbar" },
                Content = new TextBlock { Text = symbol.Name, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 11 },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(4, 0),
                MinHeight = 20
            };
            var label = $"{symbol.Kind} {symbol.Name}, line {symbol.Line}";
            AutomationProperties.SetName(button, $"Go to {label}");
            ToolTip.SetTip(button, label);
            button.Click += (_, _) => NavigateStickyScope(document, outline, symbol);
            button.KeyDown += OnStickyScopeKeyDown;
            var weight = Math.Clamp(symbol.Name.Length + (index == scopes.Length - 1 ? 4 : 0), 8, 22);
            StickyScopeButtons.ColumnDefinitions.Add(new ColumnDefinition(weight, GridUnitType.Star) { MaxWidth = 200 });
            Grid.SetColumn(button, index);
            StickyScopeButtons.Children.Add(button);
        }
        StickyScopeTrail.IsVisible = scopes.Length != 0;
    }

    private void ClearStickyScopes()
    {
        _stickyRetirement?.Stop();
        StickyScopeButtons.IsEnabled = true;
        StickyScopeButtons.Opacity = 1;
        _stickyOutline = null;
        _stickyTopOffset = -1;
        if (_stickySymbols.Count == 0) return;
        _stickySymbols = [];
        StickyScopeTrail.IsVisible = false;
        StickyScopeButtons.Children.Clear();
        StickyScopeButtons.ColumnDefinitions.Clear();
    }

    private void RetireStickyScopesForEdit()
    {
        if (_stickySymbols.Count == 0) return;
        // Avoid shifting the editor on each keystroke while Auto Parse catches up.
        StickyScopeButtons.IsEnabled = false;
        StickyScopeButtons.Opacity = 0.65;
        if (_stickyRetirement is null)
        {
            _stickyRetirement = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(950) };
            _stickyRetirement.Tick += (_, _) => ClearStickyScopes();
        }
        _stickyRetirement.Stop();
        _stickyRetirement.Start();
    }

    private void NavigateStickyScope(DocumentTabViewModel document, DocumentOutline outline, SourceSymbol symbol)
    {
        if (!ReferenceEquals(_attachedDocument, document) || !ReferenceEquals(document.Outline, outline) ||
            document.TextRevision != outline.Revision || Editor.Text != document.Text || !_stickySymbols.Contains(symbol))
            return;
        var origin = Editor.CaretOffset;
        FocusEditor();
        if (this.FindAncestorOfType<MainWindow>()?.DataContext is MainWindowViewModel owner &&
            ReferenceEquals(owner.SelectedDocument, document))
            owner.RecordSourceJump(new(document, origin, IsSecondaryPane), document, symbol.Offset);
        RevealOffset(symbol.Offset);
    }

    internal bool FocusStickyScopeTrail() => StickyScopeTrail.IsEffectivelyVisible &&
        StickyScopeButtons.Children.LastOrDefault() is Button last && last.Focus();

    private void OnStickyScopeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || sender is not Button button) return;
        if (e.Key == Key.Escape)
            e.Handled = FocusEditor();
        else if (e.Key is Key.Left or Key.Right)
        {
            var index = StickyScopeButtons.Children.IndexOf(button) + (e.Key == Key.Left ? -1 : 1);
            if ((uint)index < (uint)StickyScopeButtons.Children.Count)
                e.Handled = StickyScopeButtons.Children[index].Focus();
        }
    }
}
