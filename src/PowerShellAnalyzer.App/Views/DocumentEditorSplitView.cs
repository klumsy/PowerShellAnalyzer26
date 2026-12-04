using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public sealed class DocumentEditorSplitView : Grid
{
    public static readonly StyledProperty<EditorAppearance> AppearanceProperty =
        AvaloniaProperty.Register<DocumentEditorSplitView, EditorAppearance>(nameof(Appearance), EditorAppearance.Default);

    private const double MinimumUsableSplitSpan = 424;
    private const double MinimumEditorPaneWidth = 160;
    private static readonly IBrush GripBrush = new SolidColorBrush(Color.Parse("#2A3446"));
    private readonly DocumentEditorView _primary;
    private readonly GridSplitter _splitter;
    private DocumentEditorView? _secondary;
    private DocumentEditorView _active;
    private double _primaryFraction = 0.5;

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
        TrackEditorSplitter();
        SizeChanged += (_, args) =>
        {
            if (args.WidthChanged && _secondary is not null) SyncSplitPresentation();
        };
        AddHandler(GotFocusEvent, OnPaneFocused, RoutingStrategies.Bubble, handledEventsToo: true);
        DataContextChanged += (_, _) => BindPanes();
    }

    internal DocumentEditorView ActiveEditor => _active;
    internal DocumentEditorView GetNavigationPane(bool secondary) =>
        secondary && _secondary is { IsEffectivelyVisible: true } pane ? pane : _primary;
    internal bool IsSecondaryEditorVisible => _secondary?.IsEffectivelyVisible == true;
    internal bool IsSyncingBuffer => _primary.IsSyncingBuffer;
    internal void ResetSecondaryOutline() => _secondary?.ResetOutline();

    internal void StashPaneViewState()
    {
        _primary.StashOutlineViewState();
        _secondary?.StashOutlineViewState();
        _primary.StashEditorViewState();
        _secondary?.StashEditorViewState();
    }

    public EditorAppearance Appearance
    {
        get => GetValue(AppearanceProperty);
        set => SetValue(AppearanceProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != AppearanceProperty) return;
        _primary.ApplyAppearance(Appearance);
        _secondary?.ApplyAppearance(Appearance);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        BindPanes();
        Dispatcher.UIThread.Post(() =>
        {
            if (this.FindAncestorOfType<DocumentAreaView>() is { } area)
                SetSplit(area.IsEditorSplit, primaryFraction: area.PrimaryEditorFraction);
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
        // Swapping the primary document also clears the second pane's folding manager.
        if (_secondary is { } second && !ReferenceEquals(second.DataContext, DataContext))
        {
            second.StashOutlineViewState();
            second.StashEditorViewState();
        }
        if (!ReferenceEquals(_primary.DataContext, DataContext)) _primary.StashEditorViewState();
        _primary.DataContext = DataContext;
        if (_secondary is not null) _secondary.DataContext = DataContext;
    }

    internal void SetSplit(bool split, bool focusEditor = false, double primaryFraction = 0.5)
    {
        if (split == (_secondary is not null)) return;
        if (split)
        {
            var secondary = new DocumentEditorView { DataContext = null, SplitHost = this, IsSecondaryPane = true };
            secondary.BindSplitBuffer(_primary);
            secondary.ApplyAppearance(Appearance);
            AutomationProperties.SetName(secondary, "Second editor pane");
            SetColumn(secondary, 2);
            _secondary = secondary;
            _primaryFraction = primaryFraction;
            Children.Add(secondary);
            secondary.DataContext = DataContext;
            SyncSplitPresentation();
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

    internal void ApplyPrimaryEditorFraction(double fraction)
    {
        _primaryFraction = fraction;
        if (!_splitter.IsVisible) return;
        ColumnDefinitions[0].Width = new GridLength(fraction, GridUnitType.Star);
        ColumnDefinitions[2].Width = new GridLength(1 - fraction, GridUnitType.Star);
    }

    private void SyncSplitPresentation()
    {
        if (_secondary is not { } secondary) return;
        var show = Bounds.Width >= MinimumUsableSplitSpan;
        if (secondary.IsVisible == show && _splitter.IsVisible == show) return;

        if (!show)
        {
            secondary.StashEditorViewState();
            var relocateFocus = secondary.IsKeyboardFocusWithin || _splitter.IsFocused;
            if (ReferenceEquals(_active, secondary))
            {
                _active = _primary;
                _primary.PublishSplitCaret();
            }
            if (relocateFocus) _primary.FocusEditor();
        }
        secondary.IsVisible = _splitter.IsVisible = show;
        ColumnDefinitions[0].MinWidth = ColumnDefinitions[2].MinWidth = show ? MinimumEditorPaneWidth : 0;
        ColumnDefinitions[1].Width = show ? GridLength.Auto : new GridLength(0);
        if (show)
        {
            ApplyPrimaryEditorFraction(_primaryFraction);
            secondary.RestoreVisibleViewport();
        }
        else
        {
            ColumnDefinitions[0].Width = GridLength.Star;
            ColumnDefinitions[2].Width = new GridLength(0);
        }
        this.FindAncestorOfType<DocumentAreaView>()?.UpdateSplitButton();
    }

    private void TrackEditorSplitter()
    {
        double beforeDrag = 0;
        double beforeKey = 0;
        _splitter.AddHandler(Thumb.DragStartedEvent, (_, _) => beforeDrag = Fraction(), handledEventsToo: true);
        _splitter.AddHandler(Thumb.DragCompletedEvent, (_, _) => SaveFraction(beforeDrag), handledEventsToo: true);
        _splitter.AddHandler(KeyDownEvent, (_, _) => beforeKey = Fraction(), RoutingStrategies.Tunnel);
        _splitter.AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.Key is Key.Left or Key.Right && _splitter.IsFocused) SaveFraction(beforeKey);
        }, RoutingStrategies.Bubble, handledEventsToo: true);

        double Fraction() => WorkbenchLayout.NormalizeFraction(ColumnDefinitions[0].Width.Value,
            ColumnDefinitions[2].Width.Value, 0.5);

        void SaveFraction(double previous)
        {
            if (!_splitter.IsVisible) return;
            var current = Fraction();
            if (current == previous) return;
            _primaryFraction = current;
            this.FindAncestorOfType<DocumentAreaView>()?.RequestEditorFraction(current);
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
