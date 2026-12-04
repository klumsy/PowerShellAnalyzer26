using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.App.ViewModels;
using System;
using System.ComponentModel;

namespace PowerShellAnalyzer.App.Views;

public partial class MainWindow : Window, IDocumentFileInteraction, IResultsExportInteraction
{
    private const double MinimumSidebarWidth = 180d;
    private const double MinimumInspectorWidth = 220d;
    private const double DefaultSidebarWidth = 236d;
    private const double DefaultInspectorWidth = 240d;
    private const double PreferredCenterMinimum = 280d;
    private const double SplitterWidth = 4d;
    private const double LabeledToolbarMinimumWidth = 780d;
    private readonly IWorkspacePathPicker _workspacePicker;
    private readonly IWorkspaceDocumentDialog _workspaceDocumentDialog;
    private bool _isWorkspacePickerOpen;
    private MainWindowViewModel? _trackedViewModel;
    private AppHelpWindow? _appHelpWindow;
    private BreakpointsWindow? _breakpointsWindow;
    private LocalRunspacesWindow? _localRunspacesWindow;
    private double _preferredSidebarWidth = DefaultSidebarWidth;
    private double _preferredInspectorWidth = DefaultInspectorWidth;
    private readonly GridLength _defaultRunspaceHeight;
    private readonly GridLength _defaultEditorHeight;
    private readonly double _minimumRunspaceHeight;
    private readonly double _minimumEditorHeight;

    public MainWindow() : this(null)
    {
    }

    public MainWindow(IWorkspacePathPicker? workspacePicker, IWorkspaceDocumentDialog? workspaceDocumentDialog = null)
    {
        _workspacePicker = workspacePicker ?? new WorkspacePathPicker();
        _workspaceDocumentDialog = workspaceDocumentDialog ?? new WorkspaceDocumentDialog();
        InitializeComponent();
        ConfigureExternalWorkspaceDrop();
        UpdateToolbarDensity(Width);
        _defaultRunspaceHeight = CenterWorkbenchGrid.RowDefinitions[0].Height;
        _defaultEditorHeight = CenterWorkbenchGrid.RowDefinitions[2].Height;
        _minimumRunspaceHeight = CenterWorkbenchGrid.RowDefinitions[0].MinHeight;
        _minimumEditorHeight = CenterWorkbenchGrid.RowDefinitions[2].MinHeight;
        ConfigureCenterLayout();
        Opened += OnOpened;
        Closed += OnClosed;
        Activated += (_, _) => SetCurrentValue(ToolTip.ServiceEnabledProperty, true);
        Deactivated += OnWorkbenchDeactivated;
        AddHandler(KeyDownEvent, OnSearchShortcutKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnSourceNavigationKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnDocumentSwitcherKeyDown, RoutingStrategies.Tunnel);
        KeyDown += OnMainWindowKeyDown;
        DataContextChanged += OnDataContextChanged;
        WorkbenchSidebar.OpenFolderRequested += OnOpenFolderMenuItemClick;
        WorkbenchSidebar.QuickOpenRequested += OnWorkspaceQuickOpenClick;
        DocumentArea.CompareWithDiskRequested += ShowDiskComparisonAsync;
        DocumentArea.OpenDocumentsRequested += () => _ = ShowOpenDocumentsAsync();
        DocumentArea.EditorLayoutChanged += NoteWorkbenchLayoutChange;
        RunspaceWorkspace.PropertiesPointerLayoutChange += (_, _) => InspectorPropertiesView.PrepareForLayoutChange();
        SizeChanged += (_, args) =>
        {
            if (args.WidthChanged)
            {
                UpdateToolbarDensity(args.NewSize.Width);
                SyncSidePaneLayout();
            }
        };
        TrackPaneSplitter(SidebarSplitter, WorkbenchSidebar, width => _preferredSidebarWidth = width);
        TrackPaneSplitter(InspectorSplitter, InspectorPane, width => _preferredInspectorWidth = width);
        SelectInspectorMode(0);
    }

    private void UpdateToolbarDensity(double width)
    {
        RunScriptToolbarLabel.IsVisible = DebugToolbarLabel.IsVisible = width >= LabeledToolbarMinimumWidth;
    }

    private void OnWorkbenchDeactivated(object? sender, EventArgs e)
    {
        // An X11 tooltip is its own popup and can float above the active debugger.
        // Suspending hover does not dismiss a tip that is already open.
        SetCurrentValue(ToolTip.ServiceEnabledProperty, false);
        var openTips = this.GetVisualDescendants().OfType<Control>().Where(ToolTip.GetIsOpen).ToArray();
        foreach (var control in openTips)
        {
            control.SetCurrentValue(ToolTip.IsOpenProperty, false);
        }
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            try { await viewModel.InitializeAsync(); }
            catch (Exception error)
            {
                var message = StartupFailure.Describe(error, StartupFailure.CurrentPlatform);
                StartupFailure.Report(error, message, showDialog: false);
                if (!IsVisible || !ReferenceEquals(viewModel, DataContext)) return;
                viewModel.StatusText = message.Headline;
                await new StartupFailureWindow(message).ShowDialog(this);
            }
        }
    }

    private async void OnClosed(object? sender, EventArgs e)
    {
        CloseBookmarks();
        CloseCommandPalette();
        CloseEditorAppearance();
        CloseConsoleDisplay();
        CloseStopRunspacesReview();
        CancelExternalWorkspaceDrop();
        _debuggerSessionsWindow?.Close();
        _resultSummaryWindow?.Close();
        _scriptLaunchWindow?.Close();
        ClearQuickWatchPinReveal();
        CloseOwnedScriptDebuggerWindow();
        CloseWorkspaceQuickOpen();
        CloseOpenDocuments();
        _explorerGitChangesWindow?.Close();
        CloseRecentWorkspace();
        CloseCommandHistory();
        CloseCommandBuilder();
        CloseWorkspaceTextSearch();
        CloseWorkspaceReplacement();
        CloseWorkspaceProblems();
        CloseWorkspaceSymbols();
        CloseWorkspaceReferences();
        CloseDiskComparison();
        CloseSourcePublication();
        _sourcePublicationFiles.Dispose();
        _snippetLibraryWindow?.Close();
        _runspaceProfileWindow?.Close();
        if (_propertiesDockRunspace is not null)
        {
            _propertiesDockRunspace.PropertyChanged -= OnPropertiesDockRunspaceChanged;
            _propertiesDockRunspace = null;
        }
        UnsubscribeFromViewModel(_trackedViewModel);
        _appHelpWindow = null;

        if (DataContext is IAsyncDisposable asyncDisposable)
        {
            await asyncDisposable.DisposeAsync();
        }
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        _explorerGitChangesWindow?.Close();
        CloseBookmarks();
        CloseCommandPalette();
        CloseEditorAppearance();
        CloseConsoleDisplay();
        CloseStopRunspacesReview();
        CancelExternalWorkspaceDrop();
        _debuggerSessionsWindow?.Close();
        _scriptLaunchWindow?.Close();
        CloseWorkspaceReplacement();
        _runspaceProfileWindow?.Close();
        ClearQuickWatchPinReveal();
        CloseOwnedScriptDebuggerWindow();
        if (!ReferenceEquals(_trackedViewModel, DataContext))
        {
            RetireOwnedScriptDebugger(_trackedViewModel);
        }
        CloseWorkspaceQuickOpen();
        CloseOpenDocuments();
        CloseRecentWorkspace();
        CloseCommandHistory();
        CloseCommandBuilder();
        CloseWorkspaceTextSearch();
        CloseWorkspaceProblems();
        CloseWorkspaceSymbols();
        CloseWorkspaceReferences();
        CloseDiskComparison();
        CloseSourcePublication();
        UnsubscribeFromViewModel(_trackedViewModel);
        _trackedViewModel = DataContext as MainWindowViewModel;
        _localRunspacesWindow?.Close();
        SubscribeToViewModel(_trackedViewModel);
        TrackPropertiesDockRunspace(_trackedViewModel?.SelectedRunspace);
        CloseInvalidatedQuickWatch();
        SyncSidePaneLayout();
        RebuildSnippetMenu();
    }

    private void SubscribeToViewModel(MainWindowViewModel? viewModel)
    {
        if (viewModel is null)
        {
            return;
        }

        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        viewModel.FileExplorerRevealRequested += WorkbenchSidebar.BringRevealedFileIntoView;
        viewModel.WorkspaceFolderCommitted += CloseWorkspaceQuickOpen;
        viewModel.WorkspaceFolderCommitted += CloseWorkspaceTextSearch;
        viewModel.WorkspaceFolderCommitted += CloseWorkspaceReplacement;
        viewModel.WorkspaceFolderCommitted += CloseWorkspaceSymbols;
        viewModel.WorkspaceFolderCommitted += CloseWorkspaceReferences;
        viewModel.SourceNavigationRequested += OnSourceNavigationRequested;
        viewModel.RestoreWorkbenchLayoutRequested += RestoreWorkbenchLayout;
        viewModel.ReadWorkbenchLayout = CaptureWorkbenchLayout;
        viewModel.RefreshEditorViewState = DocumentArea.StashEditorViewState;
        viewModel.DocumentFileInteraction = this;
        viewModel.ResultsExportInteraction = this;
    }

    private void UnsubscribeFromViewModel(MainWindowViewModel? viewModel)
    {
        if (viewModel is null)
        {
            return;
        }

        viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        viewModel.FileExplorerRevealRequested -= WorkbenchSidebar.BringRevealedFileIntoView;
        viewModel.WorkspaceFolderCommitted -= CloseWorkspaceQuickOpen;
        viewModel.WorkspaceFolderCommitted -= CloseWorkspaceTextSearch;
        viewModel.WorkspaceFolderCommitted -= CloseWorkspaceReplacement;
        viewModel.WorkspaceFolderCommitted -= CloseWorkspaceSymbols;
        viewModel.WorkspaceFolderCommitted -= CloseWorkspaceReferences;
        viewModel.SourceNavigationRequested -= OnSourceNavigationRequested;
        viewModel.RestoreWorkbenchLayoutRequested -= RestoreWorkbenchLayout;
        if (viewModel.ReadWorkbenchLayout == CaptureWorkbenchLayout) viewModel.ReadWorkbenchLayout = null;
        if (viewModel.RefreshEditorViewState == DocumentArea.StashEditorViewState) viewModel.RefreshEditorViewState = null;
        if (ReferenceEquals(viewModel.DocumentFileInteraction, this))
        {
            viewModel.DocumentFileInteraction = null;
        }
        if (ReferenceEquals(viewModel.ResultsExportInteraction, this))
        {
            viewModel.ResultsExportInteraction = null;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.Snippets)) RebuildSnippetMenu();
        if (e.PropertyName == nameof(MainWindowViewModel.SelectedRunspace))
        {
            CloseCommandHistory();
            CloseCommandBuilder();
            ClearQuickWatchPinReveal();
            TrackPropertiesDockRunspace(_trackedViewModel?.SelectedRunspace);
        }

        if (e.PropertyName == nameof(MainWindowViewModel.QuickWatch))
        {
            CloseInvalidatedQuickWatch();
        }

        if (!_propertiesInOutput && e.PropertyName == nameof(MainWindowViewModel.IsPropertyPaneVisible) &&
            sender is MainWindowViewModel { IsPropertyPaneVisible: false })
        {
            InspectorPropertiesView.CancelActiveEdit();
        }

        if (e.PropertyName == nameof(MainWindowViewModel.IsPropertyPaneVisible))
        {
            SyncInspectorModePresentation();
            NoteWorkbenchLayoutChange();
        }
        else if (e.PropertyName == nameof(MainWindowViewModel.IsFileExplorerVisible))
        {
            SyncSidePaneLayout();
            NoteWorkbenchLayoutChange();
        }
    }

    private void TrackPaneSplitter(GridSplitter splitter, Control pane, Action<double> saveWidth)
    {
        // Save only intentional changes. Let the native splitter keep the other pane fixed during the gesture.
        var startWidth = 0d;
        var beforeKeyWidth = 0d;
        var column = RootWorkbenchGrid.ColumnDefinitions[Grid.GetColumn(pane)];
        splitter.AddHandler(Thumb.DragStartedEvent, (_, _) =>
        {
            startWidth = column.Width.Value;
            if (_trackedViewModel?.IsRestoringWorkspaceSession == true) NoteWorkbenchLayoutChange();
        }, handledEventsToo: true);
        splitter.AddHandler(Thumb.DragCompletedEvent, (_, _) =>
        {
            if (splitter.IsVisible && startWidth > 0 && column.Width.Value != startWidth)
            {
                saveWidth(column.Width.Value);
                NoteWorkbenchLayoutChange();
            }
        }, handledEventsToo: true);
        splitter.AddHandler(KeyDownEvent, (_, _) => beforeKeyWidth = column.Width.Value, RoutingStrategies.Tunnel);
        splitter.AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.Key is Key.Left or Key.Right && splitter.IsFocused && column.Width.Value != beforeKeyWidth)
            {
                saveWidth(column.Width.Value);
                NoteWorkbenchLayoutChange();
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    public void SetInspectorPaneWidth(double width)
    {
        if (!double.IsFinite(width)) return;
        _preferredInspectorWidth = Math.Clamp(width, MinimumInspectorWidth, WorkbenchLayout.MaxPreferredWidth);
        SyncSidePaneLayout();
        NoteWorkbenchLayoutChange();
    }

    public void SetSidebarPaneWidth(double width)
    {
        if (!double.IsFinite(width)) return;
        _preferredSidebarWidth = Math.Clamp(width, MinimumSidebarWidth, WorkbenchLayout.MaxPreferredWidth);
        SyncSidePaneLayout();
        NoteWorkbenchLayoutChange();
    }

    private void SyncSidePaneLayout()
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        var columns = RootWorkbenchGrid.ColumnDefinitions;
        var sidebarVisible = viewModel.IsFileExplorerVisible;
        var inspectorVisible = _propertiesInOutput ? IsOutputDockDebuggerVisible : viewModel.IsPropertyPaneVisible;
        InspectorSplitter.IsVisible = InspectorPane.IsVisible = inspectorVisible;
        var sidebarMinimum = sidebarVisible ? MinimumSidebarWidth : 0d;
        var inspectorMinimum = inspectorVisible ? MinimumInspectorWidth : 0d;
        var sidebarExtra = sidebarVisible ? _preferredSidebarWidth - sidebarMinimum : 0d;
        var inspectorExtra = inspectorVisible ? _preferredInspectorWidth - inspectorMinimum : 0d;

        var sidebarSplitterWidth = sidebarVisible ? SplitterWidth : 0d;
        var inspectorSplitterWidth = inspectorVisible ? SplitterWidth : 0d;
        columns[Grid.GetColumn(SidebarSplitter)].Width = new GridLength(sidebarSplitterWidth);
        columns[Grid.GetColumn(InspectorSplitter)].Width = new GridLength(inspectorSplitterWidth);
        var chromeWidth = sidebarSplitterWidth + inspectorSplitterWidth;
        var clientWidth = ClientSize.Width > 0 ? ClientSize.Width : double.PositiveInfinity;
        var flexibleSpace = Math.Max(0, clientWidth - chromeWidth - sidebarMinimum - inspectorMinimum);
        // Reserve from the placement choice, not F4 visibility, so toggling the inner
        // dock never redistributes width to the outer panes or editor.
        var centerTarget = _propertiesInOutput && flexibleSpace >= RunspaceWorkspaceView.MinimumOutputDockSpan
            ? RunspaceWorkspaceView.MinimumOutputDockSpan
            : PreferredCenterMinimum;
        var centerMinimum = Math.Min(flexibleSpace, centerTarget);
        var requestedExtra = sidebarExtra + inspectorExtra;
        var fraction = requestedExtra > 0 ? Math.Min(1, (flexibleSpace - centerMinimum) / requestedExtra) : 0d;

        var sidebarColumn = columns[Grid.GetColumn(WorkbenchSidebar)];
        sidebarColumn.MinWidth = sidebarMinimum;
        sidebarColumn.Width = new GridLength(sidebarMinimum + sidebarExtra * fraction);
        columns[Grid.GetColumn(CenterWorkbenchGrid)].MinWidth = centerMinimum;
        var inspectorColumn = columns[Grid.GetColumn(InspectorPane)];
        inspectorColumn.MinWidth = inspectorMinimum;
        inspectorColumn.Width = new GridLength(inspectorMinimum + inspectorExtra * fraction);
    }

    private void OnMainWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        if (e.Key == Key.P && e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Shift) or (KeyModifiers.Meta | KeyModifiers.Shift))
        {
            e.Handled = true;
            _ = ShowCommandPaletteAsync();
            return;
        }

        if (e.Key == Key.F2 && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
        {
            e.Handled = true;
            _ = ShowBookmarksAsync();
            return;
        }

        if (e.Key == Key.F11 && e.KeyModifiers == KeyModifiers.Control && DocumentArea.ActiveEditorHasFocus())
        {
            e.Handled = true;
            _ = DocumentArea.DebugActiveSelectionAsync(viewModel);
            return;
        }

        if (e.Key == Key.F9 && e.KeyModifiers == KeyModifiers.Shift)
        {
            e.Handled = true;
            ShowQuickWatch(DocumentArea.ActiveEditorHasFocus());
            return;
        }

        if (e.Key == Key.F12 && e.KeyModifiers == KeyModifiers.Shift && DocumentArea.ActiveEditorHasFocus())
        {
            e.Handled = true;
            _ = ShowWorkspaceReferencesAsync();
            return;
        }

        if (e.Key == Key.F1)
        {
            e.Handled = true;
            _ = OpenContextHelpAsync(viewModel);
            return;
        }

        if (e.Key == Key.T && e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Shift) or (KeyModifiers.Meta | KeyModifiers.Shift))
        {
            e.Handled = true;
            if (viewModel.ReopenClosedEditorCommand.CanExecute(null))
                viewModel.ReopenClosedEditorCommand.Execute(null);
            return;
        }

        if (e.Key == Key.T && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
        {
            e.Handled = true;
            _ = ShowWorkspaceQuickOpenAsync();
            return;
        }

        if (e.Key == Key.F && e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Shift) or (KeyModifiers.Meta | KeyModifiers.Shift))
        {
            e.Handled = true;
            _ = ShowWorkspaceTextSearchAsync();
            return;
        }

        if (e.Key == Key.H && e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Shift) or (KeyModifiers.Meta | KeyModifiers.Shift))
        {
            e.Handled = true;
            _ = ShowWorkspaceReplacementAsync();
            return;
        }

        if (e.Key == Key.E && e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Shift) or
            (KeyModifiers.Meta | KeyModifiers.Shift))
        {
            e.Handled = true;
            RequestExplorerFocus();
            return;
        }

        if (e.Key == Key.K && e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Shift) or (KeyModifiers.Meta | KeyModifiers.Shift))
        {
            e.Handled = true;
            _ = ShowWorkspaceSymbolsAsync();
            return;
        }

        if (e.Key == Key.U && e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Shift) or (KeyModifiers.Meta | KeyModifiers.Shift))
        {
            e.Handled = true;
            WorkbenchSidebar.FocusDocumentMap();
            return;
        }

        if (e.Key == Key.M && e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Shift) or (KeyModifiers.Meta | KeyModifiers.Shift))
        {
            e.Handled = true;
            _ = ShowWorkspaceProblemsAsync();
            return;
        }

        if (IsPrimaryModifierPressed(e.KeyModifiers))
        {
            var editorHasFocus = DocumentArea.ActiveEditorHasFocus();

            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                if (IsTranscriptNavigationKey(e.Key, isShift: true))
                {
                    e.Handled = HandleTranscriptShortcut(viewModel, e.Key, shiftPressed: true);
                    return;
                }
            }
            else if (IsTranscriptNavigationKey(e.Key, isShift: false))
            {
                e.Handled = HandleTranscriptShortcut(viewModel, e.Key, shiftPressed: false);
                return;
            }

            if (e.Key == Key.E)
            {
                e.Handled = editorHasFocus ? RunspaceWorkspace.FocusCommandEntry() : DocumentArea.FocusActiveEditor();
                return;
            }

            if (e.Key == Key.O)
            {
                e.Handled = true;
                _ = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? OpenFolderAsync() : OpenFileAsync();
                return;
            }

            if (editorHasFocus && e.Key == Key.Z)
            {
                e.Handled = true;
                DocumentArea.UndoActiveEditor();
                return;
            }

            if (editorHasFocus && e.Key == Key.Y)
            {
                e.Handled = true;
                DocumentArea.RedoActiveEditor();
                return;
            }

            if (editorHasFocus && e.Key == Key.X)
            {
                e.Handled = true;
                DocumentArea.CutActiveEditor();
                return;
            }

            if (editorHasFocus && e.Key == Key.C)
            {
                e.Handled = true;
                DocumentArea.CopyActiveEditor();
                return;
            }

            if (editorHasFocus && e.Key == Key.V)
            {
                e.Handled = true;
                _ = DocumentArea.PasteActiveEditorAsync();
                return;
            }

            if (editorHasFocus && e.Key == Key.A)
            {
                e.Handled = true;
                DocumentArea.SelectAllInActiveEditor();
                return;
            }

            if (e.Key == Key.S)
            {
                e.Handled = true;
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                {
                    _ = SaveSelectedDocumentAsAsync();
                    return;
                }

                _ = SaveSelectedDocumentAsync();
                return;
            }

            if (e.Key == Key.P)
            {
                e.Handled = RunspaceWorkspace.FocusCommandEntry();
                return;
            }
        }
    }

    private async void OnDebugSelectionClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel owner)
            await DocumentArea.DebugActiveSelectionAsync(owner);
    }

    private void OnSearchShortcutKeyDown(object? sender, KeyEventArgs e)
    {
        if (RunspaceWorkspace.RouteRawHostKeyDown(e)) return;

        if (e.Key == Key.F9 && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Alt))
        {
            e.Handled = ShowStatementBreakpointAtCaret();
            return;
        }

        if (e.Key == Key.F9 && e.KeyModifiers == KeyModifiers.Alt)
        {
            e.Handled = ShowLineBreakpointActions();
            return;
        }

        if (TryHandleCenterLayoutShortcut(e))
        {
            e.Handled = true;
            return;
        }

        if (e.Key is Key.Oem5 or Key.OemBackslash &&
            e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Alt) or (KeyModifiers.Meta | KeyModifiers.Alt))
        {
            e.Handled = DocumentArea.SetEditorSplit(!DocumentArea.IsEditorSplit, focusEditor: true);
            return;
        }

        if (e.Key == Key.R && e.KeyModifiers is (KeyModifiers.Control | KeyModifiers.Alt) or (KeyModifiers.Meta | KeyModifiers.Alt))
        {
            e.Handled = true;
            _ = ShowCommandHistoryAsync();
            return;
        }

        if (e.Key == Key.F3 && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift &&
            (RunspaceWorkspace.TryNavigateHelpFind(e.KeyModifiers == KeyModifiers.None) ||
             RunspaceWorkspace.TryNavigateConsoleFind(e.KeyModifiers == KeyModifiers.None) ||
             DocumentArea.NavigateFindInActiveEditor(e.KeyModifiers == KeyModifiers.None)))
        {
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers is not (KeyModifiers.Control or KeyModifiers.Meta))
        {
            return;
        }
        if (e.Key == Key.R)
        {
            if (RunspaceWorkspace.TryRouteQuickHistoryShortcut()) e.Handled = true;
            else if (DataContext is MainWindowViewModel owner && owner.RefreshFileExplorerCommand.CanExecute(null))
            {
                e.Handled = true;
                owner.RefreshFileExplorerCommand.Execute(null);
            }
            return;
        }
        if (e.Key == Key.F && (InspectorPropertiesView.TryHandleFilterShortcut() ||
            InspectorDebuggerView.TryFocusDebuggerLocalFilter() || InspectorDebuggerView.TryFocusWatchFilter() ||
            RunspaceWorkspace.TryFocusTraceFilter() || RunspaceWorkspace.TryFocusResultsFind() ||
            RunspaceWorkspace.TryFocusProviderChildFilter() || RunspaceWorkspace.TryFocusHelpFind() ||
            RunspaceWorkspace.TryFocusConsoleFind()))
        {
            e.Handled = true;
            return;
        }
        if (e.Key == Key.G && (InspectorPropertiesView.TryHandleInspectorPathShortcut() ||
            RunspaceWorkspace.TryOpenResultsColumnJump()))
        {
            e.Handled = true;
            return;
        }
        if (DataContext is not MainWindowViewModel { SelectedDocument: not null })
        {
            return;
        }

        // Platform editor bindings can consume these keys before the normal window handler.
        switch (e.Key)
        {
            case Key.F:
                DocumentArea.ShowFindInActiveEditor();
                break;
            case Key.H:
                DocumentArea.ShowReplaceInActiveEditor();
                break;
            case Key.G:
                DocumentArea.ShowGotoLineInActiveEditor();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void OnFindNextInEditorClick(object? sender, RoutedEventArgs e)
    {
        if (!RunspaceWorkspace.TryNavigateHelpFind(forward: true)) DocumentArea.NavigateFindInActiveEditor(forward: true);
    }

    private void OnFindConsoleOutputClick(object? sender, RoutedEventArgs e) => RunspaceWorkspace.OpenConsoleFind();

    private void OnFindPreviousInEditorClick(object? sender, RoutedEventArgs e)
    {
        if (!RunspaceWorkspace.TryNavigateHelpFind(forward: false)) DocumentArea.NavigateFindInActiveEditor(forward: false);
    }

    private bool HandleTranscriptShortcut(MainWindowViewModel viewModel, Key key, bool shiftPressed)
    {
        if (shiftPressed)
        {
            if (key is Key.OemOpenBrackets or Key.Oem4)
            {
                return viewModel.TryCollapseSelectedTranscriptHistory();
            }

            if (key is Key.OemCloseBrackets or Key.Oem6)
            {
                return viewModel.TryExpandSelectedTranscriptHistory();
            }

            if (key is Key.OemBackslash or Key.Oem5)
            {
                return viewModel.TryFocusLatestTranscriptHistory() && RunspaceWorkspace.FocusTranscriptHistory(latest: true);
            }
        }

        if (key is Key.OemOpenBrackets or Key.Oem4)
        {
            return viewModel.TryMoveTranscriptHistory(-1) && RunspaceWorkspace.FocusTranscriptHistory();
        }

        if (key is Key.OemCloseBrackets or Key.Oem6)
        {
            return viewModel.TryMoveTranscriptHistory(1) && RunspaceWorkspace.FocusTranscriptHistory();
        }

        return false;
    }

    private static bool IsPrimaryModifierPressed(KeyModifiers modifiers)
    {
        return modifiers.HasFlag(KeyModifiers.Control) || modifiers.HasFlag(KeyModifiers.Meta);
    }

    private static bool IsTranscriptNavigationKey(Key key, bool isShift)
    {
        if (isShift)
        {
            return key is Key.OemOpenBrackets or Key.Oem4 or Key.OemCloseBrackets or Key.Oem6 or Key.OemBackslash or Key.Oem5;
        }

        return key is Key.OemOpenBrackets or Key.Oem4 or Key.OemCloseBrackets or Key.Oem6;
    }

    private async void OnOpenFolderMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        await OpenFolderAsync();
    }

    private async void OnOpenFolderToolbarButtonClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        await OpenFolderAsync();
    }

    private async void OnOpenFileToolbarButtonClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        await OpenFileAsync();
    }

    private async void OnOpenFileMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        await OpenFileAsync();
    }

    private async void OnOpenContainingFolderMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            await viewModel.OpenContainingFolderForSelectedDocumentAsync();
        }
    }

    private async void OnSaveMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        await SaveSelectedDocumentAsync();
    }

    private async void OnSaveToolbarButtonClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        await SaveSelectedDocumentAsync();
    }

    private async void OnSaveAsToolbarButtonClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        await SaveSelectedDocumentAsAsync();
    }

    private async void OnSaveAllMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            await viewModel.SaveAllDocumentsAsync();
        }
    }

    private async void OnSaveAsMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        await SaveSelectedDocumentAsAsync();
    }

    private void OnResetLayoutMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        viewModel.ShowDocumentMap = false;
        SetCenterLayout(WorkbenchCenterMode.Balanced);
        DocumentArea.RestoreEditorLayout(split: false, primaryFraction: 0.5);
        viewModel.IsFileExplorerVisible = true;
        viewModel.IsPropertyPaneVisible = true;
        _preferredSidebarWidth = DefaultSidebarWidth;
        _preferredInspectorWidth = DefaultInspectorWidth;
        InspectorPropertiesView.ResetColumnSizing();
        InspectorPropertiesView.ResetDetailsSizing();
        RunspaceWorkspace.ResetOutputPropertiesLayout();
        viewModel.SelectedRunspace?.ResetResultColumnSizing();
        viewModel.SelectedRunspace?.ResetDebuggerSections();
        SyncSidePaneLayout();
        CenterWorkbenchGrid.RowDefinitions[0].Height = _defaultRunspaceHeight;
        CenterWorkbenchGrid.RowDefinitions[2].Height = _defaultEditorHeight;
        NoteWorkbenchLayoutChange();
    }

    private void OnSplitEditorClick(object? sender, RoutedEventArgs e) =>
        DocumentArea.SetEditorSplit(!DocumentArea.IsEditorSplit, focusEditor: true);

    private void OnResetLayoutToolbarButtonClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        OnResetLayoutMenuItemClick(sender, e);
    }

    public void ShowOrActivateAppHelpWindow()
    {
        if (_appHelpWindow is { IsVisible: true })
        {
            _appHelpWindow.Activate();
            return;
        }

        _appHelpWindow = new AppHelpWindow();
        _appHelpWindow.Closed += (_, _) => _appHelpWindow = null;
        _appHelpWindow.Show(this);
        _appHelpWindow.Activate();
    }

    private void OnAppHelpMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ShowOrActivateAppHelpWindow();
    }

    private void OnBreakpointsMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_breakpointsWindow is { IsVisible: true } existing)
        {
            if (IsActive && !existing.IsActive)
            {
                existing.Activate();
            }
            return;
        }

        var requestActivation = IsActive;
        var manager = new BreakpointsWindow { DataContext = DataContext, ShowActivated = requestActivation };
        _breakpointsWindow = manager;
        manager.Closed += (_, _) => _breakpointsWindow = null;
        manager.Show(this);
        if (requestActivation && manager.IsVisible)
        {
            // Some window managers map an owned modeless window without giving it keyboard focus.
            if (!manager.IsActive)
            {
                manager.Activate();
            }
            manager.FocusInitialFilter();
        }
    }

    private void OnLocalRunspacesMenuItemClick(object? sender, RoutedEventArgs e)
    {
        if (_localRunspacesWindow is { IsVisible: true })
        {
            _localRunspacesWindow.Activate();
        }
        else if (DataContext is MainWindowViewModel workspace)
        {
            _localRunspacesWindow = new LocalRunspacesWindow(workspace, this, ShowDebuggerPane);
            _localRunspacesWindow.Closed += (_, _) => _localRunspacesWindow = null;
            _localRunspacesWindow.Show(this);
        }
    }

    private async void OnContextHelpMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            await OpenContextHelpAsync(viewModel);
        }
    }

    private void OnUndoMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        DocumentArea.UndoActiveEditor();
    }

    private void OnRedoMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        DocumentArea.RedoActiveEditor();
    }

    private void OnCutMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        DocumentArea.CutActiveEditor();
    }

    private void OnCopyMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        DocumentArea.CopyActiveEditor();
    }

    private async void OnPasteMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        await DocumentArea.PasteActiveEditorAsync();
    }

    private void OnSelectAllMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        DocumentArea.SelectAllInActiveEditor();
    }

    private void OnIndentMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        DocumentArea.IndentActiveSelection();
    }

    private void OnOutdentMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        DocumentArea.OutdentActiveSelection();
    }

    private async void OnFormatDocumentClick(object? sender, RoutedEventArgs e)
    {
        if (DocumentArea.GetActiveEditorView() is { } editor) await editor.FormatEditorAsync(selectionOnly: false);
    }

    private async void OnFormatSelectionClick(object? sender, RoutedEventArgs e)
    {
        if (DocumentArea.GetActiveEditorView() is { } editor) await editor.FormatEditorAsync(selectionOnly: true);
    }

    private void OnCommentMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        DocumentArea.CommentActiveSelection();
    }

    private void OnUncommentMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        DocumentArea.UncommentActiveSelection();
    }

    private async void OnExpandAliasMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        await DocumentArea.ExpandActiveEditorAliasAsync();
    }

    private async void OnInsertFunctionHelpMenuItemClick(object? sender, RoutedEventArgs e)
    {
        await DocumentArea.InsertActiveEditorCommentHelpAsync(script: false);
    }

    private async void OnInsertScriptHelpMenuItemClick(object? sender, RoutedEventArgs e)
    {
        await DocumentArea.InsertActiveEditorCommentHelpAsync(script: true);
    }

    private void OnFindMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (!RunspaceWorkspace.TryFocusHelpFind()) DocumentArea.ShowFindInActiveEditor();
    }

    private void OnReplaceMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        DocumentArea.ShowReplaceInActiveEditor();
    }

    private void OnGotoLineMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        DocumentArea.ShowGotoLineInActiveEditor();
    }

    private void OnGoToDefinitionMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        Dispatcher.UIThread.Post(() => _ = DocumentArea.GoToActiveEditorDefinitionAsync(), DispatcherPriority.Input);

    private void OnGoToMatchingDelimiterMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        Dispatcher.UIThread.Post(() => _ = DocumentArea.NavigateActiveEditorDelimiterAsync(select: false), DispatcherPriority.Input);

    private void OnSelectMatchingDelimitersMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        Dispatcher.UIThread.Post(() => _ = DocumentArea.NavigateActiveEditorDelimiterAsync(select: true), DispatcherPriority.Input);

    private void OnSelectParagraphClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        SelectActiveEditorSource(StructuralSelectionAction.Paragraph);

    private void OnExpandSelectionClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        SelectActiveEditorSource(StructuralSelectionAction.Expand);

    private void OnShrinkSelectionClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        SelectActiveEditorSource(StructuralSelectionAction.Shrink);

    private void SelectActiveEditorSource(StructuralSelectionAction action) =>
        Dispatcher.UIThread.Post(() => _ = DocumentArea.GetActiveEditorView()?.SelectStructuralSourceAsync(action), DispatcherPriority.Input);

    private async Task OpenContextHelpAsync(MainWindowViewModel viewModel)
    {
        var fromEditor = DocumentArea.ActiveEditorHasFocus();
        var source = fromEditor
            ? DocumentArea.GetActiveEditorHelpSource()
            : RunspaceWorkspace.CommandEntryHasFocus
                ? RunspaceWorkspace.GetCommandEntryHelpSource()
                : null;
        if (source is not null)
        {
            await viewModel.LoadHelpAtCaretAsync(source, fromEditor);
        }
        else if (RunspaceWorkspace.GetFocusedProviderHelpQuery() is { } providerQuery)
        {
            await viewModel.LoadHelpForQueryAsync(providerQuery);
        }
        else if (viewModel.SelectedRunspace is { } runspace)
        {
            await viewModel.LoadHelpForQueryAsync(runspace.HelpQuery);
        }
    }

    private void OnTogglePropertiesToolbarClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        if (!_propertiesInOutput && InspectorSelection.ShowsSidebarDebugger)
        {
            SelectInspectorMode(0);
            if (viewModel.IsPropertyPaneVisible)
            {
                return;
            }
        }

        viewModel.TogglePropertyPaneCommand.Execute(null);
    }

    private void OnShowDebuggerPaneClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => ShowDebuggerPane();

    private void ShowDebuggerPane()
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        if (_propertiesInOutput)
        {
            _propertiesDockRunspace?.SelectInspectorDebugger(true, propertiesInOutput: true);
            return;
        }

        viewModel.IsPropertyPaneVisible = true;
        SelectInspectorMode(1);
    }

    private void OnInspectorPropertiesModeButtonClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        SelectInspectorMode(0);
    }

    private void OnInspectorDebuggerModeButtonClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        OnShowDebuggerPaneClick(sender, e);
    }

    private void OnHideDockedDebuggerPaneClick(object? sender, RoutedEventArgs e)
    {
        if (_propertiesInOutput)
        {
            _propertiesDockRunspace?.SelectInspectorDebugger(false, propertiesInOutput: true);
            DebuggerPaneToolbarButton.Focus();
        }
    }

    private void OnSnippetMenuItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: SnippetDefinition snippet })
        {
            return;
        }

        DocumentArea.InsertSnippetIntoActiveEditor(snippet);
    }

    private void SelectInspectorMode(int index)
    {
        if (_propertiesDockRunspace is { } runspace)
            runspace.SelectInspectorDebugger(index == 1, propertiesInOutput: false);
        // A ToggleButton can change its visual state even if the selected mode didn't change.
        SyncInspectorModePresentation();
    }

    private async Task OpenFolderAsync()
    {
        if (DataContext is MainWindowViewModel viewModel &&
            await PickWorkspacePathAsync(viewModel, () => _workspacePicker.PickFolderAsync(this,
                viewModel.CapturePickerStartFolders(viewModel.SelectedDocument?.SourcePath, workspaceFirst: true))) is { } path)
        {
            await viewModel.OpenFolderAsync(path);
        }
    }

    private async Task OpenFileAsync()
    {
        if (DataContext is not MainWindowViewModel viewModel ||
            await PickWorkspacePathAsync(viewModel, () => _workspacePicker.PickFileAsync(this,
                viewModel.CapturePickerStartFolders(viewModel.SelectedDocument?.SourcePath))) is not { } path)
        {
            return;
        }

        try
        {
            await viewModel.OpenDocumentFromPathAsync(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            viewModel.StatusText = $"Could not open {Path.GetFileName(path)}: {error.Message}";
        }
    }

    private Task SaveSelectedDocumentAsync() =>
        (DataContext as MainWindowViewModel)?.SaveSelectedDocumentAsync() ?? Task.CompletedTask;

    private Task SaveSelectedDocumentAsAsync() =>
        (DataContext as MainWindowViewModel)?.PickAndSaveSelectedDocumentAsAsync() ?? Task.CompletedTask;

    Task<UnsavedDocumentChoice> IDocumentFileInteraction.ConfirmCloseAsync(string title, string? path) =>
        ShowDocumentDialogAsync(() => _workspaceDocumentDialog.ConfirmCloseAsync(this, title, path), UnsavedDocumentChoice.Cancel);

    Task<UnsavedDocumentChoice> IDocumentFileInteraction.ConfirmWindowCloseAsync(string title, string? path, bool canKeepDraft) =>
        ShowDocumentDialogAsync(() => _workspaceDocumentDialog.ConfirmWindowCloseAsync(this, title, path, canKeepDraft), UnsavedDocumentChoice.Cancel);

    Task<bool> IDocumentFileInteraction.ConfirmRevertAsync(string title, string path) =>
        ShowDocumentDialogAsync(() => _workspaceDocumentDialog.ConfirmRevertAsync(this, title, path), false);

    Task<string?> IDocumentFileInteraction.PickSavePathAsync(string suggestedName, string? sourcePath) =>
        DataContext is MainWindowViewModel viewModel && IsVisible
            ? PickWorkspacePathAsync(viewModel, () => _workspacePicker.PickSavePathAsync(this, suggestedName,
                viewModel.CapturePickerStartFolders(sourcePath)))
            : Task.FromResult<string?>(null);

    Task<string?> IResultsExportInteraction.PickResultsExportPathAsync(string suggestedName) =>
        DataContext is MainWindowViewModel viewModel && IsVisible
            ? PickWorkspacePathAsync(viewModel, () => _workspacePicker.PickResultsExportPathAsync(this, suggestedName))
            : Task.FromResult<string?>(null);

    internal Task<string?> PickWatchSetFileAsync(MainWindowViewModel owner, bool export) =>
        PickWorkspacePathAsync(owner, () => _workspacePicker.PickDebuggerWatchSetPathAsync(this, export));

    internal Task<string?> PickBreakpointSetFileAsync(MainWindowViewModel owner, BreakpointsWindow dialog, bool export) =>
        PickWorkspacePathAsync(owner, () => _workspacePicker.PickBreakpointSetPathAsync(dialog, export));

    private async Task<T> ShowDocumentDialogAsync<T>(Func<Task<T>> show, T cancel)
    {
        if (DataContext is not MainWindowViewModel viewModel || !IsVisible || _isWorkspacePickerOpen)
        {
            return cancel;
        }

        try
        {
            var choice = await show();
            return IsVisible && ReferenceEquals(viewModel, DataContext) ? choice : cancel;
        }
        catch (OperationCanceledException)
        {
            return cancel;
        }
        catch (InvalidOperationException error)
        {
            viewModel.StatusText = $"File confirmation unavailable: {error.Message}";
            return cancel;
        }
    }

    private async Task<string?> PickWorkspacePathAsync(MainWindowViewModel viewModel, Func<Task<string?>> pick)
    {
        if (_isWorkspacePickerOpen)
        {
            return null;
        }

        _isWorkspacePickerOpen = true;
        try
        {
            var path = await pick();
            return IsVisible && ReferenceEquals(viewModel, DataContext) ? path : null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            viewModel.StatusText = $"File picker unavailable: {error.Message}";
            return null;
        }
        finally
        {
            _isWorkspacePickerOpen = false;
        }
    }

    private void RebuildSnippetMenu()
    {
        InsertSnippetMenuItem.Items.Clear();

        if (_trackedViewModel?.Snippets is not { Count: > 0 } snippets)
        {
            InsertSnippetMenuItem.Items.Add(new MenuItem
            {
                Header = "No snippets loaded",
                IsEnabled = false
            });
            return;
        }

        foreach (var snippet in snippets)
        {
            var item = new MenuItem
            {
                Header = string.IsNullOrWhiteSpace(snippet.Description)
                    ? snippet.Name
                    : $"{snippet.Name} - {snippet.Description}",
                Tag = snippet
            };
            item.Click += OnSnippetMenuItemClick;
            InsertSnippetMenuItem.Items.Add(item);
        }
    }
}
