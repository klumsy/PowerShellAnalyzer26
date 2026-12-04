using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Selection;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.App.ViewModels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView : UserControl
{
    public static IValueConverter ChartTypeLabel { get; } = new FuncValueConverter<string, string>(kind => kind switch
    {
        nameof(ChartKind.StackedColumn) => "Stacked column",
        nameof(ChartKind.StackedBar) => "Stacked bar",
        nameof(ChartKind.HeatMap) => "Heat map",
        _ => kind ?? string.Empty
    });

    private MainWindowViewModel? _viewModel;
    private RunspaceTabViewModel? _trackedRunspace;
    private HierarchicalTreeDataGridSource<ProviderItemViewModel>? _trackedProviderSource;
    private NativeWebView? _htmlWebView;
    private bool _htmlWebViewUnavailable;
    private bool _commandSuggestionsDismissed;
    private bool _commandSuggestionExplicitlySelected;

    public RunspaceWorkspaceView()
    {
        InitializeComponent();
        ConfigureHostPrompt();
        ConfigureHelpKeyboard();
        ConfigureOutputTabs();
        ConfigureConsoleDisplay();
        ConfigureOutputPropertiesDock();
        ConfigureXmlViewer();
        ConfigureResultRowActions(ResultsTreeGrid);
        ConfigureResultRowActions(HierarchicalResultsTreeGrid);
        ConfigureResultsFind();
        ConfigureConsoleFind();
        ConfigureReplHistorySearch();
        ConfigureResultColumnChooser();
        ConfigureResultFilter();
        ConfigureChartInspection();
        ConfigureHierarchyViewportHeadings();
        AddHandler(KeyDownEvent, OnTreePagingKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnTraceFilterKeyDown, RoutingStrategies.Tunnel);
        ResultsTreeGrid.ContextRequested += OnResultColumnContextRequested;
        ConfigureResultSortHeaders();
        ConfigureResultGroupFocus();
        ConfigureResultGroupDrag();
        ResultsTreeGrid.AddHandler(KeyDownEvent, OnResultColumnKeyDown, RoutingStrategies.Tunnel);
        KeyboardContextMenu.Attach(ResultsTreeGrid, CaptureResultColumnKeyboardMenu);
        HierarchicalResultsTreeGrid.AddHandler(KeyDownEvent, OnResultColumnKeyDown, RoutingStrategies.Tunnel);
        ConfigureProviderRowActions(ProviderTreeGrid);
        ProviderTreeGrid.DoubleTapped += OnProviderTreeDoubleTapped;
        ConfigureProviderRowActions(ProviderChildGrid);
        ConfigureProviderChildFilter();
        ProviderChildGrid.SelectionChanged += OnProviderChildSelectionChanged;
        ProviderExplorerPane.AddHandler(KeyDownEvent, OnProviderAddressKeyDown, RoutingStrategies.Tunnel);
        ProviderDetailsTabs.SelectionChanged += (_, e) =>
        {
            if (ReferenceEquals(e.Source, ProviderDetailsTabs))
            {
                InvalidateProviderRowActions();
            }
        };
        ProviderChildGrid.AddHandler(KeyDownEvent, OnProviderChildKeyDown, RoutingStrategies.Tunnel);
        HtmlPaneHost.AttachedToVisualTree += (_, _) => SyncHtmlSurface();
        CommandBox.AddHandler(KeyDownEvent, OnCommandBoxKeyDown, RoutingStrategies.Tunnel);
        CommandBox.AddHandler(TextInputEvent, OnCommandMethodTextInput, RoutingStrategies.Bubble, handledEventsToo: true);
        CommandBox.GetObservable(TextBox.CaretIndexProperty).Subscribe(OnCommandBoxCaretIndexChanged);
        CommandBox.TextChanging += (_, _) => OnCommandSignatureInputChanged(caretChanged: false);
        CommandBox.GotFocus += (_, _) => UpdateCommandSuggestionPopup();
        CommandBox.LostFocus += (_, _) =>
        {
            DismissCommandSuggestions();
            DismissCommandSignatureHelp();
        };
        CommandBox.LayoutUpdated += (_, _) => UpdateCommandSuggestionPopup();
        CommandBox.LayoutUpdated += (_, _) => UpdateCommandSignaturePlacement();
        CommandBox.DetachedFromVisualTree += (_, _) =>
        {
            DismissCommandSuggestions();
            DismissCommandSignatureHelp();
        };
        TranscriptHistoryList.SelectionChanged += OnTranscriptHistorySelectionChanged;
        TranscriptHistoryList.AddHandler(ScrollViewer.ScrollChangedEvent, OnTranscriptScrollChanged);
        TranscriptHistoryList.AddHandler(KeyDownEvent, OnTranscriptHistoryKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        SuggestionList.DoubleTapped += OnSuggestionListDoubleTapped;
        SuggestionList.AddHandler(PointerPressedEvent, OnSuggestionListPointerPressed, RoutingStrategies.Tunnel);
        DataContextChanged += OnDataContextChanged;
    }

    private void SyncHtmlSurface()
    {
        if (_trackedRunspace is not { } runspace || TopLevel.GetTopLevel(HtmlPaneHost) is not { } topLevel)
        {
            return;
        }

        if (_htmlWebViewUnavailable || topLevel.TryGetPlatformHandle() is not { Handle: var handle } || handle == IntPtr.Zero)
        {
            runspace.PreferEmbeddedHtml = false;
            return;
        }

        runspace.PreferEmbeddedHtml = true;
        if (_htmlWebView is null)
        {
            _htmlWebView = new NativeWebView();
            _htmlWebView.PropertyChanged += OnHtmlWebViewPropertyChanged;
            HtmlPaneHost.Content = _htmlWebView;
        }

        if (!_htmlWebViewUnavailable)
        {
            _htmlWebView.NavigateToString(runspace.HtmlDocumentContent);
        }
    }

    private void OnHtmlWebViewPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != NativeWebView.AdapterInfoProperty ||
            _htmlWebView?.AdapterInfo is not DetailedWebViewAdapterInfo { UnavailableReason: not null })
        {
            return;
        }

        _htmlWebViewUnavailable = true;
        if (_trackedRunspace is not null)
        {
            _trackedRunspace.PreferEmbeddedHtml = false;
        }
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        CloseQuickCommandHistory(restoreFocus: false);
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnMainWindowPropertyChanged;
        }

        _viewModel = DataContext as MainWindowViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnMainWindowPropertyChanged;
        }

        AttachToRunspace(_viewModel?.SelectedRunspace);
    }

    private void OnMainWindowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.CanManageSavedCommandHistory))
            CloseQuickCommandHistory(restoreFocus: QuickHistorySearch.IsKeyboardFocusWithin);
        if (e.PropertyName == nameof(MainWindowViewModel.SelectedRunspace))
        {
            AttachToRunspace(_viewModel?.SelectedRunspace);
        }
    }

    private void AttachToRunspace(RunspaceTabViewModel? runspace)
    {
        if (ReferenceEquals(_trackedRunspace, runspace))
        {
            return;
        }

        if (_trackedRunspace is not null)
        {
            _trackedRunspace.PropertyChanged -= OnTrackedRunspacePropertyChanged;
            _trackedRunspace.ProgressActivitiesChanged -= OnProgressActivitiesChanged;
            _trackedRunspace.ProviderChildren.CollectionChanged -= OnProviderChildrenChanged;
            _trackedRunspace.TranscriptBlocks.CollectionChanged -= OnTranscriptBlocksChanged;
            foreach (var block in _subscribedTranscriptBlocks.ToArray())
            {
                DetachTranscriptBlock(block);
            }
        }

        _resultHeaderFocusRequest++;
        _groupChildRevealRequest++;
        CloseQuickCommandHistory(restoreFocus: false);
        CloseResultsFind(restoreFocus: false);
        CloseConsoleFind(restoreFocus: false);
        RunspaceProgressButton.Flyout?.Hide();
        EndResultGroupDrag();
        ResultSortKeysButton.Flyout?.Hide();
        ResultGroupKeysButton.Flyout?.Hide();
        ChartDetailsButton.Flyout?.Hide();
        ChartTypePicker.IsDropDownOpen = false;
        CloseResultColumnChooser();
        CloseResultFilter();
        InvalidateResultRowActions();
        InvalidateProviderRowActions();
        CloseCompactProviderAddress();
        AttachProviderSource(null);
        ResetCommandSuggestionPopup();
        DismissCommandSignatureHelp();
        _trackedRunspace = runspace;
        _restoringConsoleScrollback = null;

        if (_trackedRunspace is not null)
        {
            _trackedRunspace.PropertyChanged += OnTrackedRunspacePropertyChanged;
            _trackedRunspace.ProgressActivitiesChanged += OnProgressActivitiesChanged;
            _trackedRunspace.ProviderChildren.CollectionChanged += OnProviderChildrenChanged;
            _trackedRunspace.TranscriptBlocks.CollectionChanged += OnTranscriptBlocksChanged;
            foreach (var block in _trackedRunspace.TranscriptBlocks)
            {
                AttachTranscriptBlock(block);
            }

            AttachProviderSource(_trackedRunspace.ProviderTreeSource);
        }

        SyncProviderChildGrid();
        RefreshResultHierarchyPath();
        SyncXmlSurface();
        SyncHtmlSurface();
        ResetHelpArticleScroll(force: true);
        SyncOutputPropertiesLayout();
        RefreshConsoleFit();
        SyncChartSizeColumn();
        SyncChartSelection();
        SyncHostPrompt(focusNewRequest: false);
        RestoreConsoleViewport();
    }

    private void OnTrackedRunspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RunspaceTabViewModel.ConsoleDisplaySettings)) RefreshConsoleFit();
        if (e.PropertyName == nameof(RunspaceTabViewModel.ChartDataRows))
        {
            SyncChartSizeColumn();
            if (_trackedRunspace?.HasChartData != true) ChartDetailsButton.Flyout?.Hide();
        }
        if (e.PropertyName is nameof(RunspaceTabViewModel.ChartDataRows) or nameof(RunspaceTabViewModel.SelectedChartDataRow)
            or nameof(RunspaceTabViewModel.ChartViewIndex) or nameof(RunspaceTabViewModel.ChartTypeOptions)
            or nameof(RunspaceTabViewModel.SelectedChartType)) SyncChartSelection();
        if (e.PropertyName == nameof(RunspaceTabViewModel.SelectedWorkspaceTab) &&
            _trackedRunspace?.SelectedWorkspaceTab != RunspaceWorkspaceTab.Chart)
        {
            ChartDetailsButton.Flyout?.Hide();
        }
        if (_replHistory is { } history && (!IsCurrentQuickCommandHistory(history) ||
            e.PropertyName == nameof(RunspaceTabViewModel.SelectedWorkspaceTab)))
            CloseQuickCommandHistory(restoreFocus: false);
        if (e.PropertyName == nameof(RunspaceTabViewModel.SelectedWorkspaceTab) &&
            _trackedRunspace?.SelectedWorkspaceTab != RunspaceWorkspaceTab.Xml)
        {
            XmlOutlineButton.Flyout?.Hide();
            XmlExportButton.Flyout?.Hide();
        }
        if (e.PropertyName == nameof(RunspaceTabViewModel.SelectedWorkspaceTab) &&
            _trackedRunspace?.SelectedWorkspaceTab != RunspaceWorkspaceTab.Console)
        {
            _restoringConsoleScrollback = null;
            CloseConsoleFind(restoreFocus: false);
        }
        else if (e.PropertyName == nameof(RunspaceTabViewModel.SelectedWorkspaceTab))
            RestoreConsoleViewport();
        if (e.PropertyName == nameof(RunspaceTabViewModel.HelpContent)) ResetHelpArticleScroll();
        if (e.PropertyName == nameof(RunspaceTabViewModel.SelectedWorkspaceTab))
        {
            if (_trackedRunspace?.SelectedWorkspaceTab == RunspaceWorkspaceTab.Help)
                ResetHelpArticleScroll(force: true);
            else
            {
                HelpSectionsButton.Flyout?.Hide();
                CloseHelpFind(restoreFocus: false);
            }
        }
        UpdateResultsFindContext(e.PropertyName);
        if (e.PropertyName is nameof(RunspaceTabViewModel.SelectedWorkspaceTab) or nameof(RunspaceTabViewModel.ShowHierarchicalResults)
            or nameof(RunspaceTabViewModel.HierarchicalResultsTreeSource) or nameof(RunspaceTabViewModel.SelectedHierarchicalResultNode))
        {
            RefreshResultHierarchyPath();
        }
        if (e.PropertyName is nameof(RunspaceTabViewModel.SelectedWorkspaceTab) or nameof(RunspaceTabViewModel.ShowGroupedResults)
            or nameof(RunspaceTabViewModel.GroupedResultsTreeSource))
            ++_resultColumnJumpRevision;
        if (_resultColumnChooser is { } columns && !IsCurrentColumnChooser(columns))
        {
            CloseResultColumnChooser();
        }
        if (_resultFilter is { } filter && !IsCurrentResultFilter(filter))
        {
            CloseResultFilter();
        }
        if (_resultColumnFiltersWindow is { IsVisible: true } columnsDialog &&
            (_viewModel is not { } owner || _trackedRunspace is not { } capture || !owner.CanFilterGroupedResults(capture)))
        {
            columnsDialog.Close();
        }
        if (e.PropertyName is nameof(RunspaceTabViewModel.SelectedWorkspaceTab) or nameof(RunspaceTabViewModel.ShowGroupedResults)
            or nameof(RunspaceTabViewModel.GroupedResultsTreeSource) or nameof(RunspaceTabViewModel.AuthoredResultGroupKeys))
        {
            EndResultGroupDrag();
        }

        if (e.PropertyName == nameof(RunspaceTabViewModel.PendingHostPrompt))
        {
            SyncHostPrompt(focusNewRequest: true);
        }

        if (e.PropertyName is nameof(RunspaceTabViewModel.SelectedWorkspaceTab) or nameof(RunspaceTabViewModel.ShowGroupedResults))
        {
            _resultHeaderFocusRequest++;
            _groupChildRevealRequest++;
            InvalidateResultRowActions();
        }
        else if (e.PropertyName is nameof(RunspaceTabViewModel.GroupedResultsTreeSource) or nameof(RunspaceTabViewModel.HierarchicalResultsTreeSource))
        {
            InvalidateResultRowActions();
        }

        if (_resultSortOwner is not null && e.PropertyName is nameof(RunspaceTabViewModel.ActiveResultSort)
            or nameof(RunspaceTabViewModel.GroupedResultsTreeSource) or nameof(RunspaceTabViewModel.SelectedWorkspaceTab)
            or nameof(RunspaceTabViewModel.ShowGroupedResults))
        {
            RefreshResultSortFlyout();
        }

        if (_resultGroupOwner is not null && e.PropertyName is nameof(RunspaceTabViewModel.AuthoredResultGroupKeys)
            or nameof(RunspaceTabViewModel.GroupedResultsTreeSource) or nameof(RunspaceTabViewModel.SelectedWorkspaceTab)
            or nameof(RunspaceTabViewModel.ShowGroupedResults))
        {
            RefreshResultGroupFlyout();
        }

        if (e.PropertyName is nameof(RunspaceTabViewModel.SelectedWorkspaceTab) or nameof(RunspaceTabViewModel.ProviderTreeSource))
        {
            InvalidateProviderRowActions();
            CloseCompactProviderAddress();
        }
        else if (e.PropertyName == nameof(RunspaceTabViewModel.ProviderChildFilterText))
        {
            InvalidateProviderRowActions();
        }
        else if (e.PropertyName == nameof(RunspaceTabViewModel.SelectedProviderChild))
        {
            SyncProviderChildGrid();
        }

        if (e.PropertyName is nameof(RunspaceTabViewModel.IsPropertiesDockedInOutput) or nameof(RunspaceTabViewModel.IsOutputPropertiesVisibilityRequested))
        {
            SyncOutputPropertiesLayout();
            return;
        }

        if (e.PropertyName == nameof(RunspaceTabViewModel.CommandText))
        {
            ResetCommandSuggestionPopup();
            return;
        }

        if (e.PropertyName is nameof(RunspaceTabViewModel.IsBusy) or nameof(RunspaceTabViewModel.IsDebuggerStopped) or
            nameof(RunspaceTabViewModel.DebuggerCommandContextVersion) or nameof(RunspaceTabViewModel.SelectedCallStackFrame) or
            nameof(RunspaceTabViewModel.SelectedWorkspaceTab) or nameof(RunspaceTabViewModel.IsWatchResumePending) or
            nameof(RunspaceTabViewModel.PendingHostPrompt))
        {
            DismissCommandSignatureHelp();
        }

        if (e.PropertyName == nameof(RunspaceTabViewModel.SelectedCommandSuggestion))
        {
            if (_trackedRunspace?.SelectedCommandSuggestion is null)
            {
                _commandSuggestionExplicitlySelected = false;
            }

            UpdateCommandSuggestionPopup();
            return;
        }

        if (e.PropertyName is nameof(RunspaceTabViewModel.ConsoleTranscript)
            or nameof(RunspaceTabViewModel.IsBusy)
            or nameof(RunspaceTabViewModel.SelectedTranscriptBlock))
        {
            ScheduleConsoleFollow();
            return;
        }

        if (e.PropertyName == nameof(RunspaceTabViewModel.XmlPreview))
        {
            SyncXmlSurface();
            return;
        }

        if (e.PropertyName == nameof(RunspaceTabViewModel.HtmlSurfaceVersion))
        {
            SyncHtmlSurface();
            return;
        }

        if (e.PropertyName == nameof(RunspaceTabViewModel.ProviderTreeSource))
        {
            AttachProviderSource(_trackedRunspace?.ProviderTreeSource);
        }
    }

    private void AttachProviderSource(HierarchicalTreeDataGridSource<ProviderItemViewModel>? source)
    {
        if (ReferenceEquals(_trackedProviderSource, source))
        {
            return;
        }

        if (_trackedProviderSource?.RowSelection is not null)
        {
            _trackedProviderSource.RowSelection.SelectionChanged -= OnProviderSelectionChanged;
        }

        _trackedProviderSource = source;

        if (_trackedProviderSource?.RowSelection is not null)
        {
            _trackedProviderSource.RowSelection.SelectionChanged += OnProviderSelectionChanged;
        }
    }

    private void OnProviderSelectionChanged(object? sender, TreeSelectionModelSelectionChangedEventArgs<ProviderItemViewModel> e)
    {
        if (_trackedRunspace is { } runspace &&
            _trackedProviderSource?.RowSelection is { SelectedItem: ProviderItemViewModel { IsPlaceholder: false } item } selection &&
            ReferenceEquals(sender, selection))
        {
            runspace.SelectedProvider = item;
        }
    }

    private void OnTranscriptBlocksChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnConsoleFindCorpusChanged(e);
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var block in _subscribedTranscriptBlocks.ToArray()) DetachTranscriptBlock(block);
            if (_trackedRunspace is { } owner)
                foreach (var block in owner.TranscriptBlocks) AttachTranscriptBlock(block);
        }
        if (e.OldItems is not null)
        {
            foreach (var item in e.OldItems.OfType<ConsoleTranscriptBlockViewModel>())
            {
                DetachTranscriptBlock(item);
            }
        }

        if (e.NewItems is not null)
        {
            foreach (var item in e.NewItems.OfType<ConsoleTranscriptBlockViewModel>())
            {
                AttachTranscriptBlock(item);
            }
        }

        ScheduleConsoleFollow();
    }

    internal event Action? RevealRunspaceRequested;

    public bool FocusCommandEntry()
    {
        if (_trackedRunspace is null) return false;
        RevealRunspaceRequested?.Invoke();
        CloseQuickCommandHistory(restoreFocus: false);
        CommandBox.Focus();
        return CommandBox.IsFocused;
    }

    public bool CommandEntryHasFocus => CommandBox.IsFocused || CommandBox.IsKeyboardFocusWithin;

    internal void DismissCommandEntryAssist()
    {
        CloseQuickCommandHistory(restoreFocus: false);
        DismissCommandSuggestions();
        DismissCommandSignatureHelp();
    }

    internal void FocusRecalledCommand()
    {
        FocusCommandEntry();
        ApplyCommandHistoryCaret();
    }

    private void ApplyCommandHistoryCaret()
    {
        if (_trackedRunspace is { } runspace)
            CommandBox.CaretIndex = Math.Clamp(runspace.CommandCaretIndex, 0, CommandBox.Text?.Length ?? 0);
        DismissCommandEntryAssist();
    }

    internal ContextHelpSource GetCommandEntryHelpSource() =>
        new(CommandBox.Text ?? string.Empty, CommandBox.CaretIndex, CommandBox.SelectedText);

    public bool FocusTranscriptHistory(bool latest = false)
    {
        if (_trackedRunspace is null)
        {
            return false;
        }

        RevealRunspaceRequested?.Invoke();

        if (latest)
        {
            _trackedRunspace.SelectLatestTranscriptBlock();
        }

        TranscriptHistoryList.Focus();
        BringSelectedTranscriptBlockIntoView();
        return TranscriptHistoryList.IsFocused;
    }

    private async Task FollowConsoleOutputToBottomAsync(RunspaceTabViewModel owner)
    {
        if (!CanFollowConsole(owner)) return;
        if (owner.TranscriptBlocks.LastOrDefault() is { } latestBlock)
        {
            TranscriptHistoryList.ScrollIntoView(latestBlock);
        }

        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Render);
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);

        ApplyTranscriptScrollToBottom(owner);

        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Render);
        ApplyTranscriptScrollToBottom(owner);
    }

    private bool CanFollowConsole(RunspaceTabViewModel owner) =>
        ReferenceEquals(owner, _trackedRunspace) && !owner.IsConsoleScrollPaused &&
        owner.SelectedWorkspaceTab == RunspaceWorkspaceTab.Console &&
        TranscriptHistoryList.IsEffectivelyVisible && _consoleFindHit is null &&
        (owner.SelectedTranscriptBlock is null || ReferenceEquals(owner.SelectedTranscriptBlock, owner.TranscriptBlocks.LastOrDefault()));

    private void ApplyTranscriptScrollToBottom(RunspaceTabViewModel owner)
    {
        if (!CanFollowConsole(owner)) return;
        var scrollViewer = FindTranscriptScrollViewer();
        if (scrollViewer is null)
        {
            return;
        }

        ScrollTranscriptToEnd(scrollViewer);
    }

    private void OnTranscriptScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_trackedRunspace is not { SelectedWorkspaceTab: RunspaceWorkspaceTab.Console } owner ||
            e.Source is not ScrollViewer scroll || !ReferenceEquals(scroll.TemplatedParent, TranscriptHistoryList) ||
            !TranscriptHistoryList.IsEffectivelyVisible || !ReferenceEquals(TranscriptHistoryList.ItemsSource, owner.TranscriptBlocks))
        {
            return;
        }

        if (owner.IsConsoleScrollPaused)
        {
            if (_restoringConsoleScrollback is null && e.OffsetDelta != default)
                owner.ConsoleScrollbackOffset = scroll.Offset;
            return;
        }

        if (!CanFollowConsole(owner) || (e.ExtentDelta.Y == 0 && e.ViewportDelta.Y == 0))
        {
            return;
        }

        // Use the geometry before reflow; otherwise a resize that creates overflow looks like scrollback.
        var end = scroll.Extent.Height - scroll.Viewport.Height;
        var previousEnd = Math.Max(0, end - e.ExtentDelta.Y + e.ViewportDelta.Y);
        var previousOffset = scroll.Offset.Y - e.OffsetDelta.Y;
        if (previousOffset >= previousEnd - 1 && scroll.Offset.Y >= previousEnd - 1 && scroll.Offset.Y < end - 1)
        {
            ScrollTranscriptToEnd(scroll);
        }
    }

    private static void ScrollTranscriptToEnd(ScrollViewer scroll) =>
        scroll.Offset = new Vector(scroll.Offset.X, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height));

    private ScrollViewer? FindTranscriptScrollViewer()
    {
        return TranscriptHistoryList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
    }

    private void AttachTranscriptBlock(ConsoleTranscriptBlockViewModel block)
    {
        if (!_subscribedTranscriptBlocks.Add(block)) return;
        block.PropertyChanged += OnTranscriptBlockPropertyChanged;
        block.Entries.CollectionChanged += OnTranscriptEntriesChanged;
    }

    private void DetachTranscriptBlock(ConsoleTranscriptBlockViewModel block)
    {
        if (!_subscribedTranscriptBlocks.Remove(block)) return;
        block.PropertyChanged -= OnTranscriptBlockPropertyChanged;
        block.Entries.CollectionChanged -= OnTranscriptEntriesChanged;
    }

    private void OnTranscriptBlockPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ConsoleTranscriptBlockViewModel.CommandText) or nameof(ConsoleTranscriptBlockViewModel.PromptText) or
            nameof(ConsoleTranscriptBlockViewModel.CompletionPromptText))
            QueueConsoleFind();
        if (e.PropertyName is nameof(ConsoleTranscriptBlockViewModel.IsExpanded)
            or nameof(ConsoleTranscriptBlockViewModel.CompletionPromptText)
            or nameof(ConsoleTranscriptBlockViewModel.CommandText)
            or nameof(ConsoleTranscriptBlockViewModel.PromptText)
            or nameof(ConsoleTranscriptBlockViewModel.OutputTranscriptText))
        {
            ScheduleConsoleFollow();
        }
    }

    private void OnTranscriptEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnConsoleFindCorpusChanged(e);
        ScheduleConsoleFollow();
    }

    private void ScheduleConsoleFollow()
    {
        if (_consoleFollowQueued || _trackedRunspace is not { IsConsoleScrollPaused: false } owner) return;
        _consoleFollowQueued = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
        {
            _consoleFollowQueued = false;
            if (ReferenceEquals(owner, _trackedRunspace))
                await FollowConsoleOutputToBottomAsync(owner);
            else
                ScheduleConsoleFollow();
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    private async void OnCommandBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        if (IsQuickHistoryGesture(e) && OpenQuickCommandHistory())
        {
            e.Handled = true;
            return;
        }

        if (CommandSuggestionPopup.IsOpen && CommandSuggestionDetails.TryPageDetails(e))
        {
            return;
        }

        if (e.Key == Key.Space && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
        {
            e.Handled = true;
            await ShowCommandSignatureHelpAsync(viewModel);
            return;
        }

        if (TryHandleCommandSignatureKey(e))
        {
            return;
        }

        if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.Control)
        {
            e.Handled = true;
            DismissCommandSignatureHelp();
            ResetCommandSuggestionPopup();
            await viewModel.ForceRefreshCommandSuggestionsAsync();
            return;
        }

        if (e.KeyModifiers != KeyModifiers.None)
        {
            if (e.Key == Key.Enter && CommandBox.AcceptsReturn)
            {
                if (e.KeyModifiers == KeyModifiers.Shift)
                {
                    // Let TextBox insert its native newline as an undoable edit.
                    DismissCommandSuggestions();
                    DismissCommandSignatureHelp();
                }
                else
                {
                    e.Handled = true;
                }
            }
            return;
        }

        if (e.Key == Key.Escape && (_pendingCommandSuggestion is not null || !_commandSuggestionsDismissed &&
            !string.IsNullOrWhiteSpace(CommandBox.Text)))
        {
            e.Handled = true;
            viewModel.CancelPausedCommandCompletion();
            DismissCommandSuggestions();
            return;
        }

        if (_pendingCommandSuggestion is not null && e.Key is Key.Tab or Key.Enter)
        {
            e.Handled = true;
            return;
        }

        if (CommandSuggestionPopup.IsOpen)
        {
            if (TryMoveCommandSuggestionSelection(e.Key))
            {
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Tab || (e.Key == Key.Enter && _commandSuggestionExplicitlySelected))
            {
                e.Handled = true;
                await AcceptCommandSuggestionAsync();
                return;
            }
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            DismissCommandSuggestions();
            DismissCommandSignatureHelp();
            if (viewModel.RunCommandCommand.CanExecute(null))
            {
                await viewModel.RunCommandCommand.ExecuteAsync(null);
            }
        }
        else if (e.Key is Key.Up or Key.Down && ShouldUseCommandArrowsForHistory(viewModel.SelectedRunspace) &&
                 viewModel.TryMoveCommandHistory(e.Key == Key.Up ? -1 : 1))
        {
            e.Handled = true;
            ApplyCommandHistoryCaret();
        }
    }

    private bool ShouldUseCommandArrowsForHistory(RunspaceTabViewModel? runspace) =>
        !CommandBox.AcceptsReturn || CommandBox.GetLineCount() <= 1 ||
        runspace?.IsNavigatingCommandHistory == true && CommandBox.CaretIndex == CommandBox.Text?.Length &&
            CommandBox.SelectionStart == CommandBox.SelectionEnd;

    private Rect GetCommandCaretPlacement()
    {
        var box = CommandBox.Bounds;
        if (CommandBox.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault() is not { } presenter)
            return new(0, 0, 1, box.Height);

        var layout = presenter.TextLayout;
        var hit = layout.HitTestTextPosition(CommandBox.CaretIndex);
        if (presenter.TranslatePoint(hit.TopLeft, CommandBox) is not { } point)
            return new(0, 0, 1, box.Height);

        var x = Math.Clamp(point.X, 0, Math.Max(0, box.Width - 1));
        if (!CommandBox.AcceptsReturn || layout.TextLines.Count <= 1 || box.Height <= 1)
            return new(x, 0, 1, box.Height);

        var top = Math.Clamp(point.Y, 0, box.Height - 1);
        var bottom = Math.Clamp(point.Y + hit.Height, top + 1, box.Height);
        return new(x, top, 1, bottom - top);
    }

    private void UpdateCommandSuggestionPopup()
    {
        if (_commandSuggestionsDismissed || _commandSignatureScope is not null || !CommandBox.IsFocused ||
            _trackedRunspace is not { SelectedCommandSuggestion: not null } runspace ||
            runspace.CommandCaretIndex != CommandBox.CaretIndex ||
            !string.Equals(runspace.CommandText, CommandBox.Text, StringComparison.Ordinal))
        {
            CommandSuggestionPopup.IsOpen = false;
            return;
        }

        if (TopLevel.GetTopLevel(CommandBox) is not { } topLevel ||
            CommandBox.TranslatePoint(default, topLevel) is not { } origin ||
            CommandBox.Bounds.Width <= 0 || CommandBox.Bounds.Height <= 0)
        {
            return;
        }

        var caret = GetCommandCaretPlacement();
        var width = Math.Min(CompletionPopupPlacement.PreferredWidth, topLevel.ClientSize.Width);
        var anchorX = CompletionPopupPlacement.ConstrainAnchorX(caret.X, CommandBox.Bounds.Width, width);
        var spaceAbove = origin.Y + caret.Y;
        var spaceBelow = topLevel.ClientSize.Height - origin.Y - caret.Bottom;

        CommandSuggestionPopup.PlacementRect = new Rect(anchorX, caret.Y, 1, caret.Height);
        CommandSuggestionPopup.Width = width;
        CommandSuggestionPopup.MaxHeight = Math.Clamp(Math.Max(spaceAbove, spaceBelow), 0, 168);
        CommandSuggestionDetails.IsVisible = CommandSuggestionPopup.MaxHeight >= CommandSuggestionDetails.MaxHeight + 24;
        CommandSuggestionPopup.IsOpen = CommandSuggestionPopup.Width > 0 && CommandSuggestionPopup.MaxHeight >= 28;
    }

    private bool TryMoveCommandSuggestionSelection(Key key)
    {
        var count = SuggestionList.ItemCount;
        if (count == 0)
        {
            return false;
        }

        var current = Math.Max(0, SuggestionList.SelectedIndex);
        var next = key switch
        {
            Key.Up => current - 1,
            Key.Down => current + 1,
            Key.PageUp => current - GetCommandSuggestionPageSize(count),
            Key.PageDown => current + GetCommandSuggestionPageSize(count),
            Key.Home => 0,
            Key.End => count - 1,
            _ => (int?)null
        };
        if (next is not { } index)
        {
            return false;
        }
        _commandSuggestionExplicitlySelected = true;
        SuggestionList.SelectedIndex = Math.Clamp(index, 0, count - 1);
        SuggestionList.ScrollIntoView(SuggestionList.SelectedIndex);
        return true;
    }

    private int GetCommandSuggestionPageSize(int count)
    {
        // The selected details can change the available list height. Read the current viewport.
        return SuggestionList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is
            { Viewport.Height: > 0, Extent.Height: > 0 } scroll
            ? Math.Clamp((int)Math.Ceiling(count * Math.Min(1, scroll.Viewport.Height / scroll.Extent.Height)), 1, count)
            : 1;
    }

    private void OnSuggestionListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(SuggestionList).Properties.IsLeftButtonPressed && IsSuggestionItem(e.Source))
        {
            _commandSuggestionExplicitlySelected = true;
        }
    }

    private async void OnSuggestionListDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (IsSuggestionItem(e.Source))
        {
            await AcceptCommandSuggestionAsync();
        }
    }

    private static bool IsSuggestionItem(object? source) =>
        source is ListBoxItem || source is Visual visual && visual.FindAncestorOfType<ListBoxItem>() is not null;

    private long _commandSuggestionEpoch;
    private long? _pendingCommandSuggestion;

    private async Task AcceptCommandSuggestionAsync()
    {
        if (!CommandSuggestionPopup.IsOpen || _viewModel is not { } owner || _trackedRunspace is not { } runspace ||
            runspace.SelectedCommandSuggestion?.Item is not { } item) return;

        DismissCommandSuggestions();
        var epoch = _commandSuggestionEpoch;
        var caret = CommandBox.CaretIndex;
        _pendingCommandSuggestion = epoch;
        try
        {
            if (await owner.ApplySelectedCommandSuggestionAsync(caret, IsCurrent) is not { } result) return;
            CommandBox.CaretIndex = result.CaretIndex;
            if (item.Kind == CompletionKind.Method && item.CompletionText.EndsWith('('))
                _ = TryOpenCommandMethodSignatureAsync();
        }
        finally { if (_pendingCommandSuggestion == epoch) _pendingCommandSuggestion = null; }

        bool IsCurrent() => epoch == _commandSuggestionEpoch && ReferenceEquals(owner, _viewModel) &&
            ReferenceEquals(_trackedRunspace, runspace) && CommandBox.IsFocused && CommandBox.CaretIndex == caret;
    }

    private void ResetCommandSuggestionPopup(bool dismissed = false)
    {
        _commandSuggestionEpoch++;
        _pendingCommandSuggestion = null;
        _commandSuggestionsDismissed = dismissed;
        _commandSuggestionExplicitlySelected = false;
        CommandSuggestionPopup.IsOpen = false;
    }

    // A completion already in flight may still publish for the unchanged draft.
    private void DismissCommandSuggestions() => ResetCommandSuggestionPopup(dismissed: true);

    private void OnCommandBoxCaretIndexChanged(int caretIndex)
    {
        if (_trackedRunspace is not null && _trackedRunspace.CommandCaretIndex != caretIndex)
        {
            ResetCommandSuggestionPopup();
            _trackedRunspace.CommandCaretIndex = caretIndex;
            OnCommandSignatureInputChanged(caretChanged: true);
        }
    }

    private void OnTranscriptHistorySelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_trackedRunspace is { } owner && TranscriptHistoryList.SelectedItem is ConsoleTranscriptBlockViewModel block &&
            ReferenceEquals(TranscriptHistoryList.ItemsSource, owner.TranscriptBlocks) && owner.TranscriptBlocks.Contains(block))
        {
            owner.SelectTranscriptBlock(block);
            BringSelectedTranscriptBlockIntoView();
        }
    }

    private void BringSelectedTranscriptBlockIntoView()
    {
        if (_consoleFindHit is not null || _restoringConsoleScrollback is not null ||
            _trackedRunspace?.SelectedTranscriptBlock is null)
        {
            return;
        }

        TranscriptHistoryList.ScrollIntoView(_trackedRunspace.SelectedTranscriptBlock);
    }

    private void OnTranscriptToggleClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ConsoleTranscriptBlockViewModel block } && _trackedRunspace is not null)
        {
            _trackedRunspace.SelectTranscriptBlock(block);
            block.IsExpanded = !block.IsExpanded;
            BringSelectedTranscriptBlockIntoView();
            e.Handled = true;
        }
    }

    private void OnTranscriptHistoryKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel ||
            e.Source is Button { Name: "TranscriptRuntimeErrorsButton" })
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Up:
                e.Handled = viewModel.TryMoveTranscriptHistory(-1);
                break;
            case Key.Down:
                e.Handled = viewModel.TryMoveTranscriptHistory(1);
                break;
            case Key.Left:
                e.Handled = viewModel.TryCollapseSelectedTranscriptHistory();
                break;
            case Key.Right:
                e.Handled = viewModel.TryExpandSelectedTranscriptHistory();
                break;
            case Key.Home:
                e.Handled = viewModel.TryFocusOldestTranscriptHistory();
                break;
            case Key.End:
                e.Handled = viewModel.TryFocusLatestTranscriptHistory();
                break;
            case Key.Enter:
                e.Handled = viewModel.TryToggleSelectedTranscriptHistory();
                break;
        }

        if (e.Handled)
        {
            BringSelectedTranscriptBlockIntoView();
        }
    }
}
