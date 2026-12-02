using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PowerShellAnalyzer.App.Views;

public sealed class DocumentEditorSplitView : Grid
{
    private static readonly IBrush GripBrush = new SolidColorBrush(Color.Parse("#2A3446"));
    private readonly DocumentEditorView _primary;
    private readonly GridSplitter _splitter;
    private DocumentEditorView? _secondary;
    private DocumentEditorView _active;

    public DocumentEditorSplitView()
    {
        ColumnDefinitions = new ColumnDefinitions("*,0,0");
        ClipToBounds = true;
        _active = _primary = new DocumentEditorView { DataContext = null, SplitHost = this };
        _splitter = new GridSplitter
        {
            Name = "EditorPaneSplitter", IsVisible = false, Width = 5,
            Background = GripBrush, HorizontalAlignment = HorizontalAlignment.Stretch,
            ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext
        };
        _splitter.Classes.Add("workbench-splitter");
        AutomationProperties.SetName(_splitter, "Resize editor panes");
        SetColumn(_splitter, 1);
        Children.Add(_primary);
        Children.Add(_splitter);
        AddHandler(GotFocusEvent, OnPaneFocused, RoutingStrategies.Bubble, handledEventsToo: true);
        DataContextChanged += (_, _) => BindPanes();
    }

    internal DocumentEditorView ActiveEditor => _active;
    internal bool IsSyncingBuffer => _primary.IsSyncingBuffer;
    internal void ResetSecondaryOutline() => _secondary?.ResetOutline();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        BindPanes();
        Dispatcher.UIThread.Post(() =>
        {
            if (this.FindAncestorOfType<DocumentAreaView>() is { } area)
                SetSplit(area.IsEditorSplit);
        }, DispatcherPriority.Loaded);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_secondary is not null) _secondary.DataContext = null;
        _primary.DataContext = null;
    }

    private void BindPanes()
    {
        _primary.DataContext = DataContext;
        if (_secondary is not null) _secondary.DataContext = DataContext;
    }

    internal void SetSplit(bool split, bool focusEditor = false)
    {
        if (split == (_secondary is not null)) return;
        if (split)
        {
            var secondary = new DocumentEditorView { DataContext = null, SplitHost = this, IsSecondaryPane = true };
            secondary.BindSplitBuffer(_primary);
            AutomationProperties.SetName(secondary, "Second editor pane");
            SetColumn(secondary, 2);
            _secondary = secondary;
            ColumnDefinitions[0].Width = GridLength.Star;
            ColumnDefinitions[0].MinWidth = 72;
            ColumnDefinitions[1].Width = GridLength.Auto;
            ColumnDefinitions[2].Width = GridLength.Star;
            ColumnDefinitions[2].MinWidth = 72;
            _splitter.IsVisible = true;
            Children.Add(secondary);
            secondary.DataContext = DataContext;
            if (focusEditor)
            {
                var document = DataContext;
                Dispatcher.UIThread.Post(() =>
                {
                    if (ReferenceEquals(_secondary, secondary) && ReferenceEquals(DataContext, document) && secondary.IsEffectivelyVisible)
                        secondary.FocusEditor();
                }, DispatcherPriority.Loaded);
            }
        }
        else if (_secondary is { } second)
        {
            var keepLocation = ReferenceEquals(_active, second);
            _active = _primary;
            if (keepLocation) _primary.AdoptSplitLocation(second);
            second.DataContext = null;
            second.BindSplitBuffer(null);
            Children.Remove(second);
            _secondary = null;
            ColumnDefinitions[0].MinWidth = 0;
            ColumnDefinitions[0].Width = GridLength.Star;
            ColumnDefinitions[1].Width = new GridLength(0);
            ColumnDefinitions[2].MinWidth = 0;
            ColumnDefinitions[2].Width = new GridLength(0);
            _splitter.IsVisible = false;
            if (focusEditor || keepLocation) _primary.FocusEditor();
        }
    }

    private void OnPaneFocused(object? sender, RoutedEventArgs e)
    {
        if (e.Source is not Visual source || source.FindAncestorOfType<DocumentEditorView>(includeSelf: true) is not { } editor ||
            ReferenceEquals(_active, editor) || (editor != _primary && editor != _secondary)) return;
        _active = editor;
        editor.PublishSplitCaret();
    }
}
