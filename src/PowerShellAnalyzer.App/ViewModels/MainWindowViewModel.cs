using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Management.Automation;
using System.Text;
using System.Threading.Channels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using CommunityToolkit.Mvvm.Input;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.App.Models;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel : ViewModelBase, IAsyncDisposable
{
    private static readonly TimeSpan EventBatchInterval = TimeSpan.FromMilliseconds(33);
    private const int EventBatchSize = 32;
    private readonly Avalonia.Threading.Dispatcher _uiDispatcher = Avalonia.Threading.Dispatcher.UIThread;
    private volatile bool _isDisposing;
    private Task? _disposeTask;
    private readonly IChartProjectionService _chartProjectionService;
    private readonly string _artifactRoot;
    private CancellationTokenSource? _commandCompletionRefresh;
    private readonly ICommandTextEditService _commandTextEditService;
    private readonly ICommentHelpScaffoldService _commentHelpScaffoldService;
    private readonly IHtmlPresentationService _htmlPresentationService;
    private readonly IObjectDisplayTextService _objectDisplayTextService;
    private readonly IOnlineHelpEnrichmentService _onlineHelpEnrichmentService;
    private readonly Dictionary<RunspaceTabViewModel, ConsoleTranscriptBlockViewModel> _activeTranscriptBlocks = [];
    private readonly HashSet<RunspaceTabViewModel> _resultPresentationSync = [];
    private readonly IResultTableProjectionService _resultTableProjectionService;
    private readonly GroupedResultLayoutBuilder _groupedResultLayout;
    private readonly IRegionExecutionService _regionExecutionService;
    private readonly IPowerShellSessionManager _sessionManager;
    private readonly ISnippetCatalog _snippetCatalog;
    private readonly IWorkspaceFileService _workspaceFileService;
    private readonly IWorkspaceTrashService _workspaceTrashService;
    private readonly IWorkspaceFileDiscovery _workspaceFileDiscovery;
    private readonly IWorkspaceTextSearch _workspaceTextSearch;
    private readonly WorkspaceSymbolIndex _workspaceSymbolIndex;
    private readonly IXmlPresentationService _xmlPresentationService;
    private bool _initialized;
    private int _untitledDocumentCounter = 1;

    public MainWindowViewModel(
        IPowerShellSessionManager sessionManager,
        IChartProjectionService chartProjectionService,
        ICommandTextEditService commandTextEditService,
        IHtmlPresentationService htmlPresentationService,
        IOnlineHelpEnrichmentService onlineHelpEnrichmentService,
        IObjectDisplayTextService objectDisplayTextService,
        IResultTableProjectionService resultTableProjectionService,
        IResultsSnapshotStore resultsSnapshotStore,
        IResultsLayoutStore resultsLayoutStore,
        IRegionExecutionService regionExecutionService,
        IParagraphExecutionService paragraphExecutionService,
        ISnippetCatalog snippetCatalog,
        IWorkspaceFileService workspaceFileService,
        IWorkspaceTrashService workspaceTrashService,
        IWorkspaceFileDiscovery workspaceFileDiscovery,
        IWorkspaceTextSearch workspaceTextSearch,
        WorkspaceSymbolIndex workspaceSymbolIndex,
        WorkspaceDiagnosticsService workspaceDiagnostics,
        IWorkspaceSessionStore workspaceSessionStore,
        IDebuggerWatchWorkspaceStore watchWorkspaceStore,
        IRecentWorkspaceStore recentWorkspaceStore,
        ISavedCommandHistoryStore savedCommandHistoryStore,
        IXmlPresentationService xmlPresentationService,
        IBreakpointWorkspaceStore breakpointWorkspaceStore,
        IEditorAliasPreferenceStore editorAliasPreferenceStore,
        IEditorAppearanceStore editorAppearanceStore,
        IUserSnippetStore userSnippetStore,
        ISnippetExchange snippetExchange,
        IRunspaceProfileStore runspaceProfileStore,
        IScriptLaunchProfileStore scriptLaunchProfileStore,
        IScriptParseService scriptParseService,
        ICommentHelpScaffoldService commentHelpScaffoldService,
        IOwnedScriptDebugLauncher ownedScriptDebugLauncher,
        string artifactRoot,
        bool persistBreakpoints = false,
        WorkspaceSessionPersistence workspaceSessionPersistence = WorkspaceSessionPersistence.Disabled,
        GroupedResultLayoutBuilder? groupedResultLayout = null,
        IWorkspaceGitService? workspaceGit = null)
    {
        _sessionManager = sessionManager;
        _chartProjectionService = chartProjectionService;
        _commandTextEditService = commandTextEditService;
        _htmlPresentationService = htmlPresentationService;
        _onlineHelpEnrichmentService = onlineHelpEnrichmentService;
        _objectDisplayTextService = objectDisplayTextService;
        _resultTableProjectionService = resultTableProjectionService;
        _groupedResultLayout = groupedResultLayout ?? new();
        _resultsSnapshotStore = resultsSnapshotStore;
        _resultsLayoutStore = resultsLayoutStore;
        _regionExecutionService = regionExecutionService;
        _paragraphExecutionService = paragraphExecutionService;
        _snippetCatalog = snippetCatalog;
        _userSnippetStore = userSnippetStore;
        _snippetExchange = snippetExchange;
        _runspaceProfileStore = runspaceProfileStore;
        _scriptLaunchProfileStore = scriptLaunchProfileStore;
        _workspaceFileService = workspaceFileService;
        _workspaceTrashService = workspaceTrashService;
        _workspaceFileDiscovery = workspaceFileDiscovery;
        _workspaceTextSearch = workspaceTextSearch;
        _workspaceGit = workspaceGit;
        _workspaceSymbolIndex = workspaceSymbolIndex;
        _workspaceSessionStore = workspaceSessionStore;
        _watchWorkspaceStore = watchWorkspaceStore;
        _recentWorkspaceStore = recentWorkspaceStore;
        _savedCommandHistoryStore = savedCommandHistoryStore;
        WorkspaceSessionEnabled = workspaceSessionPersistence == WorkspaceSessionPersistence.Enabled;
        ToggleWorkspaceCrashRecoveryCommand = new AsyncRelayCommand(ToggleCrashRecoveryAsync, CanToggleCrashRecovery);
        _xmlPresentationService = xmlPresentationService;
        _artifactRoot = artifactRoot;
        _breakpointWorkspaceStore = breakpointWorkspaceStore;
        _editorAliasPreferenceStore = editorAliasPreferenceStore;
        _editorAppearanceStore = editorAppearanceStore;
        _ownedScriptDebugLauncher = ownedScriptDebugLauncher;
        _persistBreakpoints = persistBreakpoints;

        RunCommandCommand = new AsyncRelayCommand(RunCommandAsync, () => SelectedRunspace is { IsPausedWatchActive: false } tab &&
            (!tab.IsStartingProfile || tab.IsDebuggerStopped));
        RunDocumentCommand = new AsyncRelayCommand(RunDocumentAsync, CanRunAgainstDocument);
        RunParagraphCommand = new AsyncRelayCommand(RunParagraphAsync, CanRunCurrentInlineSource);
        RunSingleLineCommand = new AsyncRelayCommand(RunSingleLineAsync, CanRunCurrentInlineSource);
        NewDocumentCommand = new RelayCommand(CreateNewDocument);
        NavigateSourceBackCommand = new RelayCommand(() => NavigateSourceHistory(forward: false), () => _canNavigateSourceBack);
        NavigateSourceForwardCommand = new RelayCommand(() => NavigateSourceHistory(forward: true), () => _canNavigateSourceForward);
        NavigateToLastEditCommand = new RelayCommand(NavigateToLastEdit, () => !_isDisposing && _lastEditorEdits.Count > 0);
        TrackDocumentTabOrder();
        Documents.CollectionChanged += OnSourceNavigationDocumentsChanged;
        Documents.CollectionChanged += OnOpenDiskDocumentsChanged;
        CloseSelectedDocumentCommand = new AsyncRelayCommand(() => CloseDocumentAsync(SelectedDocument), CanCloseSelectedDocument);
        ReopenClosedEditorCommand = new AsyncRelayCommand(ReopenClosedEditorAsync, CanReopenClosedEditor);
        CloseDocumentCommand = new AsyncRelayCommand<DocumentTabViewModel?>(CloseDocumentAsync);
        CloseOtherDocumentsCommand = new AsyncRelayCommand<DocumentTabViewModel?>(CloseOtherDocumentsAsync);
        RevertSelectedDocumentCommand = new AsyncRelayCommand(() => RevertSelectedDocumentAsync(), CanRevertSelectedDocument);
        DebugDocumentCommand = new AsyncRelayCommand(DebugDocumentAsync, CanStartDocumentDebugger);
        StartOrContinueDebugCommand = new AsyncRelayCommand(StartOrContinueDebugAsync, CanStartOrContinueDebug);
        RestartDebugCommand = new AsyncRelayCommand(RestartDebugAsync, CanRestartDebug);
        Documents.CollectionChanged += OnRestartDocumentsChanged;
        _scriptParseService = scriptParseService;
        _workspaceDiagnostics = workspaceDiagnostics;
        _commentHelpScaffoldService = commentHelpScaffoldService;
        Documents.CollectionChanged += OnParseDocumentsChanged;
        ParseDocumentCommand = new AsyncRelayCommand(
            ParseDocumentAsync, () => !_isDisposing && SelectedDocument is not null,
            AsyncRelayCommandOptions.AllowConcurrentExecutions);
        ToggleBreakpointCommand = new AsyncRelayCommand<int?>(ToggleBreakpointAsync, _ => CanToggleLineBreakpoint());
        ToggleWorkspaceBreakpointMuteCommand = new AsyncRelayCommand(ToggleWorkspaceBreakpointMuteAsync, CanToggleWorkspaceBreakpointMute);
        ToggleBreakpointEnabledCommand = new AsyncRelayCommand<BreakpointViewModel?>(
            breakpoint => ChangeBreakpointAsync(breakpoint, remove: false), CanChangeBreakpoint);
        RemoveBreakpointCommand = new AsyncRelayCommand<BreakpointViewModel?>(
            breakpoint => ChangeBreakpointAsync(breakpoint, remove: true), CanChangeBreakpoint);
        ToggleBookmarkCommand = new AsyncRelayCommand(ToggleBookmarkAsync, CanExecuteAgainstDocument);
        NextBookmarkCommand = new AsyncRelayCommand(() => MoveToBookmarkAsync(1), CanNavigateBookmarks);
        PreviousBookmarkCommand = new AsyncRelayCommand(() => MoveToBookmarkAsync(-1), CanNavigateBookmarks);
        Documents.CollectionChanged += OnBookmarkDocumentsChanged;
        TogglePropertyPaneCommand = new AsyncRelayCommand(TogglePropertyPaneAsync);
        StopCommand = new AsyncRelayCommand(StopAsync, CanStopOrCancelDebuggerCommand);
        NewRunspaceCommand = new AsyncRelayCommand(NewRunspaceAsync, () => Runspaces.Count > 0 && CanChangeRunspaceList);
        RefreshProvidersCommand = new AsyncRelayCommand(RefreshProvidersAsync, CanExecuteAgainstRunspace);
        LoadHelpCommand = new AsyncRelayCommand(LoadHelpAsync, CanExecuteAgainstRunspace, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        ToggleHelpTopicsCommand = new AsyncRelayCommand<string>(ShowHelpTopicsAsync, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        RefreshHelpTopicsCommand = new AsyncRelayCommand(RefreshHelpTopicsAsync, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        OpenHelpTopicCommand = new AsyncRelayCommand<HelpTopic>(OpenHelpTopicAsync, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        HelpBackCommand = new RelayCommand(() => NavigateHelp(-1));
        HelpForwardCommand = new RelayCommand(() => NavigateHelp(1));
        OpenHelpOnlineCommand = new AsyncRelayCommand(OpenHelpOnlineAsync, CanOpenHelpOnline);
        OpenHelpLinkCommand = new AsyncRelayCommand<string?>(OpenHelpLinkAsync);
        RunRegion1Command = CreateRegionCommand(1);
        RunRegion2Command = CreateRegionCommand(2);
        RunRegion3Command = CreateRegionCommand(3);
        RunRegion4Command = CreateRegionCommand(4);
        RunRegion5Command = CreateRegionCommand(5);
        RunRegion6Command = CreateRegionCommand(6);
        RunRegion7Command = CreateRegionCommand(7);
        RunRegion8Command = CreateRegionCommand(8);
        RunRegion9Command = CreateRegionCommand(9);
        ContinueDebugCommand = new AsyncRelayCommand(() => ResumeDebuggerAsync(DebugResumeActionKind.Continue), CanResumeDebugger);
        PauseDebugCommand = new AsyncRelayCommand(PauseDebuggerAsync, CanPauseDebugger);
        StepIntoCommand = new AsyncRelayCommand(StepIntoAsync, CanStartOrContinueDebug);
        StepOverCommand = new AsyncRelayCommand(() => ResumeDebuggerAsync(DebugResumeActionKind.StepOver), CanResumeDebugger);
        StepOutCommand = new AsyncRelayCommand(() => ResumeDebuggerAsync(DebugResumeActionKind.StepOut), CanResumeDebugger);
        RunToCursorCommand = new AsyncRelayCommand(RunToCursorAsync, CanRunToCursor);
        ShowNextStatementCommand = new AsyncRelayCommand(
            ShowNextStatementAsync, CanShowNextStatement, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        DetachDebuggerCommand = new AsyncRelayCommand(DetachDebuggerAsync, CanDetachDebugger);
        EvaluateWatchExpressionCommand = new AsyncRelayCommand(EvaluateWatchExpressionAsync, CanAddOrUpdateWatchExpression);
        AddLocalToWatchCommand = new RelayCommand<DebuggerVariableViewModel?>(AddLocalToWatch, local => GetLocalWatchOwner(local) is not null);
        EvaluateWatchNowCommand = new AsyncRelayCommand(EvaluateWatchExpressionNowAsync, CanEvaluateWatchNow);
        TogglePinWatchEntryCommand = new RelayCommand<DebuggerWatchEntryViewModel?>(TogglePinWatchEntry);
        RefreshWatchEntryCommand = new AsyncRelayCommand<DebuggerWatchEntryViewModel?>(RefreshWatchEntryAsync, CanRefreshWatchEntry);
        EditWatchEntryCommand = new RelayCommand<DebuggerWatchEntryViewModel?>(EditWatchEntry);
        RemoveWatchEntryCommand = new RelayCommand<DebuggerWatchEntryViewModel?>(RemoveWatchEntry);
        MovePinnedWatchUpCommand = new RelayCommand<DebuggerWatchEntryViewModel?>(MovePinnedWatchUp);
        MovePinnedWatchDownCommand = new RelayCommand<DebuggerWatchEntryViewModel?>(MovePinnedWatchDown);
        RemoveWatchExpressionCommand = new RelayCommand(RemoveSelectedWatchExpression, CanRemoveSelectedWatchExpression);
        RefreshDebuggerStateCommand = new AsyncRelayCommand(RefreshSelectedDebuggerFrameAsync, CanExplicitlyRefreshWatches);
        ExportChartCommand = new AsyncRelayCommand(ExportChartAsync, CanExportChart);
        ExportChartImageCommand = new AsyncRelayCommand(ExportChartImageAsync, CanExportChartImage);
        ExportGroupedResultsCommand = new AsyncRelayCommand(ExportGroupedResultsAsync, CanExportGroupedResults);
        SaveResultsSnapshotCommand = new AsyncRelayCommand(SaveResultsSnapshotAsync, CanSaveResultsSnapshot);
        ToggleFileExplorerCommand = new RelayCommand(ToggleFileExplorer);
        RefreshFileExplorerCommand = new AsyncRelayCommand(
            RefreshFileExplorerAsync, CanRefreshFileExplorer, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        RevealActiveFileInExplorerCommand = new AsyncRelayCommand(
            RevealActiveFileInExplorerAsync, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        OpenSelectedProviderItemCommand = new AsyncRelayCommand(OpenSelectedProviderItemAsync, CanOpenSelectedProviderItem);
        ReloadSelectedProviderCommand = new AsyncRelayCommand(ReloadSelectedProviderAsync, CanReloadSelectedProvider);
        SetSelectedProviderLocationCommand = new AsyncRelayCommand(SetSelectedProviderLocationAsync,
            CanSetSelectedProviderLocation, AsyncRelayCommandOptions.AllowConcurrentExecutions);
    }

    public ObservableCollection<RunspaceTabViewModel> Runspaces { get; } = [];

    public ObservableCollection<DocumentTabViewModel> Documents { get; } = [];

    public IAsyncRelayCommand RunCommandCommand { get; }

    public IAsyncRelayCommand RunDocumentCommand { get; }

    public IAsyncRelayCommand RunParagraphCommand { get; }

    public IAsyncRelayCommand RunSingleLineCommand { get; }

    public IRelayCommand NewDocumentCommand { get; }

    public IAsyncRelayCommand CloseSelectedDocumentCommand { get; }

    public IAsyncRelayCommand<DocumentTabViewModel?> CloseDocumentCommand { get; }

    public IAsyncRelayCommand<DocumentTabViewModel?> CloseOtherDocumentsCommand { get; }

    public IAsyncRelayCommand RevertSelectedDocumentCommand { get; }

    public IAsyncRelayCommand DebugDocumentCommand { get; }

    public IAsyncRelayCommand StartOrContinueDebugCommand { get; }
    public IAsyncRelayCommand RestartDebugCommand { get; }

    public IAsyncRelayCommand ParseDocumentCommand { get; }

    public IAsyncRelayCommand ToggleBreakpointCommand { get; }

    public IAsyncRelayCommand ToggleBookmarkCommand { get; }

    public IAsyncRelayCommand NextBookmarkCommand { get; }

    public IAsyncRelayCommand PreviousBookmarkCommand { get; }

    public IAsyncRelayCommand TogglePropertyPaneCommand { get; }

    public IAsyncRelayCommand StopCommand { get; }

    public IAsyncRelayCommand NewRunspaceCommand { get; }

    public IAsyncRelayCommand RefreshProvidersCommand { get; }

    public IAsyncRelayCommand LoadHelpCommand { get; }
    public IAsyncRelayCommand<string> ToggleHelpTopicsCommand { get; }
    public IAsyncRelayCommand RefreshHelpTopicsCommand { get; }
    public IAsyncRelayCommand<HelpTopic> OpenHelpTopicCommand { get; }
    public IRelayCommand HelpBackCommand { get; }
    public IRelayCommand HelpForwardCommand { get; }

    public IAsyncRelayCommand OpenHelpOnlineCommand { get; }

    public IAsyncRelayCommand<string?> OpenHelpLinkCommand { get; }


    public IAsyncRelayCommand RunRegion1Command { get; }

    public IAsyncRelayCommand RunRegion2Command { get; }

    public IAsyncRelayCommand RunRegion3Command { get; }

    public IAsyncRelayCommand RunRegion4Command { get; }

    public IAsyncRelayCommand RunRegion5Command { get; }

    public IAsyncRelayCommand RunRegion6Command { get; }

    public IAsyncRelayCommand RunRegion7Command { get; }

    public IAsyncRelayCommand RunRegion8Command { get; }

    public IAsyncRelayCommand RunRegion9Command { get; }

    public IAsyncRelayCommand ContinueDebugCommand { get; }

    public IAsyncRelayCommand PauseDebugCommand { get; }

    public IAsyncRelayCommand StepIntoCommand { get; }

    public IAsyncRelayCommand StepOverCommand { get; }

    public IAsyncRelayCommand StepOutCommand { get; }
    public IAsyncRelayCommand RunToCursorCommand { get; }
    public IAsyncRelayCommand ShowNextStatementCommand { get; }
    public IAsyncRelayCommand DetachDebuggerCommand { get; }

    public IAsyncRelayCommand EvaluateWatchExpressionCommand { get; }

    public IRelayCommand<DebuggerVariableViewModel?> AddLocalToWatchCommand { get; }

    public IAsyncRelayCommand EvaluateWatchNowCommand { get; }

    public IRelayCommand<DebuggerWatchEntryViewModel?> TogglePinWatchEntryCommand { get; }

    public IAsyncRelayCommand<DebuggerWatchEntryViewModel?> RefreshWatchEntryCommand { get; }

    public IRelayCommand<DebuggerWatchEntryViewModel?> EditWatchEntryCommand { get; }

    public IRelayCommand<DebuggerWatchEntryViewModel?> RemoveWatchEntryCommand { get; }

    public IRelayCommand<DebuggerWatchEntryViewModel?> MovePinnedWatchUpCommand { get; }

    public IRelayCommand<DebuggerWatchEntryViewModel?> MovePinnedWatchDownCommand { get; }

    public IRelayCommand RemoveWatchExpressionCommand { get; }

    public IAsyncRelayCommand RefreshDebuggerStateCommand { get; }

    public IAsyncRelayCommand ExportChartCommand { get; }

    public IRelayCommand ToggleFileExplorerCommand { get; }

    public IAsyncRelayCommand RefreshFileExplorerCommand { get; }

    public IAsyncRelayCommand RevealActiveFileInExplorerCommand { get; }

    public IAsyncRelayCommand OpenSelectedProviderItemCommand { get; }

    public IAsyncRelayCommand ReloadSelectedProviderCommand { get; }

    private RunspaceTabViewModel? _selectedRunspace;

    public RunspaceTabViewModel? SelectedRunspace
    {
        get => _selectedRunspace;
        set
        {
            if (value is { IsRetired: true }) return;
            var previousRunspace = _selectedRunspace;
            if (SetProperty(ref _selectedRunspace, value))
            {
                _inspectorCollectionPagingRevision++;
                Interlocked.Increment(ref _sourceRunIntent);
                _pendingDebugRestart?.Cancellation.Cancel();
                if (QuickWatch is { } quickWatch)
                {
                    DismissQuickWatch(quickWatch);
                }

                _commandCompletionRefresh?.Cancel();
                if (previousRunspace is not null)
                {
                    previousRunspace.CancelProviderAddress();
                    ClearCommandSuggestions(previousRunspace);
                    CancelSelectedInspectorRead(previousRunspace);
                    CancelInspectorEdits(previousRunspace);
                }

                if (value is not null)
                {
                    StatusText = value.StatusText;
                    RefreshBreakpointDisplay(value);
                    QueueCompletionRefresh(value);
                    if (value.SelectedWorkspaceTab == RunspaceWorkspaceTab.Chart)
                    {
                        PublishRichOutputPresentation(value, forceChart: true);
                    }
                }
                else
                {
                    ApplyBreakpointLinesToDocuments([]);
                }

                OnDebuggerRunspaceChanged();
                UpdateCommandStates();
            }
        }
    }

    private DocumentTabViewModel? _selectedDocument;

    public DocumentTabViewModel? SelectedDocument
    {
        get => _selectedDocument;
        set
        {
            if (_movingDocumentTab) return;
            var previousDocument = _selectedDocument;
            if (SetProperty(ref _selectedDocument, value))
            {
                RecordDocumentVisit(value);
                if (previousDocument is not null)
                {
                    previousDocument.PropertyChanged -= OnEditorWatchDocumentChanged;
                    previousDocument.PropertyChanged -= OnDocumentMapSourceChanged;
                }
                if (value is not null && !_isDisposing)
                {
                    value.PropertyChanged += OnEditorWatchDocumentChanged;
                    value.PropertyChanged += OnDocumentMapSourceChanged;
                }
                Interlocked.Increment(ref _sourceRunIntent);
                _fileExplorerRevealRevision++;
                RefreshSourceNavigationState();
                QueueDocumentMap();
                QueueRestoredOutline();
                OnDebuggerDocumentChanged();
                if (_selectedRunspace is not null)
                {
                    RefreshBreakpointDisplay(_selectedRunspace);
                }

                UpdateCommandStates();
                QueueExplorerFollow();
                QueueOpenDiskWatcherSync();
            }
        }
    }

    private string _statusText = "Starting PowerShell Analyzer 2026...";

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    private bool _isPropertyPaneVisible = true;

    public bool IsPropertyPaneVisible
    {
        get => _isPropertyPaneVisible;
        set => SetProperty(ref _isPropertyPaneVisible, value);
    }

    private bool _isFileExplorerVisible = true;

    public bool IsFileExplorerVisible
    {
        get => _isFileExplorerVisible;
        set
        {
            if (SetProperty(ref _isFileExplorerVisible, value))
            {
                if (!value)
                {
                    InvalidatePendingExplorerFollow();
                }
                SyncExplorerWatches();
                QueueDocumentMap();
            }
        }
    }

    private string _workspaceFolderPath = "No folder opened.";
    private long _workspaceOpenRequest;

    public string WorkspaceFolderPath
    {
        get => _workspaceFolderPath;
        set
        {
            if (SetProperty(ref _workspaceFolderPath, value))
            {
                RefreshFileExplorerCommand.NotifyCanExecuteChanged();
                OnPropertyChanged(nameof(CanOpenWorkspaceQuickOpen));
            }
        }
    }

    private FileExplorerItemViewModel? _selectedFileExplorerItem;

    public FileExplorerItemViewModel? SelectedFileExplorerItem
    {
        get => _selectedFileExplorerItem;
        set => SetFileExplorerSelection(value);
    }

    private bool _isInitialRunspaceStarting = true;
    public bool IsInitialRunspaceStarting
    {
        get => _isInitialRunspaceStarting;
        private set => SetProperty(ref _isInitialRunspaceStarting, value);
    }

    public async Task InitializeAsync()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;

        try { await InitializeWorkbenchAsync().ConfigureAwait(false); }
        finally { await _uiDispatcher.InvokeAsync(() => IsInitialRunspaceStarting = false); }
    }

    private async Task InitializeWorkbenchAsync()
    {
        await Task.WhenAll(LoadEditorPreferencesAsync(), LoadEditorAppearanceAsync()).ConfigureAwait(false);
        if (_isDisposing)
        {
            return;
        }

        await InitializeSnippetLibraryAsync().ConfigureAwait(false);

        var starterText = """
            #region @1 Chart
            Get-Process |
                Sort-Object CPU -Descending |
                Select-Object -First 8 Name, CPU |
                Out-PSAchart
            #endregion

            #region @2 XML
            [xml]'<root><item>Hello from PowerShell Analyzer 2026</item></root>'
            #endregion

            #region @3 HTML
            Get-Process |
                Select-Object -First 8 Name, Id, CPU |
                Out-PSAhtml
            #endregion

            #region @4 HelpHtml
            gethelpAsHtml Get-Process | Out-PSAhtml
            #endregion
            """;

        var restoreStatus = WorkspaceSessionEnabled ? await RestoreWorkspaceSessionAsync().ConfigureAwait(false) : null;
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_isDisposing || Documents.Count > 0) return;
            var starterDocument = CreateDocumentTab("Workspace.ps1", starterText);
            Documents.Add(starterDocument);
            SelectedDocument = starterDocument;
        });

        await LoadBreakpointWorkspaceAsync().ConfigureAwait(false);
        await NewRunspaceAsync().ConfigureAwait(false);
        if (restoreStatus is not null)
        {
            await _uiDispatcher.InvokeAsync(() => StatusText = restoreStatus);
        }
    }

    public ValueTask DisposeAsync() => new(_disposeTask ??= DisposeCoreAsync());

    internal bool IsProfileWritePending => !_breakpointWorkspaceWrite.IsCompleted || !_editorPreferenceWrite.IsCompleted || !_editorAppearanceWrite.IsCompleted ||
        !_recentWorkspaceWrite.IsCompleted || !_watchWorkspaceWrite.IsCompleted || !_watchWorkspacePreferenceWrite.IsCompleted ||
        !_savedHistoryWrite.IsCompleted || !_savedHistorySettingsWrite.IsCompleted || _changingSavedHistory;

    internal async Task FlushProfileWritesAsync()
    {
        do
        {
            await Task.WhenAll(_breakpointWorkspaceWrite, _editorPreferenceWrite, _editorAppearanceWrite, _recentWorkspaceWrite,
                _watchWorkspaceWrite, _watchWorkspacePreferenceWrite, _savedHistoryWrite, _savedHistorySettingsWrite);
        } while (IsProfileWritePending);
    }

    private async Task DisposeCoreAsync()
    {
        _isDisposing = true;
        var ownedCleanup = Task.CompletedTask;
        if (_uiDispatcher.CheckAccess())
        {
            StopWorkspaceWork();
        }
        else
        {
            await _uiDispatcher.InvokeAsync(StopWorkspaceWork);
        }
        try
        {
            await Task.WhenAll(ownedCleanup, _breakpointWorkspaceWrite, _editorPreferenceWrite, _editorAppearanceWrite,
                _workspaceRecoveryWrite, _workspaceRecoveryPreferenceWrite, _recentWorkspaceWrite,
                _watchWorkspaceWrite, _watchWorkspacePreferenceWrite, _savedHistoryWrite, _savedHistorySettingsWrite).ConfigureAwait(false);
        }
        finally
        {
            _workspaceSessionLease?.Dispose();
            await _sessionManager.DisposeAsync().ConfigureAwait(false);
        }

        void StopWorkspaceWork()
        {
            DisableExplorerGit();
            CancelExplorerBatchOpen();
            ClearExplorerTransfer();
            StopWorkspaceRecovery();
            StopWatchWorkspaceTracking();
            QueueDocumentMap();
            _pendingDebugRestart?.Cancellation.Cancel();
            if (SelectedDocument is { } document)
            {
                document.PropertyChanged -= OnEditorWatchDocumentChanged;
                document.PropertyChanged -= OnDocumentMapSourceChanged;
            }
            Documents.CollectionChanged -= OnRestartDocumentsChanged;
            ownedCleanup = StopOwnedScriptDebuggerAsync();
            _commandCompletionRefresh?.Cancel();
            Documents.CollectionChanged -= OnSourceNavigationDocumentsChanged;
            Documents.CollectionChanged -= OnBookmarkDocumentsChanged;
            RefreshSourceNavigationState();
            StopDocumentParsing();
            RefreshFileExplorerCommand.Cancel();
            ExportChartImageCommand.Cancel();
            StopExplorerWatches();
            StopOpenDiskWatchers();
            _folderSearchRoot?.Dispose();
            _folderSearchRoot = null;
            foreach (var runspace in Runspaces)
            {
                RetireRunspaceUi(runspace);
            }
        }
    }

    public Task OpenFolderAsync(string folderPath, CancellationToken cancellationToken = default) =>
        OpenWorkspaceFolderAsync(folderPath, cancellationToken);

    private async Task<bool> OpenWorkspaceFolderAsync(string folderPath, CancellationToken cancellationToken,
        bool recordRecent = true, Func<long, bool>? commitIfCurrent = null, WorkspaceExplorerState? explorerState = null)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            return false;
        }

        var request = Interlocked.Increment(ref _workspaceOpenRequest);
        IWorkspaceFolderSearchRoot? searchRoot = null;
        try
        {
            folderPath = Path.GetFullPath(folderPath);
            searchRoot = await _workspaceTextSearch.CaptureFolderSearchRootAsync(folderPath, cancellationToken).ConfigureAwait(false);
            var snapshot = explorerState?.IsUsable() == true
                ? await ReadExplorerSnapshotAsync(folderPath, explorerState.Expanded.Select(route => ExplorerSessionPath(folderPath, route))
                    .ToHashSet(ExplorerPathComparer), cancellationToken, restoreForRequest: request).ConfigureAwait(false)
                : null;
            var entries = snapshot?.Listings[folderPath] ??
                await _workspaceFileService.GetEntriesAsync(folderPath, cancellationToken).ConfigureAwait(false);
            return await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_isDisposing || request != Volatile.Read(ref _workspaceOpenRequest) || cancellationToken.IsCancellationRequested ||
                    commitIfCurrent?.Invoke(request) == false)
                {
                    return false;
                }

                _fileExplorerRevealRevision++;
                _workspaceTreeRevision++;
                RefreshFileExplorerCommand.Cancel();
                _folderSearchRoot?.Dispose();
                _folderSearchRoot = searchRoot;
                searchRoot = null;
                ClearExplorerTransfer();
                DisableExplorerGit();
                WorkspaceFolderPath = folderPath;
                ClearWorkspaceReplacementUndo();
                ShowDocumentMap = false;
                IsFileExplorerVisible = true;
                SelectedFileExplorerItem = null;
                FileExplorerItems.Clear();
                if (snapshot is not null && explorerState is not null)
                {
                    ApplyExplorerSession(snapshot, explorerState);
                }
                else
                {
                    foreach (var entry in entries) FileExplorerItems.Add(CreateFileExplorerItem(entry));
                }
                StatusText = $"Opened folder {folderPath}.";
                if (recordRecent) RememberWorkspacePath(folderPath, isFolder: true);
                WorkspaceFolderCommitted?.Invoke();
                SyncExplorerWatches();
                QueueExplorerFollow();
                return true;
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (request == Volatile.Read(ref _workspaceOpenRequest) && commitIfCurrent?.Invoke(request) != false)
                {
                    StatusText = $"Could not open folder: {error.Message}";
                }
            });
            return false;
        }
        finally
        {
            searchRoot?.Dispose();
        }
    }

    public Task OpenDocumentFromPathAsync(string filePath, CancellationToken cancellationToken = default) =>
        OpenDocumentFromPathAsync(filePath, cancellationToken, isCurrent: null);

    private async Task<bool> OpenDocumentFromPathAsync(string filePath, CancellationToken cancellationToken, Func<bool>? isCurrent,
        Func<string, bool>? acceptsText = null, Action<DocumentTabViewModel>? onSelected = null,
        Func<CancellationToken, Task<string?>>? readSource = null, bool recordSourceJump = false, bool preview = false,
        bool includeWorkingCopy = false, Func<CancellationToken, Task<WorkspaceDocumentText?>>? readDocumentSource = null)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        var beforeRead = await _uiDispatcher.InvokeAsync(() => CanApply() ? TrySelectOpenDocument() : false);
        if (beforeRead is { } selected)
        {
            return selected;
        }

        WorkspaceDocumentText? disk;
        if (readDocumentSource is not null)
            disk = await readDocumentSource(cancellationToken).ConfigureAwait(false);
        else if (readSource is not null)
            disk = await readSource(cancellationToken).ConfigureAwait(false) is { } scopedText ? new(scopedText) : null;
        else
            disk = await _workspaceFileService.ReadDocumentTextAsync(filePath, cancellationToken).ConfigureAwait(false);
        return await _uiDispatcher.InvokeAsync(() =>
        {
            if (!CanApply())
            {
                return false;
            }

            if (TrySelectOpenDocument() is { } selectedAfterRead)
            {
                return selectedAfterRead;
            }
            if (disk is null || acceptsText?.Invoke(disk.Text) == false)
            {
                return false;
            }
            var retiring = preview ? Documents.FirstOrDefault(tab => tab is { IsPreview: true, IsDirty: false }) : null;
            var document = CreateDocumentTab(Path.GetFileName(filePath), disk.Text, filePath, disk.Encoding);
            document.IsPreview = preview;
            Documents.Insert(retiring is null ? Documents.Count : Documents.IndexOf(retiring), document);
            SelectDocument(document);
            if (retiring is { IsPreview: true, IsDirty: false })
            {
                Documents.Remove(retiring);
            }
            StatusText = $"Opened {document.Title}";
            return true;
        });

        bool CanApply() => !_isDisposing && !cancellationToken.IsCancellationRequested && isCurrent?.Invoke() != false &&
            _activeExplorerRelocation?.Contains(filePath) != true && _activeExplorerTrash?.Contains(filePath) != true;

        bool? TrySelectOpenDocument()
        {
            var existing = Documents.FirstOrDefault(document => PathsEqual(document.SourcePath, filePath));
            if (existing is null && includeWorkingCopy)
                existing = Documents.FirstOrDefault(document => PathsEqual(document.WorkingCopyPath, filePath));
            if (existing is null)
            {
                return null;
            }
            if (acceptsText?.Invoke(existing.Text) == false)
            {
                return false;
            }

            if (!preview)
            {
                existing.KeepOpen();
            }
            SelectDocument(existing);
            return true;
        }

        void SelectDocument(DocumentTabViewModel document)
        {
            var origin = recordSourceJump ? CaptureSourceNavigationPoint() : null;
            SelectedDocument = document;
            onSelected?.Invoke(document);
            if (!preview) RememberOpenedDocument(document);
            RecordSourceJump(origin, document, document.CaretOffset);
        }
    }

    public async Task OpenContainingFolderForSelectedDocumentAsync(CancellationToken cancellationToken = default)
    {
        var sourcePath = SelectedDocument?.SourcePath;
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return;
        }

        var folder = Path.GetDirectoryName(sourcePath);
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        await OpenFolderAsync(folder, cancellationToken).ConfigureAwait(false);
    }

    private void ToggleFileExplorer()
    {
        IsFileExplorerVisible = !IsFileExplorerVisible;
    }

    private void CreateNewDocument()
    {
        CreateUntitledDocument(string.Empty);
    }

    internal DocumentTabViewModel? CreateUntitledDraft(RunspaceTabViewModel runspace, string text) =>
        !_isDisposing && ReferenceEquals(SelectedRunspace, runspace) && !runspace.IsRetired && text.Length != 0
            ? CreateUntitledDocument(text) : null;

    private DocumentTabViewModel CreateUntitledDocument(string text)
    {
        var title = $"Untitled{_untitledDocumentCounter++}.ps1";
        var document = CreateDocumentTab(title, string.Empty);
        document.Text = text;
        Documents.Add(document);
        SelectedDocument = document;
        StatusText = $"Created {title}";
        return document;
    }

    private void InitializeRunspaceProjection(RunspaceTabViewModel runspace, BreakpointWorkspaceRestore restoredBreakpoints)
    {
        if (!runspace.IsStartingProfile) runspace.StatusText = "Runspace ready.";
        runspace.GroupedResultsTreeSource = CreateResultsTreeSource(runspace.VisibleResultColumns, Array.Empty<ResultTreeNodeViewModel>());
        runspace.ProviderTreeSource = CreateProviderTreeSource(runspace.ProviderItems);
        runspace.ChartTypeChanged += (_, _) => RefreshChartVisuals(runspace);
        runspace.PropertyChanged += (_, args) =>
        {
            if (_isDisposing || runspace.IsRetired) return;
            if (args.PropertyName == nameof(RunspaceTabViewModel.SelectedOutput))
            {
                UpdateInspectorFromSelection(runspace);
            }
            else if (args.PropertyName == nameof(RunspaceTabViewModel.SelectedDebuggerLocal))
            {
                UpdateInspectorFromDebuggerLocal(runspace);
                AddLocalToWatchCommand.NotifyCanExecuteChanged();
            }
            else if (args.PropertyName == nameof(RunspaceTabViewModel.SelectedWatchEntry))
            {
                UpdateInspectorFromWatchEntry(runspace);
            }
            else if (args.PropertyName == nameof(RunspaceTabViewModel.SelectedVisibleWatchEntry))
            {
                UpdateCommandStates();
            }
            else if (args.PropertyName == nameof(RunspaceTabViewModel.SelectedCallStackFrame))
            {
                InvalidateCommandSuggestions(runspace);
                OnDebuggerSourceFrameChanged(runspace);
                UpdateCommandStates();
                OnWatchFrameChanged(runspace);
            }
            else if (args.PropertyName == nameof(RunspaceTabViewModel.SelectedInspectorTarget))
            {
                runspace.InspectorTargetRead = UpdateInspectorFromTargetAsync(runspace, force: false, evaluateDeferred: false);
            }
            else if (args.PropertyName is nameof(RunspaceTabViewModel.CommandText) or nameof(RunspaceTabViewModel.CommandCaretIndex))
            {
                QueueCompletionRefresh(runspace);
            }
            else if (args.PropertyName == nameof(RunspaceTabViewModel.SelectedProvider))
            {
                if (!runspace.IsApplyingProviderVisit)
                {
                    runspace.CancelProviderAddress();
                    if (runspace.SelectedProvider is { IsPlaceholder: false } selectedProvider)
                        runspace.RecordProviderVisit(selectedProvider);
                    else
                        runspace.ResetProviderAddressDraft();
                }
                runspace.SelectedProviderChild = null;
                runspace.ProviderChildren.Clear();
                runspace.CloseProviderChildFilter();
                _ = LoadProviderChildrenAsync(runspace);
                UpdateProviderInspector(runspace);
                UpdateCommandStates();
            }
            else if (args.PropertyName == nameof(RunspaceTabViewModel.SelectedProviderChild))
            {
                UpdateProviderInspectionTarget(runspace);
                OpenSelectedProviderItemCommand.NotifyCanExecuteChanged();
                SetSelectedProviderLocationCommand.NotifyCanExecuteChanged();
            }
            else if (args.PropertyName == nameof(RunspaceTabViewModel.InspectorSearchText))
            {
                ApplyInspectorProjection(runspace);
            }
            else if (args.PropertyName is nameof(RunspaceTabViewModel.InspectorNameOrder)
                or nameof(RunspaceTabViewModel.IsInspectorCategorized))
            {
                ApplyInspectorProjection(runspace, reprojectTree: false);
            }
            else if (args.PropertyName == nameof(RunspaceTabViewModel.SelectedInspectorEntry))
            {
                if (!runspace.IsUpdatingInspectorSelection)
                {
                    CancelSelectedInspectorRead(runspace);
                    ActivateInspectorSheetSelection(runspace);
                }
            }
            else if (args.PropertyName == nameof(RunspaceTabViewModel.SelectedPropertyNode))
            {
                if (!runspace.IsUpdatingInspectorSelection)
                {
                    ActivateInspectorTreeSelection(runspace);
                }
            }
            else if (args.PropertyName == nameof(RunspaceTabViewModel.InspectorSelectionSource) &&
                runspace.InspectorSelectionSource != InspectorSelectionOrigin.Sheet)
            {
                CancelSelectedInspectorRead(runspace);
            }
            else if (args.PropertyName is nameof(RunspaceTabViewModel.IsDebuggerStopped) or nameof(RunspaceTabViewModel.IsBusy) or nameof(RunspaceTabViewModel.IsStartingProfile))
            {
                if (args.PropertyName == nameof(RunspaceTabViewModel.IsDebuggerStopped))
                {
                    runspace.IsWatchResumePending = false;
                    InvalidateWatchContext(runspace);
                }

                UpdateCommandStates();
            }
            else if (args.PropertyName == nameof(RunspaceTabViewModel.CanEditBreakpointActions))
            {
                ToggleBreakpointEnabledCommand.NotifyCanExecuteChanged();
                RemoveBreakpointCommand.NotifyCanExecuteChanged();
            }
            else if (args.PropertyName == nameof(RunspaceTabViewModel.IsDebuggerPausePending))
            {
                PauseDebugCommand.NotifyCanExecuteChanged();
            }
            else if (args.PropertyName is nameof(RunspaceTabViewModel.IsWatchResumePending) or
                nameof(RunspaceTabViewModel.PendingDebuggerCommand))
            {
                InvalidateDebuggerDataTips(runspace);
                ShowNextStatementCommand.NotifyCanExecuteChanged();
                AddLocalToWatchCommand.NotifyCanExecuteChanged();
                EvaluateWatchExpressionCommand.NotifyCanExecuteChanged();
                RefreshDebuggerStateCommand.NotifyCanExecuteChanged();
                RefreshWatchEntryCommand.NotifyCanExecuteChanged();
                if (args.PropertyName == nameof(RunspaceTabViewModel.PendingDebuggerCommand)) UpdateCommandStates();
                else NotifyDebugLaunchAndResumeAvailability();
            }
            else if (args.PropertyName is nameof(RunspaceTabViewModel.StopActionLabel) or nameof(RunspaceTabViewModel.PendingHostPrompt))
            {
                StopCommand.NotifyCanExecuteChanged();
                if (args.PropertyName == nameof(RunspaceTabViewModel.PendingHostPrompt)) NotifyDebugLaunchAndResumeAvailability();
            }
            else if (args.PropertyName is nameof(RunspaceTabViewModel.WatchExpressionInput) or nameof(RunspaceTabViewModel.IsPausedWatchActive))
            {
                UpdateCommandStates();
            }
            else if (args.PropertyName == nameof(RunspaceTabViewModel.EditingWatchEntry))
            {
                UpdateCommandStates();
            }
            else if (args.PropertyName == nameof(RunspaceTabViewModel.SelectedResultExplorerMode))
            {
                ApplyActiveResultSelection(runspace, inspect: true);
            }
            else if (args.PropertyName is nameof(RunspaceTabViewModel.SelectedWorkspaceTab)
                or nameof(RunspaceTabViewModel.GroupedResultsTreeSource) or nameof(RunspaceTabViewModel.ShowGroupedResults)
                or nameof(RunspaceTabViewModel.IsGroupedResultsUpdating))
            {
                if (ReferenceEquals(SelectedRunspace, runspace))
                {
                    ExportGroupedResultsCommand.NotifyCanExecuteChanged();
                    OnPropertyChanged(nameof(CanOpenGroupedResultChart));
                    OnPropertyChanged(nameof(CanOpenGroupedResultSummary));
                    OnPropertyChanged(nameof(CanUseResultsLayout));
                    SetSelectedProviderLocationCommand.NotifyCanExecuteChanged();
                    if (args.PropertyName == nameof(RunspaceTabViewModel.SelectedWorkspaceTab) &&
                        runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.Chart)
                    {
                        PublishRichOutputPresentation(runspace, forceChart: true);
                    }
                }
            }
            else if (args.PropertyName is nameof(RunspaceTabViewModel.ActiveResultGroupKeys)
                or nameof(RunspaceTabViewModel.ActiveResultSort) or nameof(RunspaceTabViewModel.GroupOrder))
            {
                if (_resultPresentationSync.Contains(runspace))
                {
                    return;
                }

                RefreshVisibleResultRows(runspace);
            }
        };

        var hierarchy = CreateHierarchicalResultsTreeSource(runspace.HierarchicalResultRoots);
        hierarchy.RowExpanded += (_, args) => LoadHierarchyBranch(runspace, args.Row.Model);
        TrackResultSelection(runspace, hierarchy, ResultExplorerMode.Hierarchical);
        runspace.HierarchicalResultsTreeSource = hierarchy;
        ApplyRestoredBreakpointWorkspace(runspace, restoredBreakpoints);
    }

    private async Task RunCommandAsync()
    {
        var runspace = SelectedRunspace;
        if (runspace is null || (runspace.IsStartingProfile && !runspace.IsDebuggerStopped))
        {
            return;
        }

        var commandText = runspace.CommandText;
        if (string.IsNullOrWhiteSpace(commandText))
        {
            return;
        }

        if (runspace.IsDebuggerStopped)
        {
            if (runspace.CurrentDebuggerStop is { StopId: > 0 } stop && !runspace.IsWatchResumePending &&
                !runspace.IsPausedWatchActive && runspace.PendingDebuggerCommand is null)
            {
                var frameIndex = GetSelectedDebuggerFrameIndex(runspace);
                var request = new DebuggerConsoleRequest(Guid.NewGuid(), stop.StopId, frameIndex, commandText);
                await SubmitDebuggerConsoleCommandAsync(runspace, request).ConfigureAwait(false);
            }

            return;
        }

        runspace.AddCommandToHistory(commandText);
        await RunAgainstRunspaceAsync(
            runspace,
            new ExecutionRequest(commandText, ExecutionKind.SingleLine, commandText, null, AddToHistory: true),
            submittedDraft: commandText, savedHistoryPolicy: CaptureSavedHistoryPolicy()).ConfigureAwait(false);
    }

    private async Task SubmitDebuggerConsoleCommandAsync(RunspaceTabViewModel runspace, DebuggerConsoleRequest request)
    {
        var pending = new RunspaceTabViewModel.PendingDebuggerConsoleCommand(request.SubmissionId, runspace.CommandTextRevision, request.StopId);
        runspace.PendingDebuggerCommand = pending;
        try
        {
            if (await runspace.Session.TryExecuteDebuggerCommandAsync(request).ConfigureAwait(false))
            {
                // The native result can arrive before its history and scope data reach the UI.
                await pending.Applied.Task.ConfigureAwait(false);
            }
        }
        finally
        {
            if (!pending.Applied.Task.IsCompleted)
            {
                await _uiDispatcher.InvokeAsync(() => runspace.FinishPendingDebuggerCommand(request.SubmissionId));
            }
        }
    }

    private async Task RunDocumentAsync()
    {
        var runspace = SelectedRunspace;
        var document = SelectedDocument;
        if (runspace is null || document is null)
        {
            return;
        }

        document.KeepOpen();
        await RunAgainstRunspaceAsync(
            runspace,
            new ExecutionRequest(
                document.Text,
                ExecutionKind.Script,
                document.DisplayTitle,
                document.SourcePath,
                AddToHistory: true)).ConfigureAwait(false);
    }

    private Task DebugDocumentAsync() => LaunchDebugDocumentAsync(stepAtEntry: false);

    private async Task LaunchDebugDocumentAsync(bool stepAtEntry, RunToCursorPosition? cursor = null,
        ScriptLaunchOptions? launchOptions = null, bool startInDebugger = true)
    {
        var runspace = SelectedRunspace;
        var document = SelectedDocument;
        if (runspace is null || document is null || !CanStartFileLaunch(runspace))
        {
            return;
        }

        document.KeepOpen();
        var entry = new DebugEntry(document, GetExecutableSourcePath(document), document.Text,
            document.TextRevision, document.SourcePathRevision, stepAtEntry, GetDebugEntrySource(document), launchOptions,
            BreakOnErrors: startInDebugger && runspace.BreakOnErrors);
        var displayName = cursor is null ? $"{(startInDebugger ? "Debug" : "Run")} {document.DisplayTitle}" :
            $"Run to line {cursor.Line} in {document.DisplayTitle}";
        if (entry.Source == DebugEntrySource.WorkingCopy)
        {
            var intent = Interlocked.Increment(ref _sourceRunIntent);
            try
            {
                await Task.Run(async () =>
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(entry.Path)!);
                    await File.WriteAllTextAsync(entry.Path, entry.Text).ConfigureAwait(false);
                }).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                await ReportArtifactStatusAsync(runspace, $"Cannot prepare the debug script: {error.Message}").ConfigureAwait(false);
                return;
            }

            Task? launch = null;
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (Interlocked.Read(ref _sourceRunIntent) == intent && CanStartFileLaunch(runspace) &&
                    ReferenceEquals(SelectedRunspace, runspace) && ReferenceEquals(SelectedDocument, document) &&
                    IsRestartEntryCurrent(entry))
                {
                    launch = LaunchAsync();
                }
            });
            if (launch is not null)
            {
                await launch.ConfigureAwait(false);
            }
            return;
        }

        await LaunchAsync().ConfigureAwait(false);

        Task LaunchAsync() => RunAgainstRunspaceAsync(runspace, CreateDebugEntryRequest(runspace, entry, displayName, cursor, startInDebugger),
            debugEntry: cursor is null && startInDebugger ? entry : null);
    }

    private async Task StartOrContinueDebugAsync()
    {
        if (SelectedRunspace?.IsDebuggerStopped == true)
        {
            await ResumeDebuggerAsync(DebugResumeActionKind.Continue).ConfigureAwait(false);
            return;
        }

        await DebugDocumentAsync().ConfigureAwait(false);
    }

    private Task StepIntoAsync() => SelectedRunspace?.IsDebuggerStopped == true
        ? ResumeDebuggerAsync(DebugResumeActionKind.StepInto)
        : LaunchDebugDocumentAsync(stepAtEntry: true);

    private async Task ToggleBreakpointAsync(int? requestedLine)
    {
        if (SelectedDocument is not { } document ||
            CaptureSourceLineBreakpointTarget(document, requestedLine ?? Math.Max(document.CaretLine, 1)) is not { } target) return;

        var stops = GetSourceLineBreakpoints(target.Runspace, document, target.Line)
            .Where(point => point.Column == 0 && !point.IsTracepoint).ToArray();
        var error = stops switch
        {
            [] => await AddSourceLineBreakpointAsync(target, new()).ConfigureAwait(false),
            [var point] when target.Runspace.SourceBreakpointAnchors.ContainsKey(point.Id) =>
                await ChangeSourceLineBreakpointAsync(target, point.NativeDefinition, BreakpointBatchChange.Remove).ConfigureAwait(false),
            _ => "Use Breakpoint Actions on this source line to change the existing rules."
        };
        if (error is not null) await PublishBreakpointChangeAsync(target.Runspace, error).ConfigureAwait(false);
    }

    private async Task StopAsync()
    {
        if (SelectedRunspace is { PendingDebuggerCommand: { } pending } consoleRunspace)
        {
            await CancelDebuggerConsoleCommandAsync(consoleRunspace, pending);
            return;
        }

        _pendingDebugRestart?.Cancellation.Cancel();
        if (SelectedRunspace is { } runspace)
        {
            if (!runspace.IsDebuggerStopped)
            {
                await runspace.Session.StopAsync().ConfigureAwait(false);
            }
            else if (runspace.CurrentDebuggerStop is { } stop)
            {
                await LeaveWatchDebuggerStopAsync(runspace,
                    () => runspace.Session.TryResumeDebuggerAsync(DebugResumeActionKind.Stop, stop.StopId), stop).ConfigureAwait(false);
            }
        }
    }

    private Task TogglePropertyPaneAsync()
    {
        if (SelectedRunspace is { IsPropertiesDockedInOutput: true } runspace)
        {
            runspace.IsOutputPropertiesVisibilityRequested = !runspace.IsOutputPropertiesVisibilityRequested;
            StatusText = runspace.IsOutputPropertiesVisibilityRequested
                ? "Output Properties set to show when space allows."
                : "Output Properties hidden.";
            return Task.CompletedTask;
        }

        IsPropertyPaneVisible = !IsPropertyPaneVisible;
        StatusText = IsPropertyPaneVisible ? "Property pane shown." : "Property pane hidden.";
        return Task.CompletedTask;
    }

    private Task RefreshProvidersAsync() => SelectedRunspace is { } runspace
        ? RefreshProvidersAsync(runspace, reportStatus: true)
        : Task.CompletedTask;

    private async Task RefreshProvidersAsync(RunspaceTabViewModel runspace, bool reportStatus = false)
    {
        if (_isDisposing || runspace.IsRetired) return;

        IReadOnlyList<ProviderEntry> drives;
        try { drives = await runspace.Session.GetDrivesAsync().ConfigureAwait(false); }
        catch (ObjectDisposedException) when (_isDisposing || runspace.IsRetired) { return; }

        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_isDisposing || runspace.IsRetired)
            {
                return;
            }

            runspace.SelectedProvider = null;
            runspace.CancelProviderAddress();
            runspace.ProviderAddressRoot = null;
            runspace.ProviderItems.Clear();
            runspace.ProviderChildren.Clear();
            foreach (var drive in drives)
            {
                runspace.ProviderItems.Add(CreateProviderItemViewModel(runspace, drive));
            }

            runspace.ProviderTreeSource = CreateProviderTreeSource(runspace.ProviderItems);
            runspace.NotifyProviderRootsReady();
            runspace.ProviderChildrenStatusText = "Expand a provider item to load its children.";
            runspace.ProviderSummaryText = "Select a provider item to inspect it.";
            runspace.ProviderSelectionDetailText = "Pick a provider root or child to inspect its path, type, and actions.";
            runspace.ProviderActionSummaryText = "Reload refreshes the selected provider. Open In Editor is enabled for file-backed leaves.";
            runspace.ProviderDescriptionText = string.Empty;
            runspace.ProviderRootText = string.Empty;

            if (reportStatus)
            {
                runspace.StatusText = $"Loaded {runspace.ProviderItems.Count} provider roots.";
                if (ReferenceEquals(SelectedRunspace, runspace)) StatusText = runspace.StatusText;
            }
        });
    }

    private async Task OpenHelpOnlineAsync()
    {
        var uriText = SelectedRunspace?.HelpContent?.OnlineHelpUri;
        if (string.IsNullOrWhiteSpace(uriText))
        {
            return;
        }

        await OpenHelpLinkAsync(uriText).ConfigureAwait(false);
    }

    private async Task OpenHelpLinkAsync(string? uriText)
    {
        if (ParseWebHelpUri(uriText) is not { } uri)
        {
            return;
        }

        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = uri.AbsoluteUri,
                UseShellExecute = true
            });

            if (SelectedRunspace is not null)
            {
                SelectedRunspace.StatusText = $"Opened help link: {uri.Host}";
                StatusText = SelectedRunspace.StatusText;
            }
        });
    }

    private AsyncRelayCommand CreateRegionCommand(int hotkeyNumber) =>
        new(() => RunRegionAsync(hotkeyNumber), CanRunCurrentInlineSource);

    private Task ResumeDebuggerAsync(DebugResumeActionKind action)
    {
        return SelectedRunspace is { CurrentDebuggerStop: { } stop } runspace
            ? TryResumeWorkbenchStopAsync(runspace, runspace.ExecutionDeliveryId, stop, action,
                () => ReferenceEquals(SelectedRunspace, runspace))
            : Task.CompletedTask;
    }

    internal Task<bool> TryResumeWorkbenchStopAsync(RunspaceTabViewModel runspace, long deliveryId,
        DebugStopInfo stop, DebugResumeActionKind action, Func<bool> ownsRequest) =>
        LeaveWatchDebuggerStopAsync(runspace, () => runspace.Session.TryResumeDebuggerAsync(action, stop.StopId), stop, () =>
        {
            if (!ownsRequest() || !CanResumeWorkbenchStop(runspace) || runspace.ExecutionDeliveryId != deliveryId) return false;
            if (_pendingDebugRestart is { } restart && ReferenceEquals(restart.Runspace, runspace)) restart.Cancellation.Cancel();
            return true;
        });

    private void RemoveSelectedWatchExpression()
    {
        if (SelectedRunspace?.SelectedVisibleWatchEntry is not { } entry)
        {
            return;
        }

        RemoveWatchEntry(entry);
    }

    private bool CanRemoveSelectedWatchExpression() =>
        SelectedRunspace?.SelectedVisibleWatchEntry is not null;

    private void TogglePinWatchEntry(DebuggerWatchEntryViewModel? watchEntry)
    {
        var runspace = SelectedRunspace;
        if (runspace is null || watchEntry is null || !runspace.WatchEntries.Contains(watchEntry))
        {
            return;
        }

        if (watchEntry.IsPinned)
        {
            watchEntry.IsPinned = false;
            watchEntry.PinnedOrder = -1;
            runspace.StatusText = $"Unpinned watch: {watchEntry.Expression}";
        }
        else
        {
            MarkWatchPinned(runspace, watchEntry);
            runspace.StatusText = $"Pinned watch: {watchEntry.Expression}";
        }

        SyncPinnedWatchEntries(runspace);
        runspace.SelectWatchIfShown(watchEntry);
        StatusText = runspace.StatusText;
    }

    private void EditWatchEntry(DebuggerWatchEntryViewModel? watchEntry)
    {
        var runspace = SelectedRunspace;
        if (runspace is null || watchEntry is null || !runspace.WatchEntries.Contains(watchEntry))
        {
            return;
        }

        var startingEdit = !ReferenceEquals(runspace.EditingWatchEntry, watchEntry);
        runspace.SelectedWatchEntry = watchEntry;
        if (startingEdit)
        {
            runspace.EditingWatchEntry = watchEntry;
            runspace.WatchExpressionInput = watchEntry.Expression;
            runspace.StatusText = $"Editing watch: {watchEntry.Expression}";
            StatusText = runspace.StatusText;
        }

        WatchEditRequested?.Invoke(runspace, watchEntry, startingEdit);
    }

    private void RemoveWatchEntry(DebuggerWatchEntryViewModel? watchEntry)
    {
        var runspace = SelectedRunspace;
        if (runspace is null || watchEntry is null || !runspace.WatchEntries.Contains(watchEntry))
        {
            return;
        }

        if (ReferenceEquals(runspace.EditingWatchEntry, watchEntry))
        {
            ClearWatchDraft(runspace);
        }

        watchEntry.WatchRequestVersion++;
        runspace.WatchEntries.Remove(watchEntry);
        runspace.PinnedWatchEntries.Remove(watchEntry);
        runspace.SelectedWatchEntry = runspace.VisibleWatchEntries.FirstOrDefault();
        SyncPinnedWatchEntries(runspace);
        runspace.StatusText = $"Removed watch: {watchEntry.Expression}";
        StatusText = runspace.StatusText;
    }

    private void MovePinnedWatchUp(DebuggerWatchEntryViewModel? watchEntry)
    {
        if (watchEntry is null || !watchEntry.IsPinned)
        {
            return;
        }

        MovePinnedWatch(watchEntry, -1);
    }

    private void MovePinnedWatchDown(DebuggerWatchEntryViewModel? watchEntry)
    {
        if (watchEntry is null || !watchEntry.IsPinned)
        {
            return;
        }

        MovePinnedWatch(watchEntry, 1);
    }

    private void MovePinnedWatch(DebuggerWatchEntryViewModel watchEntry, int direction)
    {
        var runspace = SelectedRunspace;
        if (runspace is null)
        {
            return;
        }

        var ordered = runspace.PinnedWatchEntries.OrderBy(static entry => entry.PinnedOrder).ToList();
        var currentIndex = ordered.IndexOf(watchEntry);
        if (currentIndex < 0)
        {
            return;
        }

        var targetIndex = currentIndex + direction;
        if (targetIndex < 0 || targetIndex >= ordered.Count)
        {
            return;
        }

        (ordered[currentIndex], ordered[targetIndex]) = (ordered[targetIndex], ordered[currentIndex]);
        for (var i = 0; i < ordered.Count; i++)
        {
            ordered[i].PinnedOrder = i;
        }

        SyncPinnedWatchEntries(runspace);
        runspace.SelectedWatchEntry = watchEntry;
        runspace.StatusText = $"Reordered pinned watch: {watchEntry.Expression}";
        StatusText = runspace.StatusText;
    }

    private void SyncPinnedWatchEntries(RunspaceTabViewModel runspace)
    {
        var orderedPinned = runspace.WatchEntries
            .Where(static entry => entry.IsPinned)
            .OrderBy(static entry => entry.PinnedOrder)
            .ThenBy(static entry => entry.Expression, StringComparer.Ordinal)
            .ToArray();

        var pins = runspace.PinnedWatchEntries;
        var remaining = orderedPinned.ToHashSet();
        for (var i = pins.Count - 1; i >= 0; i--)
        {
            if (!remaining.Contains(pins[i]))
            {
                pins.RemoveAt(i);
            }
        }
        for (var i = 0; i < orderedPinned.Length; i++)
        {
            var current = pins.IndexOf(orderedPinned[i]);
            if (current < 0)
            {
                pins.Insert(i, orderedPinned[i]);
            }
            else if (current != i)
            {
                pins.Move(current, i);
            }
        }

        runspace.NotifyDebuggerWatchStateChanged();
        RemoveInvalidEditorWatchPins(runspace);
    }

    private static void MarkWatchPinned(RunspaceTabViewModel runspace, DebuggerWatchEntryViewModel entry)
    {
        entry.IsPinned = true;
        entry.PinnedOrder = runspace.PinnedWatchEntries.Count == 0
            ? 0
            : runspace.PinnedWatchEntries.Max(static pinned => pinned.PinnedOrder) + 1;
    }

    private static DebuggerWatchEntryViewModel? FindWatchEntryForInput(RunspaceTabViewModel runspace, string expression)
    {
        var editingEntry = runspace.EditingWatchEntry;
        if (editingEntry is not null && runspace.WatchEntries.Contains(editingEntry))
        {
            return editingEntry;
        }

        var selectedEntry = runspace.SelectedWatchEntry;
        if (selectedEntry is not null && runspace.WatchEntries.Contains(selectedEntry) &&
            string.Equals(selectedEntry.Expression, expression, StringComparison.Ordinal))
        {
            return selectedEntry;
        }

        return runspace.WatchEntries.FirstOrDefault(item => string.Equals(item.Expression, expression, StringComparison.Ordinal));
    }

    private void ApplyDeferredWatchState(RunspaceTabViewModel runspace, DebuggerWatchEntryViewModel watchEntry, string expression)
    {
        if (!runspace.WatchEntries.Contains(watchEntry))
        {
            runspace.WatchEntries.Add(watchEntry);
        }

        watchEntry.WatchRequestVersion++;
        watchEntry.Expression = expression;
        if (watchEntry.IsEnabled)
        {
            SetDeferredWatchValue(runspace, watchEntry);
        }
        else
        {
            DeferWatchEvaluation(runspace, watchEntry, retainCapture: true);
        }
        SyncPinnedWatchEntries(runspace);
        runspace.SelectWatchIfShown(watchEntry);
    }

    private static void SetDeferredWatchValue(RunspaceTabViewModel runspace, DebuggerWatchEntryViewModel watchEntry)
    {
        watchEntry.CanEvaluateInDebugger = watchEntry.IsEnabled && runspace.IsDebuggerStopped;
        watchEntry.CanEvaluateInRunspace = watchEntry.IsEnabled && !runspace.IsDebuggerStopped;
        watchEntry.EvaluationState = DebuggerWatchEvaluationState.Deferred;
        watchEntry.EvaluationSource = DebuggerWatchEvaluationSource.None;
        watchEntry.IsStale = false;
        watchEntry.Status = "Deferred";
        watchEntry.RawValue = null;
        watchEntry.ValueDebuggerStop = null;
        watchEntry.TypeName = string.Empty;
        watchEntry.DisplayValue = watchEntry.IsEnabled ? "<deferred until next stop or live evaluation>" : "<disabled>";
        watchEntry.FrameDisplay = "Awaiting stop";
        watchEntry.LastUpdatedFrame = watchEntry.FrameDisplay;
        watchEntry.LastUpdatedFrameIndex = -1;
    }

    private static void ApplyWatchEvaluationState(
        RunspaceTabViewModel runspace,
        DebuggerWatchEntryViewModel watchEntry,
        WatchContext context)
    {
        watchEntry.EvaluationState = DebuggerWatchEvaluationState.Evaluating;
        if (!watchEntry.RestorePinnedCapture())
        {
            watchEntry.EvaluationSource = context.Source;
            watchEntry.FrameDisplay = context.FrameDisplay;
            watchEntry.IsStale = false;
            watchEntry.DisplayValue = "<evaluating...>";
        }
        watchEntry.Status = "Evaluating";
        watchEntry.CanEvaluateInDebugger = runspace.IsDebuggerStopped;
        watchEntry.CanEvaluateInRunspace = !runspace.IsDebuggerStopped;
    }

    internal static void ApplyWatchResult(
        RunspaceTabViewModel runspace,
        DebuggerWatchEntryViewModel existing,
        DebuggerWatchResult result,
        WatchContext context,
        DebuggerWatchEvaluationMode mode = DebuggerWatchEvaluationMode.Explicit)
    {
        if (result.WasCanceled)
        {
            DeferWatchEvaluation(runspace, existing, retainCapture: true);
            existing.EvaluationState = DebuggerWatchEvaluationState.Canceled;
            existing.Status = "Canceled";
            if (!existing.IsStale)
            {
                existing.DisplayValue = "<evaluation canceled>";
            }
            return;
        }
        existing.CanEvaluateInDebugger = runspace.IsDebuggerStopped;
        existing.CanEvaluateInRunspace = !runspace.IsDebuggerStopped;
        if (result.RequiresExplicitEvaluation)
        {
            existing.EvaluationState = DebuggerWatchEvaluationState.ManualOnly;
            existing.Status = "Manual only";
            if (!existing.RestorePinnedCapture())
            {
                existing.EvaluationSource = DebuggerWatchEvaluationSource.None;
                existing.IsStale = false;
                existing.RawValue = null;
                existing.ValueDebuggerStop = null;
                existing.TypeName = string.Empty;
                existing.DisplayValue = "<use Refresh to evaluate>";
                existing.LastUpdatedFrame = string.Empty;
                existing.LastUpdatedFrameIndex = -1;
            }
            return;
        }

        existing.EvaluationState = result.Errors.Count > 0
            ? DebuggerWatchEvaluationState.Error
            : result.OutputObjects.Count == 0
                ? DebuggerWatchEvaluationState.Empty
                : DebuggerWatchEvaluationState.Ready;
        existing.EvaluationSource = context.Source;
        existing.IsStale = false;
        existing.Status = existing.EvaluationState.ToString();
        existing.RawValue = result.OutputObjects.FirstOrDefault();
        existing.ValueDebuggerStop = context.Source == DebuggerWatchEvaluationSource.DebuggerFrame && existing.RawValue is not null
            ? runspace.CurrentDebuggerStop : null;
        existing.TypeName = DescribeObjectType(existing.RawValue);
        existing.DisplayValue = result.Errors.Count > 0
            ? string.Join(Environment.NewLine, result.Errors)
            : result.OutputObjects.Count == 0
                ? "<no result>"
                : result.DisplayValue;
        existing.FrameDisplay = context.FrameDisplay;
        existing.LastUpdatedFrame = context.FrameDisplay;
        existing.LastUpdatedFrameIndex = context.FrameIndex;
        if (result.Errors.Count == 0)
        {
            existing.RememberCapture();
            if (existing.EvaluationState == DebuggerWatchEvaluationState.Ready)
                RecordWatchCapture(runspace, existing, context, mode == DebuggerWatchEvaluationMode.Explicit ? "Evaluated" : "Stored");
        }
    }

    private static void RecordWatchCapture(RunspaceTabViewModel runspace, DebuggerWatchEntryViewModel entry, WatchContext context, string mode)
    {
        if (context.Source == DebuggerWatchEvaluationSource.DebuggerFrame && context.IsCurrent(runspace))
        {
            var frame = runspace.SelectedCallStackFrame;
            var location = frame?.Index == context.FrameIndex ? frame.Location : context.FrameDisplay;
            entry.History.Record(runspace.ExecutionDeliveryId, context.StopId, context.FrameIndex, $"#{context.FrameIndex}  {location}",
                mode, entry.DisplayValue, runspace.CaptureCurrentDebuggerSnapshot());
        }
    }

    private async Task RunAgainstRunspaceAsync(RunspaceTabViewModel runspace, ExecutionRequest request, string? submittedDraft = null,
        DebugEntry? debugEntry = null, PendingDebugRestart? restarting = null, bool startupProfile = false, long? savedHistoryPolicy = null)
    {
        if (_isDisposing || runspace.IsRetired || (runspace.IsStartingProfile && !startupProfile)) return;
        Interlocked.Increment(ref _sourceRunIntent);
        if (request.SourcePath is { } trashPath && _activeExplorerTrash?.Contains(trashPath) == true)
        {
            await ReportArtifactStatusAsync(runspace, "Wait for Explorer to finish recycling this script.").ConfigureAwait(false);
            return;
        }
        if (request.SourcePath is { } path && _activeExplorerRelocation?.Touches(path) == true)
        {
            await ReportArtifactStatusAsync(runspace, "Wait for Explorer to finish moving this script.").ConfigureAwait(false);
            return;
        }
        if (!startupProfile && runspace.IsUpdatingReloadedBreakpoints)
        {
            await ReportArtifactStatusAsync(runspace, "Wait for source breakpoints to finish updating.").ConfigureAwait(false);
            return;
        }
        if (!startupProfile) runspace.LastExecutionScriptText = request.ScriptText;
        var consoleColumns = request.StartInDebugger || request.LocalRunspaceAttach is not null ? null : runspace.ConsoleColumnsForExecution;
        var reviewableRun = !startupProfile && debugEntry is null && request is
            { StartInDebugger: false, StepAtEntry: false, LocalRunspaceAttach: null, DebugSelection: null }
            ? new ReviewableRun(Guid.NewGuid(), request.Kind) : null;
        var deliveryId = runspace.ReserveExecutionRequest();
        if (_pendingDebugRestart is not null && restarting is null)
        {
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (_pendingDebugRestart is { } pending && ReferenceEquals(pending.Runspace, runspace))
                {
                    pending.Cancellation.Cancel();
                }
            });
        }
        var restartableDelivery = debugEntry is null ? null : new RestartableDebugDelivery(debugEntry, deliveryId);
        var reader = await runspace.Session.ExecuteAsync(
            request with
            {
                AllowHostInteraction = true, DebugLaunchId = restartableDelivery?.LaunchId,
                CaptureOutputHistory = !startupProfile, ConsoleOutputColumns = consoleColumns,
                ForegroundExecutionId = reviewableRun?.Id
            },
            restarting?.Cancellation.Token ?? default)
            .ConfigureAwait(false);

        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_isDisposing || runspace.IsRetired || deliveryId < runspace.ExecutionDeliveryId)
            {
                return;
            }

            // Invocation is serialized by the runspace, but the old event reader may still be draining.
            runspace.RestartableDebugDelivery?.Completion.TrySetResult(false);
            runspace.ExecutionDeliveryId = deliveryId;
            runspace.ReviewableExecution = reviewableRun;
            runspace.RestartableDebugDelivery = restartableDelivery;
            runspace.PendingHostPrompt = null;
            runspace.ResetInspectorDebuggerReveal();
            BeginTranscriptCommandBlock(runspace, startupProfile ? "Runspace startup profile" : request.ScriptText,
                reviewableRun is not null ? deliveryId : null);
            if (savedHistoryPolicy is { } policy) SaveSubmittedCommand(runspace, request.ScriptText, policy);
            runspace.IsBusy = true;
            OnPropertyChanged(nameof(CanReviewStopAllRunspaces));
            runspace.StatusText = $"Running {request.DisplayName ?? request.Kind.ToString()}...";
            if (ReferenceEquals(SelectedRunspace, runspace)) StatusText = runspace.StatusText;
            if (submittedDraft is not null && runspace.CommandText == submittedDraft)
            {
                runspace.CommandText = string.Empty;
            }
        });

        _ = Task.Run(async () =>
        {
            try
            {
                await ConsumeEventsAsync(runspace, deliveryId, reader).ConfigureAwait(false);
            }
            finally
            {
                restartableDelivery?.Completion.TrySetResult(false);
            }
        });
    }

    private async Task ConsumeEventsAsync(RunspaceTabViewModel runspace, long deliveryId, ChannelReader<SessionEvent> reader)
    {
        var batch = new List<SessionEvent>(EventBatchSize);
        var batchAge = new Stopwatch();

        while (true)
        {
            var available = reader.WaitToReadAsync();
            if (batch.Count > 0 && !available.IsCompleted)
            {
                // A pipeline can go idle after a single result; flush without waiting for its next event.
                var pendingRead = available.AsTask();
                var remaining = EventBatchInterval - batchAge.Elapsed;
                if (remaining <= TimeSpan.Zero ||
                    await Task.WhenAny(pendingRead, Task.Delay(remaining)).ConfigureAwait(false) != pendingRead)
                {
                    await FlushEventBatchAsync(runspace, deliveryId, batch).ConfigureAwait(false);
                }

                available = new ValueTask<bool>(pendingRead);
            }

            if (!await available.ConfigureAwait(false))
            {
                break;
            }

            while (reader.TryRead(out var sessionEvent))
            {
                if (batch.Count == 0)
                {
                    batchAge.Restart();
                }

                batch.Add(sessionEvent);
                if (batch.Count >= EventBatchSize ||
                    batchAge.Elapsed >= EventBatchInterval ||
                    IsSessionEventBoundary(sessionEvent))
                {
                    await FlushEventBatchAsync(runspace, deliveryId, batch).ConfigureAwait(false);
                }
            }
        }

        if (batch.Count > 0)
        {
            await FlushEventBatchAsync(runspace, deliveryId, batch).ConfigureAwait(false);
        }
    }

    private async Task FlushEventBatchAsync(RunspaceTabViewModel runspace, long deliveryId, List<SessionEvent> batch)
    {
        if (batch.Count == 0)
        {
            return;
        }

        var pending = batch.ToArray();
        batch.Clear();
        // Stop events end their delivery batch. Project the bounded recording on the reader thread.
        var stopCapture = pending[^1] is DebuggerStoppedEvent { StopInfo.StopId: > 0 } stopped
            ? DebuggerStopArchive.Project(stopped.StopInfo) : null;
        var priority = pending.Any(IsSessionEventBoundary)
            ? Avalonia.Threading.DispatcherPriority.Default
            : Avalonia.Threading.DispatcherPriority.Background;
        if (!_isDisposing)
        {
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (!_isDisposing)
                {
                    ApplyEventBatch(runspace, deliveryId, pending, stopCapture);
                }
            }, priority);
        }
    }

    private static bool IsSessionEventBoundary(SessionEvent sessionEvent) =>
        sessionEvent is ExecutionStartedEvent or ExecutionCompletedEvent or DebuggerStoppedEvent or DebuggerResumedEvent or
            DebuggerCommandStartedEvent or DebuggerCommandCompletedEvent or BreakpointChangedEvent or HostPromptRequestedEvent or HostPromptClosedEvent;

    private void ApplyEventBatch(RunspaceTabViewModel runspace, long deliveryId, IReadOnlyList<SessionEvent> sessionEvents,
        DebuggerStopArchive.StopCapture? stopCapture)
    {
        if (runspace.IsRetired) return;
        var transcriptBuilder = new StringBuilder();
        var pendingOutputs = new List<OutputReceivedEvent>();

        void FlushPendingOutputs()
        {
            if (pendingOutputs.Count == 0)
            {
                return;
            }

            // A late batch may still drain into Results. A mixed generation has no single producing command.
            if (runspace.ResultsConsoleExecutionId != deliveryId) runspace.ResultsConsoleExecutionId = null;
            foreach (var output in pendingOutputs)
            {
                var origin = output.Value is { } value ? new InspectorResultSource(runspace.ResultHistory, runspace.ResultRows.Count, value) : null;
                if (runspace.SelectedOutput is null)
                {
                    runspace.SelectedOutput = new OutputEntryViewModel("output", output.Text, output.Value, output.Timestamp) { ResultSource = origin };
                }

                runspace.ResultRows.Add(output.Value ?? output.Text);
                TrackInspectorTarget(runspace, output.Value, output.Text, origin);
            }

            QueueDocumentPreviews(runspace, deliveryId, pendingOutputs);
            QueueRichOutputPresentation(runspace);
            pendingOutputs.Clear();
        }

        foreach (var sessionEvent in sessionEvents)
        {
            switch (sessionEvent)
            {
                case ConsoleTextReceivedEvent consoleText:
                    var consoleEntry = new OutputEntryViewModel("console", consoleText.Text, null, consoleText.Timestamp);
                    runspace.ConsoleEntries.Add(consoleEntry);
                    AppendTranscriptEntry(runspace, consoleEntry);
                    AppendConsoleLine(transcriptBuilder, consoleText.Text);
                    break;

                case ConsoleClearedEvent:
                    ClearConsoleSurface(runspace);
                    transcriptBuilder.Clear();
                    break;

                case OutputReceivedEvent output:
                    if (output.WriteToTranscript)
                    {
                        var captured = new OutputEntryViewModel("output", output.Text, output.Value, output.Timestamp)
                        {
                            ResultSource = output.Value is { } value
                                ? new(runspace.ResultHistory, runspace.ResultRows.Count + pendingOutputs.Count, value) : null
                        };
                        runspace.ConsoleEntries.Add(captured);
                        AppendTranscriptEntry(runspace, captured);
                        AppendConsoleLine(transcriptBuilder, output.Text);
                    }
                    pendingOutputs.Add(output);
                    break;

                case ErrorReceivedEvent error:
                    var errorEntry = new OutputEntryViewModel("error", error.Text, null, error.Timestamp) { RuntimeError = error.Snapshot };
                    runspace.ConsoleEntries.Add(errorEntry);
                    AppendTranscriptEntry(runspace, errorEntry);
                    AppendConsoleLine(transcriptBuilder, error.Text);
                    break;

                case WarningReceivedEvent warning:
                    var warningEntry = new OutputEntryViewModel("warning", warning.Text, null, warning.Timestamp);
                    runspace.ConsoleEntries.Add(warningEntry);
                    AppendTranscriptEntry(runspace, warningEntry);
                    AppendConsoleLine(transcriptBuilder, $"WARNING: {warning.Text}");
                    break;

                case VerboseReceivedEvent verbose:
                    var verboseEntry = new OutputEntryViewModel("verbose", verbose.Text, null, verbose.Timestamp);
                    runspace.ConsoleEntries.Add(verboseEntry);
                    AppendTranscriptEntry(runspace, verboseEntry);
                    AppendConsoleLine(transcriptBuilder, $"VERBOSE: {verbose.Text}");
                    break;

                case DebugReceivedEvent debug:
                    var debugEntry = new OutputEntryViewModel("debug", debug.Text, null, debug.Timestamp);
                    runspace.ConsoleEntries.Add(debugEntry);
                    AppendTranscriptEntry(runspace, debugEntry);
                    AppendConsoleLine(transcriptBuilder, $"DEBUG: {debug.Text}");
                    break;

                case InformationReceivedEvent information:
                    var informationEntry = new OutputEntryViewModel("info", information.Text, null, information.Timestamp);
                    runspace.ConsoleEntries.Add(informationEntry);
                    AppendTranscriptEntry(runspace, informationEntry);
                    AppendConsoleLine(transcriptBuilder, information.Text);
                    break;

                case TracepointHitEvent trace:
                    runspace.RecordTracepointHit(trace);
                    break;

                case TracepointLimitReachedEvent traceLimit:
                    runspace.ReportTracepointLimit(traceLimit.Limit);
                    break;

                default:
                    FlushPendingOutputs();
                    ApplyEvent(runspace, deliveryId, sessionEvent, transcriptBuilder, stopCapture);
                    break;
            }
        }

        FlushPendingOutputs();

        if (transcriptBuilder.Length > 0)
        {
            runspace.ConsoleTranscript += transcriptBuilder.ToString();
        }

        if (ReferenceEquals(SelectedRunspace, runspace))
        {
            StatusText = runspace.StatusText;
        }
        UpdateCommandStates();
    }

    private void ApplyEvent(RunspaceTabViewModel runspace, long deliveryId, SessionEvent sessionEvent, StringBuilder transcriptBuilder,
        DebuggerStopArchive.StopCapture? stopCapture)
    {
        if (deliveryId != runspace.ExecutionDeliveryId && sessionEvent is ExecutionStartedEvent or ExecutionCompletedEvent or
            HostPromptRequestedEvent or HostPromptClosedEvent or DebuggerStoppedEvent or DebuggerResumedEvent)
        {
            return;
        }

        switch (sessionEvent)
        {
            case HostPromptRequestedEvent prompt:
                runspace.PendingHostPrompt = prompt.Request;
                runspace.StatusText = "Waiting for PowerShell input.";
                break;

            case HostPromptClosedEvent prompt when runspace.PendingHostPrompt?.Id == prompt.RequestId:
                runspace.PendingHostPrompt = null;
                runspace.StatusText = "Command running.";
                break;

            case ExecutionStartedEvent started:
                runspace.HasFinishedResults = false;
                runspace.ResultsOutputIncomplete = true;
                runspace.SetInspectorSelectionLock(false);
                runspace.PendingHostPrompt = null;
                runspace.StatusText = $"Started {started.CommandText}.";
                runspace.ClearProgress();
                ClearResultPresentation(runspace);
                runspace.ResultsConsoleExecutionId = runspace.FindConsoleCommand(deliveryId)?.ConsoleExecutionId;
                runspace.ClearTraceCaptures();
                runspace.ClearChart();
                CancelInspectorInspection(runspace);
                runspace.InspectorTargets.Clear();
                runspace.ClearInspectorTree();
                CancelInspectorEdits(runspace);
                runspace.CapturedInspectorEntries = [];
                runspace.PublishInspectorSheet([]);
                runspace.SelectedInspectorTarget = null;
                runspace.CurrentInspectorSnapshot = null;
                runspace.CurrentInspectorRawValue = null;
                runspace.InspectedTarget = null;
                runspace.InspectorSearchText = string.Empty;
                runspace.InspectorSourceLabel = "No object selected.";
                runspace.InspectorSourceDetailText = string.Empty;
                runspace.InspectorTypeName = string.Empty;
                runspace.InspectorPreviewText = string.Empty;
                runspace.InspectorStatsText = string.Empty;
                runspace.InspectorRawText = string.Empty;
                runspace.SelectedInspectorEntry = null;
                runspace.SelectedPropertyNode = null;
                runspace.InspectorSelectionSource = InspectorSelectionOrigin.None;
                UpdateSelectedPropertyDetails(runspace);
                runspace.NotifyInspectorFilterProjection();
                runspace.SelectedOutput = null;
                RetireDocumentPreviews(runspace);
                runspace.PublishHtmlPreview(RunspaceTabViewModel.EmptyHtmlDocument, [], isCapture: false);
                runspace.CloseResultsHtml();
                break;

            case ProgressUpdatedEvent progress:
                runspace.ApplyProgress(progress.Progress);
                runspace.StatusText = runspace.HasProgress ? runspace.ProgressText : "Command running.";
                break;

            case BreakpointChangedEvent:
                RefreshBreakpointDisplay(runspace);
                break;

            case DebuggerStoppedEvent debugStop:
                InvalidateCommandSuggestions(runspace);
                ApplyDebuggerStop(runspace, debugStop.StopInfo);
                if (stopCapture is { } recording && recording.StopId == debugStop.StopInfo.StopId)
                    runspace.RecordDebuggerStop(deliveryId, recording, debugStop.Timestamp);
                runspace.RevealInspectorForFirstDebugStop();
                break;

            case DebuggerCommandStartedEvent command:
                var submission = command.Request;
                var pending = runspace.PendingDebuggerCommand;
                if (runspace.CurrentDebuggerStop?.StopId == submission.StopId)
                {
                    runspace.AddCommandToHistory(submission.CommandText, isDebugger: true);
                    runspace.InvalidateDebuggerCommandContext();
                    BeginTranscriptCommandBlock(runspace, submission.CommandText);
                    runspace.StatusText = $"Debugger command: {submission.CommandText}";
                    if (pending is { } owner && owner.SubmissionId == submission.SubmissionId)
                    {
                        owner.CanInterrupt = command.CanInterrupt;
                        runspace.NotifyDebuggerConsoleStopActionChanged();
                        if (owner.TextRevision == runspace.CommandTextRevision)
                        {
                            runspace.CommandText = string.Empty;
                        }
                    }
                }
                break;

            case DebuggerCommandCompletedEvent { SubmissionId: { } id } command:
                if (command.Summary is { DebuggerResumeAction: null } summary && runspace.CurrentDebuggerStop is { } stop &&
                    stop.StopId == command.StopId && !runspace.IsWatchResumePending)
                {
                    ApplyDebuggerExecutionSummary(runspace, stop, summary, summary.CommandText);
                    if (summary.WasStopped)
                    {
                        const string canceled = "[Debug Console evaluation canceled]";
                        var entry = new OutputEntryViewModel("console", canceled, null, command.Timestamp);
                        runspace.ConsoleEntries.Add(entry);
                        AppendTranscriptEntry(runspace, entry);
                        AppendConsoleLine(transcriptBuilder, canceled);
                    }
                    var prompt = string.IsNullOrWhiteSpace(runspace.CurrentPromptText) ? "PS> " : runspace.CurrentPromptText;
                    AppendConsoleLine(transcriptBuilder, prompt);
                    AppendPromptBlock(runspace, prompt);
                }
                runspace.FinishPendingDebuggerCommand(id);
                break;

            case DebuggerResumedEvent debugResume:
                InvalidateCommandSuggestions(runspace);
                ClearDebuggerSourceStop(runspace);
                runspace.IsDebuggerStopped = false;
                SetWatchEntriesEvaluable(runspace, canEvaluate: false);
                RefreshBreakpointDisplay(runspace);
                runspace.DebugLocation = debugResume.RunToCursorLine is { } cursorLine
                    ? $"Running to line {cursorLine}." : $"Debugger resumed: {debugResume.Action}.";
                runspace.StatusText = runspace.DebugLocation;
                runspace.ReplaceDebuggerLocals([]);
                runspace.SetCallStackFrames([]);
                runspace.SelectedCallStackFrame = null;
                runspace.SelectedDebuggerLocal = null;
                UpdateInspectorFromTarget(runspace);
                break;

            case ExecutionCompletedEvent completed:
                runspace.HasFinishedResults = !runspace.IsStartingProfile;
                runspace.ResultsOutputIncomplete = completed.Summary.WasStopped || completed.Summary.Errors.Count != 0 ||
                    completed.Summary.DebugSourceError is not null;
                runspace.RecordOutputHistory(completed, deliveryId);
                FinishDocumentPreviewStream(runspace);
                runspace.PendingHostPrompt = null;
                runspace.FinishPendingDebuggerCommand();
                if (runspace.CurrentDebuggerStop is not null)
                {
                    InvalidateCommandSuggestions(runspace);
                }

                PublishRichOutputPresentation(runspace, forceChart: true);
                ClearDebuggerSourceStop(runspace);
                runspace.ReviewableExecution = null;
                runspace.IsBusy = false;
                runspace.IsDebuggerPausePending = false;
                runspace.IsDebuggerStopped = false;
                runspace.ResetInspectorDebuggerReveal();
                RefreshLiveInspectorPreview(runspace);
                SetWatchEntriesEvaluable(runspace, canEvaluate: false);
                RefreshBreakpointDisplay(runspace);
                var finishedProfile = runspace.IsStartingProfile;
                runspace.PendingStartupProfile = null;
                runspace.StatusText = finishedProfile ? FormatStartupProfileCompletion(completed.Summary) :
                    completed.Summary.DebugSourceError ?? (completed.Summary.WasStopped
                        ? "Execution stopped."
                        : $"Completed with {completed.Summary.OutputObjects.Count} outputs and {completed.Summary.Errors.Count} errors.");
                runspace.ClearProgress();
                runspace.ReplaceDebuggerLocals([]);
                runspace.SetCallStackFrames([]);
                runspace.SelectedCallStackFrame = null;
                runspace.SelectedDebuggerLocal = null;
                _ = RefreshPromptAsync(runspace);
                if (finishedProfile) _ = RefreshProvidersAsync(runspace);
                if (runspace.RestartableDebugDelivery is { } delivery && delivery.Id == deliveryId)
                {
                    runspace.RestartableDebugDelivery = null;
                    delivery.Completion.TrySetResult(completed.Summary.WasStopped);
                }
                break;
        }
    }

    private static void SetWatchEntriesEvaluable(RunspaceTabViewModel runspace, bool canEvaluate)
    {
        foreach (var watchEntry in runspace.WatchEntries)
        {
            watchEntry.CanEvaluateInDebugger = watchEntry.IsEnabled && canEvaluate;
            watchEntry.CanEvaluateInRunspace = watchEntry.IsEnabled && !canEvaluate;
            if (!canEvaluate && watchEntry.EvaluationSource == DebuggerWatchEvaluationSource.DebuggerFrame)
            {
                watchEntry.RestorePinnedCapture();
                if (watchEntry.RawValue is not (string or bool or char or byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal or DateTime or DateTimeOffset or TimeSpan or Guid))
                {
                    watchEntry.RawValue = null;
                }
                watchEntry.ValueDebuggerStop = null;
                watchEntry.IsStale = true;
            }
        }
    }

    private static void AppendConsoleLine(RunspaceTabViewModel runspace, string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            runspace.ConsoleTranscript += Environment.NewLine;
            return;
        }

        runspace.ConsoleTranscript += text + Environment.NewLine;
    }

    private static void AppendConsoleLine(StringBuilder builder, string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            builder.AppendLine();
            return;
        }

        builder.Append(text);
        builder.AppendLine();
    }

    private void ClearConsoleSurface(RunspaceTabViewModel runspace)
    {
        runspace.ResultsConsoleExecutionId = null;
        runspace.ClearOutputHistory();
        runspace.ConsoleEntries.Clear();
        runspace.ConsoleTranscript = string.Empty;
        runspace.TranscriptBlocks.Clear();
        runspace.ConsoleScrollbackOffset = default;
        runspace.SelectedTranscriptBlock = null;
        _activeTranscriptBlocks.Remove(runspace);
    }

    private async Task RefreshPromptAsync(RunspaceTabViewModel runspace, bool appendToTranscript = true)
    {
        if (_isDisposing || runspace.IsRetired)
        {
            return;
        }

        if (runspace.IsDebuggerStopped)
        {
            if (!appendToTranscript) return;
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (_isDisposing || runspace.IsRetired)
                {
                    return;
                }

                var promptText = string.IsNullOrWhiteSpace(runspace.CurrentPromptText)
                    ? "PS> "
                    : runspace.CurrentPromptText;
                AppendConsoleLine(runspace, promptText);
                AppendPromptBlock(runspace, promptText);
            });
            return;
        }

        try
        {
            var request = runspace.LatestExecutionRequestId;
            var prompt = runspace.Session is IRunspacePromptInfoSource source
                ? await source.GetPromptInfoAsync().ConfigureAwait(false)
                : new RunspacePromptInfo(await runspace.Session.GetPromptTextAsync().ConfigureAwait(false));
            if (_isDisposing || runspace.IsRetired || string.IsNullOrWhiteSpace(prompt.Text))
            {
                return;
            }

            await _uiDispatcher.InvokeAsync(() =>
            {
                if (_isDisposing || runspace.IsRetired || runspace.IsBusy || runspace.LatestExecutionRequestId != request)
                {
                    return;
                }

                runspace.CurrentLocationPath = prompt.Location ?? runspace.CurrentLocationPath;
                runspace.CurrentPromptText = prompt.Text;
                if (appendToTranscript)
                {
                    AppendConsoleLine(runspace, prompt.Text);
                    AppendPromptBlock(runspace, prompt.Text);
                }
            });
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private DocumentTabViewModel? FindDocumentForPath(string? scriptPath)
    {
        if (string.IsNullOrWhiteSpace(scriptPath))
        {
            return null;
        }

        return Documents.FirstOrDefault(document =>
            PathsEqual(document.SourcePath, scriptPath) ||
            PathsEqual(document.WorkingCopyPath, scriptPath));
    }

    private void PopulateDebuggerLocals(RunspaceTabViewModel runspace, IReadOnlyList<DebugVariableInfo> locals,
        string? retainedSelection = null)
    {
        var selectedTarget = runspace.SelectedInspectorTarget;
        runspace.ReplaceDebuggerLocals(locals);
        var visibleLocals = runspace.DebuggerLocalRows;

        // Keep explicit inspector targets across a frame refresh. Restore this frame's
        // previously selected local if the Debug Console refreshed its variable value.
        if (selectedTarget is { SourceKind: "Debugger local", DebuggerScope: { } scope } &&
            ReferenceEquals(scope.Stop, runspace.CurrentDebuggerStop) && scope.FrameIndex == GetSelectedDebuggerFrameIndex(runspace))
        {
            runspace.SelectedDebuggerLocal = visibleLocals.FirstOrDefault(local => local.Name == selectedTarget.DetailText);
        }
        else if (retainedSelection is not null)
        {
            // Scope refresh must not steal an inspector selection from Watch or another surface.
            runspace.RestoreDebuggerLocalSelection(retainedSelection);
            UpdateInspectorFromTarget(runspace);
            return;
        }
        else
        {
            runspace.SelectedDebuggerLocal = selectedTarget is null ? visibleLocals.FirstOrDefault(
                static local => !local.VariableInfo.IsTypeOnly && !local.VariableInfo.IsSummary && local.RawValue is not PSObject) : null;
        }
        if (runspace.SelectedDebuggerLocal is null)
        {
            UpdateInspectorFromTarget(runspace);
        }
    }

    private static int GetSelectedDebuggerFrameIndex(RunspaceTabViewModel runspace) =>
        runspace.SelectedCallStackFrame?.Index ?? 0;

    private static HtmlBlockViewModel ToHtmlBlockViewModel(HtmlRenderBlock block)
    {
        return block switch
        {
            HtmlHeadingBlock heading => new HtmlHeadingBlockViewModel(heading.Text, GetHeadingFontSize(heading.Level)),
            HtmlParagraphBlock paragraph => new HtmlParagraphBlockViewModel(paragraph.Text),
            HtmlPreformattedBlock preformatted => new HtmlPreformattedBlockViewModel(preformatted.Text),
            HtmlListBlock list => new HtmlListBlockViewModel(list.Items.Select((item, index) =>
                new HtmlListItemViewModel(list.Ordered ? $"{index + 1}." : "•", item))),
            HtmlTableBlock table => new HtmlTableBlockViewModel(
                table.Headers,
                table.Rows.Select(static row => new HtmlTableRowViewModel(row))),
            _ => new HtmlParagraphBlockViewModel(block.ToString() ?? string.Empty)
        };
    }

    private static double GetHeadingFontSize(int level)
    {
        return level switch
        {
            <= 1 => 24,
            2 => 21,
            3 => 18,
            4 => 16,
            _ => 14
        };
    }

    private void UpdateInspectorFromSelection(RunspaceTabViewModel runspace)
    {
        if (runspace.IsDebuggerStopped || runspace.IsInspectorSelectionLocked)
        {
            return;
        }

        if (runspace.SelectedOutput?.RawValue is null)
        {
            runspace.DetailsText = "Select output or break in the debugger to inspect state.";
            return;
        }

        EnsureInspectorTarget(runspace, runspace.SelectedOutput.RawValue, "Output", detailText: null, select: true,
            capturedDisplayText: runspace.SelectedOutput.Text, resultSource: runspace.SelectedOutput.ResultSource);
    }

    private void UpdateInspectorFromDebuggerLocal(RunspaceTabViewModel runspace)
    {
        if (!runspace.IsDebuggerStopped || runspace.IsWatchResumePending || runspace.IsApplyingDebuggerLocalProjection ||
            runspace.CurrentDebuggerStop is not { } stop || runspace.SelectedDebuggerLocal is not { } local ||
            !runspace.DebuggerLocals.Contains(local) ||
            !(runspace.SelectedCallStackFrame?.FrameInfo.Locals ?? stop.Locals)
                .Any(variable => ReferenceEquals(variable, local.VariableInfo)))
        {
            return;
        }

        EnsureInspectorTarget(runspace, local.RawValue ?? local.DisplayValue, "Debugger local", local.Name, select: true,
            debuggerScope: new(stop, local.RawValue is null ? null : GetSelectedDebuggerFrameIndex(runspace), IsLocal: true));
    }

    private void UpdateInspectorFromWatchEntry(RunspaceTabViewModel runspace)
    {
        if (!runspace.IsDebuggerStopped || runspace.IsWatchResumePending || runspace.CurrentDebuggerStop is not { } stop ||
            runspace.SelectedWatchEntry is not { } entry ||
            !runspace.WatchEntries.Contains(entry) || entry.EvaluationState == DebuggerWatchEvaluationState.Evaluating)
        {
            return;
        }

        var ownsValue = entry.IsEnabled && ReferenceEquals(entry.ValueDebuggerStop, stop) && !entry.IsStale &&
            entry.EvaluationSource == DebuggerWatchEvaluationSource.DebuggerFrame &&
            entry.EvaluationState == DebuggerWatchEvaluationState.Ready && entry.RawValue is not null && entry.LastUpdatedFrameIndex >= 0;
        EnsureInspectorTarget(runspace, ownsValue ? entry.RawValue! : entry.DisplayValue, "Watch", entry.Expression, select: true,
            debuggerScope: new(stop, ownsValue ? entry.LastUpdatedFrameIndex : null));
    }

    private void TrackInspectorTarget(RunspaceTabViewModel runspace, object? rawValue, string capturedDisplayText, InspectorResultSource? origin)
    {
        if (rawValue is null)
        {
            return;
        }

        EnsureInspectorTarget(runspace, rawValue, "Output", detailText: null, capturedDisplayText: capturedDisplayText);
        if (origin is not null) runspace.FindInspectorTarget(rawValue)?.RecordEmission(origin);
    }

    internal void DrillInspector(RunspaceTabViewModel runspace, InspectorTargetViewModel parent,
        CapturedInspectionValue capture, string path, bool fromTree)
    {
        if (_isDisposing || !ReferenceEquals(SelectedRunspace, runspace) ||
            !ReferenceEquals(runspace.SelectedInspectorTarget, parent) || !CanInspectTargetLive(runspace, parent) ||
            runspace.IsReadingInspectorProperty || runspace.InspectionRequest is not null ||
            capture.Value is not { } value || !runspace.CanDrillInspector(value)) return;

        EnsureInspectorTarget(runspace, value, "Member", path);
        if (runspace.FindInspectorTarget(value) is { } child) runspace.DrillInspector(child, path, fromTree);
    }

    private void EnsureInspectorTarget(
        RunspaceTabViewModel runspace, object rawValue, string sourceKind, string? detailText, bool select = false,
        string? capturedDisplayText = null, DebuggerInspectorScope? debuggerScope = null, InspectorResultSource? resultSource = null)
    {
        if (select && runspace.IsInspectorSelectionLocked)
        {
            return;
        }

        var existing = debuggerScope is null ? runspace.FindInspectorTarget(rawValue) :
            runspace.DebuggerInspectorTargets.FirstOrDefault(target => target.SourceKind == sourceKind && target.DetailText == detailText &&
                target.DebuggerScope is { } origin && ReferenceEquals(origin.Stop, debuggerScope.Stop) &&
                origin.FrameIndex == debuggerScope.FrameIndex);
        if (existing is null || !ReferenceEquals(existing.RawValue, rawValue))
        {
            var identity = _objectDisplayTextService.DescribePassiveIdentity(rawValue);
            var baseValue = rawValue is PSObject wrapper ? wrapper.BaseObject : rawValue;
            if (identity == baseValue.GetType().Name && !string.IsNullOrWhiteSpace(capturedDisplayText))
            {
                var lineEnd = capturedDisplayText.AsSpan().IndexOfAny('\r', '\n');
                var visibleLength = Math.Min(lineEnd < 0 ? capturedDisplayText.Length : lineEnd, 140);
                if (visibleLength > 0)
                {
                    identity = capturedDisplayText[..visibleLength].Trim();
                }
            }
            var targetName = debuggerScope is null ? identity : $"{detailText ?? identity}" +
                (debuggerScope.FrameIndex is { } index ? $" (frame {index})" : " (captured text)");
            var previousIndex = existing is null ? -1 : runspace.InspectorTargets.IndexOf(existing);
            var displayIndex = existing?.PickerOrdinal ?? runspace.NextInspectorTargetOrdinal;
            var prefix = $"({displayIndex}) {sourceKind}: ";
            existing = new InspectorTargetViewModel(
                prefix + targetName,
                rawValue,
                sourceKind,
                DescribeObjectType(rawValue),
                detailText ?? identity,
                pickerIdentity: targetName,
                pickerOrdinal: displayIndex)
            {
                DebuggerScope = debuggerScope,
                PassiveIdentityPrefix = debuggerScope is null && baseValue is PSCustomObject ? prefix : null,
                DetailFollowsIdentity = detailText is null
            };
            if (previousIndex >= 0)
            {
                runspace.InspectorTargets[previousIndex] = existing;
            }
            else
            {
                runspace.InspectorTargets.Add(existing);
            }
        }

        if (select) existing.RecordExplicitSelection(resultSource);
        if ((select || runspace.SelectedInspectorTarget is null) &&
            !ReferenceEquals(runspace.SelectedInspectorTarget, existing))
        {
            runspace.SelectedInspectorTarget = existing;
        }
        else if (select)
        {
            UpdateInspectorFromTarget(runspace);
        }
    }

    private static void CancelInspectorEdits(RunspaceTabViewModel runspace, PropertyEntryViewModel? confirmedEdit = null)
    {
        foreach (var entry in runspace.InspectorEntries)
        {
            if (!ReferenceEquals(entry, confirmedEdit) && (entry.IsEditing || entry.IsCommitting))
            {
                entry.CancelEdit();
            }
        }
    }

    private void RefreshInspectorPresentation(RunspaceTabViewModel runspace, InspectorSelection? selection = null,
        PropertyEntryViewModel? confirmedEdit = null)
    {
        CancelInspectorEdits(runspace, confirmedEdit);
        runspace.PublishInspectorSheet([]);

        var snapshot = runspace.CurrentInspectorSnapshot;
        runspace.CapturedInspectorEntries = snapshot is null ? [] : BuildInspectorEntries(runspace).ToArray();
        if (snapshot is null)
        {
            runspace.ClearInspectorTree();
            runspace.InspectorSourceLabel = "No object selected.";
            runspace.InspectorSourceDetailText = string.Empty;
            runspace.InspectorTypeName = string.Empty;
            runspace.InspectorPreviewText = string.Empty;
            runspace.InspectorStatsText = string.Empty;
            runspace.InspectorRawText = string.Empty;
            runspace.SelectedInspectorEntry = null;
            runspace.SelectedPropertyNode = null;
            runspace.InspectorSelectionSource = InspectorSelectionOrigin.None;
            UpdateSelectedPropertyDetails(runspace);
            runspace.NotifyInspectorFilterProjection();
            return;
        }

        ApplyInspectorProjection(runspace, selection: selection ?? new(InspectorSelectionOrigin.None, null, null));
        ApplyInspectorSourceMetadata(runspace);
        runspace.DetailsText = snapshot.DetailsText;

        if (selection is not null)
        {
            return;
        }

        runspace.SelectedInspectorEntry = runspace.InspectorEntries.FirstOrDefault();
        if (runspace.SelectedInspectorEntry is null)
        {
            runspace.SelectedPropertyNode = runspace.PropertyTree.FirstOrDefault();
        }
    }

    internal void SetInspectorCategoryExpanded(RunspaceTabViewModel runspace, InspectorCategoryHeader header, bool expanded)
    {
        if (ReferenceEquals(SelectedRunspace, runspace) && runspace.SetInspectorCategoryExpanded(header, expanded))
        {
            ApplyInspectorProjection(runspace, reprojectTree: false);
        }
    }

    internal void SetInspectorCategoriesExpanded(RunspaceTabViewModel runspace, bool expanded)
    {
        if (ReferenceEquals(SelectedRunspace, runspace) && runspace.SetInspectorCategoriesExpanded(expanded))
        {
            ApplyInspectorProjection(runspace, reprojectTree: false);
        }
    }

    internal bool SetInspectorPropertyPinned(RunspaceTabViewModel runspace, PropertyEntryViewModel entry, bool pinned)
    {
        if (!ReferenceEquals(SelectedRunspace, runspace) || !runspace.SetInspectorPropertyPinned(entry, pinned))
        {
            return false;
        }

        ApplyInspectorProjection(runspace, reprojectTree: false);
        return true;
    }

    internal void ClearInspectorPropertyPins(RunspaceTabViewModel runspace)
    {
        if (ReferenceEquals(SelectedRunspace, runspace) && runspace.ClearInspectorPropertyPins())
        {
            ApplyInspectorProjection(runspace, reprojectTree: false);
        }
    }

    private void ApplyInspectorProjection(RunspaceTabViewModel runspace, bool reprojectTree = true, InspectorSelection? selection = null)
    {
        runspace.UpdateInspectorPinFlags();
        var filter = runspace.InspectorSearchText.Trim();
        var previousEntry = runspace.SelectedInspectorEntry;
        var origin = selection?.Origin ?? runspace.InspectorSelectionSource;
        var treePath = selection is null ? runspace.SelectedPropertyNode?.CapturedPath : selection.TreePath;

        // A filter never chooses a new target for Read Selected or changes where Copy Path points.
        runspace.IsUpdatingInspectorSelection = true;
        try
        {
            if (reprojectTree) runspace.ProjectInspectorTree(filter);
            var matching = runspace.FilterInspectorSheetEntries(filter);
            var sorted = (runspace.InspectorNameOrder switch
            {
                InspectorNameOrder.Ascending => matching.OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase),
                InspectorNameOrder.Descending => matching.OrderByDescending(entry => entry.Name, StringComparer.OrdinalIgnoreCase),
                _ => matching
            }).ToArray();
            var (visible, categories) = runspace.ProjectInspectorCategories(sorted, filter.Length != 0);
            var matches = visible.ToHashSet();
            foreach (var entry in runspace.InspectorEntries)
            {
                if (!matches.Contains(entry) && (entry.IsEditing || entry.IsCommitting))
                {
                    entry.CancelEdit();
                }
            }

            // Replace the view in one update. Inserting ahead of a retained row can
            // leave stale native ListBox containers after clearing a filter.
            runspace.PublishInspectorSheet(visible, categories);
            if (runspace.InlineSelectionPath is { } inline && runspace.FindInlineSheetRow(inline) is null)
            {
                if (treePath == inline)
                {
                    treePath = null;
                    runspace.SelectedPropertyNode = null;
                }
                runspace.SetInlineSelectionPath(null);
            }

            runspace.SelectedInspectorEntry = selection is null
                ? previousEntry is not null && matches.Contains(previousEntry) ? previousEntry : null
                : selection.SheetPath is { } sheetPath ? visible.FirstOrDefault(entry => entry.CapturedPath == sheetPath) : null;
            if (origin == InspectorSelectionOrigin.Sheet && runspace.SelectedInspectorEntry is { } selectedEntry)
            {
                ApplyInspectorSheetSelection(runspace, selectedEntry);
            }
            else if (origin == InspectorSelectionOrigin.Tree)
            {
                if (reprojectTree)
                {
                    runspace.SelectedPropertyNode = treePath is null ? null : runspace.FindInspectorTreeNode(treePath);
                }
                ActivateInspectorTreeSelection(runspace);
            }
            else
            {
                runspace.SelectedPropertyNode = null;
                ActivateInspectorTreeSelection(runspace);
            }
        }
        finally
        {
            runspace.IsUpdatingInspectorSelection = false;
        }

        if (!ReferenceEquals(previousEntry, runspace.SelectedInspectorEntry))
        {
            CancelSelectedInspectorRead(runspace);
        }
        runspace.InspectorStatsText = runspace.CurrentInspectorSnapshot is null ? string.Empty :
            $"{runspace.InspectorEntries.Count} summary entries • {CountPropertyNodes(runspace.PropertyTree)} tree nodes";
        runspace.NotifyInspectorFilterProjection();
    }

    private IEnumerable<PropertyEntryViewModel> BuildInspectorEntries(RunspaceTabViewModel runspace)
    {
        var rawValue = runspace.CurrentInspectorRawValue;
        if (rawValue is null || runspace.InspectedTarget is not { } target)
        {
            yield break;
        }

        var stop = runspace.CurrentDebuggerStop;
        var frame = GetSelectedDebuggerFrameIndex(runspace);
        var sessionSnapshot = runspace.InspectorSessionSnapshot;
        var allowEditing = runspace.CurrentInspectorSnapshot is { IsPreview: false } && CanInspectTargetLive(runspace, target);
        var collectionPaths = runspace.CurrentInspectorSnapshot?.Tree.SelectMany(root => root.Children)
            .Where(node => node.HasCapturedCollectionItems).Select(node => node.CapturedPath).ToHashSet();
        foreach (var property in runspace.CurrentInspectorSnapshot?.SummaryEntries ?? [])
        {
            var type = property.ValueType;
            var typeName = type?.Name ?? string.Empty;
            var isEditable = allowEditing && !property.IsError && property.IsWritable && IsSupportedInspectorEditType(type);
            var enumOptions = type is not null && ResolveUnderlyingInspectorType(type)?.IsEnum == true
                ? Enum.GetNames(ResolveUnderlyingInspectorType(type)!)
                : null;

            PropertyEntryViewModel? entry = null;
            bool IsCurrentEntry() => !_isDisposing && ReferenceEquals(SelectedRunspace, runspace) &&
                !runspace.IsWatchResumePending && ReferenceEquals(runspace.CurrentDebuggerStop, stop) &&
                (stop is null || GetSelectedDebuggerFrameIndex(runspace) == frame) &&
                ReferenceEquals(runspace.SelectedInspectorTarget, target) && CanInspectTargetLive(runspace, target) &&
                ReferenceEquals(runspace.CurrentInspectorRawValue, rawValue) &&
                entry is not null && runspace.InspectorEntries.Contains(entry);

            Func<object?, CancellationToken, Task>? commit = null;
            Func<CancellationToken, Task>? refresh = null;
            if (isEditable)
            {
                var propertyName = property.Name;
                commit = async (value, cancellationToken) =>
                {
                    if (!IsCurrentEntry())
                    {
                        throw new InvalidOperationException("The selected property has changed.");
                    }

                    if (stop is not null)
                    {
                        runspace.InvalidateDebuggerCommandContext();
                    }
                    if (stop is null && property.IsDirectNote)
                    {
                        if (sessionSnapshot is null || !ReferenceEquals(runspace.InspectorSessionSnapshot, sessionSnapshot))
                            throw new InvalidOperationException("The selected property capture has changed.");
                        var storedEdit = await runspace.Session.SetCapturedInspectorNoteAsync(rawValue, sessionSnapshot,
                            propertyName, value, cancellationToken);
                        if (storedEdit is not null && IsCurrentEntry())
                            runspace.InspectorStoredUndo = runspace.InspectorEvaluatesDeferred ? null : (target, storedEdit);
                    }
                    else
                    {
                        await runspace.Session.SetInspectablePropertyAsync(rawValue, propertyName, value, cancellationToken, stop, frame);
                        if (stop is null && IsCurrentEntry()) runspace.InspectorStoredUndo = null;
                    }
                };
                refresh = cancellationToken =>
                {
                    if (!IsCurrentEntry())
                    {
                        return Task.CompletedTask;
                    }

                    var readback = UpdateInspectorFromTargetAsync(runspace, force: true,
                        evaluateDeferred: runspace.InspectorEvaluatesDeferred, committingEntry: entry,
                        cancellationToken: cancellationToken);
                    InvalidateOutputData(runspace);
                    return readback;
                };
            }

            entry = new PropertyEntryViewModel(
                property.Name,
                property.Value,
                typeName,
                isEditable,
                type,
                enumOptions,
                commit,
                refresh)
            {
                CanReadLive = allowEditing && property.CanReadLive,
                CanEditCollection = allowEditing && stop is null && property.CanEditCollection,
                Category = property.Category,
                CapturedValue = property.CapturedValue,
                HasCapturedCollectionItems = collectionPaths?.Contains(
                    CapturedPropertyPath.Property(CapturedPropertyPath.Root, property.Name)) == true
            };

            if (isEditable)
            {
                entry.UpdateCurrentValue(property.RawValue is PSObject wrapper ? wrapper.BaseObject : property.RawValue);
            }
            yield return entry;
        }
    }

    private static Type? ResolveUnderlyingInspectorType(Type? type) =>
        type is null ? null : Nullable.GetUnderlyingType(type) ?? type;

    private static bool IsSupportedInspectorEditType(Type? type)
    {
        var underlyingType = ResolveUnderlyingInspectorType(type);
        if (underlyingType is null)
        {
            return false;
        }

        return underlyingType == typeof(string) ||
               underlyingType == typeof(bool) ||
               underlyingType.IsEnum ||
               underlyingType == typeof(byte) ||
               underlyingType == typeof(sbyte) ||
               underlyingType == typeof(short) ||
               underlyingType == typeof(ushort) ||
               underlyingType == typeof(int) ||
               underlyingType == typeof(uint) ||
               underlyingType == typeof(long) ||
               underlyingType == typeof(ulong) ||
               underlyingType == typeof(float) ||
               underlyingType == typeof(double) ||
               underlyingType == typeof(decimal) ||
               underlyingType == typeof(char);
    }

    private static string DescribeInspectorSource(object? rawValue)
    {
        if (rawValue is null)
        {
            return "No object selected.";
        }

        var type = rawValue.GetType();
        return $"{type.Name} from live output";
    }

    private static int CountPropertyNodes(IEnumerable<PropertyNodeViewModel> nodes) =>
        nodes.Sum(node => node.IsCollectionPage ? 0 : 1 + CountPropertyNodes(node.Children));

    private void ApplyInspectorSourceMetadata(RunspaceTabViewModel runspace)
    {
        var selectedTarget = runspace.InspectedTarget;
        if (selectedTarget is not null && ReferenceEquals(selectedTarget.RawValue, runspace.CurrentInspectorRawValue))
        {
            runspace.InspectorSourceLabel = selectedTarget.DebuggerScope is null ? selectedTarget.SourceKind :
                $"{selectedTarget.SourceKind} {selectedTarget.DetailText}";
            runspace.InspectorSourceDetailText = selectedTarget.DebuggerScope?.FrameIndex is { } index ?
                $"{selectedTarget.DetailText} (frame {index})" : selectedTarget.DetailText;
            runspace.InspectorTypeName = selectedTarget.TypeName;
            return;
        }

        runspace.InspectorSourceLabel = DescribeInspectorSource(runspace.CurrentInspectorRawValue);
        runspace.InspectorSourceDetailText = string.Empty;
    }

    private static string DescribeInspectorType(object rawValue)
    {
        if (rawValue is System.Management.Automation.PSObject psObject)
        {
            var powerShellType = psObject.BaseObject is PSCustomObject
                ? psObject.TypeNames.FirstOrDefault(static name => !string.IsNullOrWhiteSpace(name)) : null;
            if (!string.IsNullOrWhiteSpace(powerShellType))
            {
                return powerShellType;
            }

            if (psObject.BaseObject is not null)
            {
                return psObject.BaseObject.GetType().FullName ?? psObject.BaseObject.GetType().Name;
            }
        }

        return rawValue.GetType().FullName ?? rawValue.GetType().Name;
    }

    private static string DescribeObjectType(object? rawValue)
    {
        if (rawValue is null)
        {
            return "null";
        }

        return rawValue is System.Management.Automation.PSObject psObject
            ? DescribeInspectorType(psObject)
            : rawValue.GetType().FullName ?? rawValue.GetType().Name;
    }

    private static void UpdateSelectedPropertyDetails(RunspaceTabViewModel runspace)
    {
        var node = runspace.SelectedPropertyNode;
        runspace.SelectedPropertyName = node?.Name ?? "Select a property node to inspect it.";
        runspace.SelectedPropertyTypeName = node?.TypeName ?? string.Empty;
        runspace.SelectedPropertyValue = node?.DisplayValue ?? string.Empty;
        runspace.SelectedPropertyPath = node?.CapturedPath;
    }

    internal static void ActivateInspectorSheetSelection(RunspaceTabViewModel runspace)
    {
        if (runspace.SelectedInspectorEntry is null && runspace.InspectorSelectionSource != InspectorSelectionOrigin.Sheet)
        {
            return;
        }

        runspace.IsUpdatingInspectorSelection = true;
        try
        {
            if (runspace.SelectedInspectorEntry is { } entry)
            {
                ApplyInspectorSheetSelection(runspace, entry);
            }
            else
            {
                runspace.SelectedPropertyNode = null;
                ActivateInspectorTreeSelection(runspace);
            }
        }
        finally
        {
            runspace.IsUpdatingInspectorSelection = false;
        }
    }

    internal static void ActivateInspectorTreeSelection(RunspaceTabViewModel runspace)
    {
        if (runspace.InlineSelectionPath != runspace.SelectedPropertyNode?.CapturedPath)
            runspace.SetInlineSelectionPath(null);
        runspace.InspectorSelectionSource = runspace.SelectedPropertyNode is null
            ? InspectorSelectionOrigin.None : InspectorSelectionOrigin.Tree;
        UpdateSelectedPropertyDetails(runspace);
    }

    private static void ApplyInspectorSheetSelection(RunspaceTabViewModel runspace, PropertyEntryViewModel entry)
    {
        runspace.SetInlineSelectionPath(null);
        var path = entry.CapturedPath;
        // Summary rows are root properties, not equally named nested properties or dictionary keys.
        var matchingNode = path is null ? null : runspace.PropertyTree.SelectMany(static root => root.Children)
            .FirstOrDefault(node => node.CapturedPath == path);
        // This highlight is a mirror, not an explicit choice made in Details.
        runspace.SelectedPropertyNode = matchingNode;
        runspace.InspectorSelectionSource = InspectorSelectionOrigin.Sheet;

        if (matchingNode is not null)
        {
            UpdateSelectedPropertyDetails(runspace);
            return;
        }

        runspace.SelectedPropertyName = entry.Name;
        runspace.SelectedPropertyTypeName = entry.TypeName;
        runspace.SelectedPropertyValue = entry.Value;
        runspace.SelectedPropertyPath = path;
    }

    private static bool IsBreakpointForDocument(DocumentTabViewModel document, string breakpointPath)
    {
        if (string.IsNullOrWhiteSpace(breakpointPath))
        {
            return false;
        }

        return PathsEqual(document.SourcePath, breakpointPath) || PathsEqual(document.WorkingCopyPath, breakpointPath);
    }

    private static bool PathsEqual(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
        {
            return false;
        }

        try
        {
            return string.Equals(
                Path.GetFullPath(left),
                Path.GetFullPath(right),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch (Exception)
        {
            return string.Equals(left, right, StringComparison.Ordinal);
        }
    }

    private void UpdateCommandStates()
    {
        UpdateRunspaceActionStates();
        if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(UpdateCommandStates);
            return;
        }

        RunCommandCommand.NotifyCanExecuteChanged();
        RunDocumentCommand.NotifyCanExecuteChanged();
        RunParagraphCommand.NotifyCanExecuteChanged();
        RunSingleLineCommand.NotifyCanExecuteChanged();
        NewDocumentCommand.NotifyCanExecuteChanged();
        CloseSelectedDocumentCommand.NotifyCanExecuteChanged();
        RevertSelectedDocumentCommand.NotifyCanExecuteChanged();
        NotifyDebugLaunchAndResumeAvailability();
        NotifyRestartAvailability();
        ParseDocumentCommand.NotifyCanExecuteChanged();
        ToggleBreakpointCommand.NotifyCanExecuteChanged();
        ToggleWorkspaceBreakpointMuteCommand.NotifyCanExecuteChanged();
        ToggleBreakpointEnabledCommand.NotifyCanExecuteChanged();
        RemoveBreakpointCommand.NotifyCanExecuteChanged();
        ToggleBookmarkCommand.NotifyCanExecuteChanged();
        NextBookmarkCommand.NotifyCanExecuteChanged();
        PreviousBookmarkCommand.NotifyCanExecuteChanged();
        TogglePropertyPaneCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanReviewStopAllRunspaces));
        RefreshProvidersCommand.NotifyCanExecuteChanged();
        LoadHelpCommand.NotifyCanExecuteChanged();
        OpenHelpOnlineCommand.NotifyCanExecuteChanged();
        RunRegion1Command.NotifyCanExecuteChanged();
        RunRegion2Command.NotifyCanExecuteChanged();
        RunRegion3Command.NotifyCanExecuteChanged();
        RunRegion4Command.NotifyCanExecuteChanged();
        RunRegion5Command.NotifyCanExecuteChanged();
        RunRegion6Command.NotifyCanExecuteChanged();
        RunRegion7Command.NotifyCanExecuteChanged();
        RunRegion8Command.NotifyCanExecuteChanged();
        RunRegion9Command.NotifyCanExecuteChanged();
        PauseDebugCommand.NotifyCanExecuteChanged();
        RunToCursorCommand.NotifyCanExecuteChanged();
        ShowNextStatementCommand.NotifyCanExecuteChanged();
        DetachDebuggerCommand.NotifyCanExecuteChanged();
        EvaluateWatchExpressionCommand.NotifyCanExecuteChanged();
        AddLocalToWatchCommand.NotifyCanExecuteChanged();
        EvaluateWatchNowCommand.NotifyCanExecuteChanged();
        RefreshWatchEntryCommand.NotifyCanExecuteChanged();
        RemoveWatchExpressionCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanOpenQuickWatch));
        RefreshDebuggerStateCommand.NotifyCanExecuteChanged();
        ExportChartCommand.NotifyCanExecuteChanged();
        ExportChartImageCommand.NotifyCanExecuteChanged();
        ExportGroupedResultsCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanOpenGroupedResultChart));
        OnPropertyChanged(nameof(CanOpenGroupedResultSummary));
        OnPropertyChanged(nameof(CanUseResultsLayout));
        SaveResultsSnapshotCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanSearchStoredResults));
        OnPropertyChanged(nameof(CanCompareCurrentResults));
        OpenSelectedProviderItemCommand.NotifyCanExecuteChanged();
        ReloadSelectedProviderCommand.NotifyCanExecuteChanged();
        SetSelectedProviderLocationCommand.NotifyCanExecuteChanged();
    }

    private bool CanExecuteAgainstRunspace() => SelectedRunspace is not null;

    private bool CanExecuteAgainstDocument() => SelectedRunspace is not null && SelectedDocument is not null;

    private bool CanRunAgainstDocument() => SelectedRunspace is { IsStartingProfile: false } && SelectedDocument is not null;

    private bool CanStartFileLaunch(RunspaceTabViewModel runspace) => !_isDisposing && runspace is
        { IsRetired: false, IsBusy: false, IsDebuggerStopped: false, IsStartingProfile: false, PendingHostPrompt: null };

    private bool CanStartDocumentDebugger() => SelectedDocument is not null && SelectedRunspace is { } runspace && CanStartFileLaunch(runspace);

    private bool CanCloseSelectedDocument() => SelectedDocument is not null;

    private bool CanRevertSelectedDocument() => !string.IsNullOrWhiteSpace(SelectedDocument?.SourcePath);

    private bool CanStartOrContinueDebug() => CanResumeDebugger() || CanStartDocumentDebugger();

    private void NotifyDebugLaunchAndResumeAvailability()
    {
        DebugDocumentCommand.NotifyCanExecuteChanged();
        StartOrContinueDebugCommand.NotifyCanExecuteChanged();
        ContinueDebugCommand.NotifyCanExecuteChanged();
        StepIntoCommand.NotifyCanExecuteChanged();
        StepOverCommand.NotifyCanExecuteChanged();
        StepOutCommand.NotifyCanExecuteChanged();
    }

    private bool CanAddOrUpdateWatchExpression() =>
        SelectedRunspace is { IsPausedWatchActive: false, IsWatchResumePending: false, PendingDebuggerCommand: null } runspace &&
        !string.IsNullOrWhiteSpace(runspace.WatchExpressionInput);

    private bool CanExplicitlyRefreshWatches() => SelectedRunspace is
        { IsDebuggerStopped: true, IsPausedWatchActive: false, IsWatchResumePending: false, PendingDebuggerCommand: null };

    private bool CanEvaluateWatchNow()
    {
        if (SelectedRunspace is not { IsDebuggerStopped: false, IsWatchResumePending: false, IsStartingProfile: false } runspace)
        {
            return false;
        }

        var expression = runspace.WatchExpressionInput.Trim();
        return expression.Length > 0
            ? FindWatchEntryForInput(runspace, expression)?.IsEnabled != false
            : runspace.EditingWatchEntry is null && runspace.SelectedVisibleWatchEntry is { IsEnabled: true };
    }

    private bool CanResumeDebugger() => SelectedRunspace is { } runspace && CanResumeWorkbenchStop(runspace);

    internal bool CanResumeWorkbenchStop(RunspaceTabViewModel runspace) => !_isDisposing && Runspaces.Contains(runspace) && runspace is
        { IsRetired: false, IsDebuggerStopped: true, CurrentDebuggerStop: not null, IsWatchResumePending: false,
            IsPausedWatchActive: false, PendingDebuggerCommand: null, PendingHostPrompt: null };

    private bool CanOpenHelpOnline() => ParseWebHelpUri(SelectedRunspace?.HelpContent?.OnlineHelpUri) is not null;

    private static Uri? ParseWebHelpUri(string? text) => Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
        ? uri : null;

    private bool CanExportChart() => SelectedRunspace?.HasChartData == true;

    private bool CanOpenSelectedProviderItem() => SelectedRunspace is { } runspace &&
        ProviderActionTarget(runspace)?.CanOpenInEditor == true;

    private bool CanReloadSelectedProvider() => SelectedRunspace?.SelectedProvider?.IsContainer == true;

    public bool TryMoveCommandHistory(int direction)
    {
        if (SelectedRunspace is null)
        {
            return false;
        }

        return SelectedRunspace.TryMoveHistory(direction);
    }

    public bool TryMoveTranscriptHistory(int direction)
    {
        return SelectedRunspace?.TryMoveTranscriptSelection(direction) == true;
    }

    public bool TryExpandSelectedTranscriptHistory()
    {
        return SelectedRunspace?.ExpandSelectedTranscriptBlock() == true;
    }

    public bool TryCollapseSelectedTranscriptHistory()
    {
        return SelectedRunspace?.CollapseSelectedTranscriptBlock() == true;
    }

    public bool TryToggleSelectedTranscriptHistory()
    {
        return SelectedRunspace?.ToggleSelectedTranscriptBlock() == true;
    }

    public bool TryFocusLatestTranscriptHistory()
    {
        if (SelectedRunspace is null)
        {
            return false;
        }

        SelectedRunspace.SelectLatestTranscriptBlock();
        return SelectedRunspace.SelectedTranscriptBlock is not null;
    }

    public bool TryFocusOldestTranscriptHistory()
    {
        if (SelectedRunspace is null)
        {
            return false;
        }

        SelectedRunspace.SelectOldestTranscriptBlock();
        return SelectedRunspace.SelectedTranscriptBlock is not null;
    }

    public CommandTextEditResult? ApplySelectedCommandSuggestion(int cursorIndex = -1)
    {
        return SelectedRunspace is { } runspace && GetApplicableCommandSuggestion(runspace, cursorIndex) is
            { Item.SourceDiskWitness: null } suggestion ? ApplyCommandSuggestion(runspace, suggestion) : null;
    }

    internal async Task<CommandTextEditResult?> ApplySelectedCommandSuggestionAsync(int cursorIndex, Func<bool> canApply)
    {
        if (SelectedRunspace is not { } runspace || GetApplicableCommandSuggestion(runspace, cursorIndex) is not { } suggestion ||
            !canApply()) return null;

        if (suggestion.Item.SourceDiskWitness is { } witness)
        {
            if (runspace.IsBusy || runspace.IsDebuggerStopped) return null;
            var textRevision = runspace.CommandTextRevision;
            var executionRevision = runspace.ExecutionRevision;
            if (!await witness.IsCurrentAsync(CancellationToken.None) || !canApply() || _isDisposing ||
                !ReferenceEquals(SelectedRunspace, runspace) || runspace.IsRetired || runspace.IsBusy || runspace.IsDebuggerStopped ||
                runspace.CommandTextRevision != textRevision || runspace.ExecutionRevision != executionRevision ||
                !ReferenceEquals(GetApplicableCommandSuggestion(runspace, cursorIndex), suggestion)) return null;
        }

        return ApplyCommandSuggestion(runspace, suggestion);
    }

    private static CompletionSuggestionViewModel? GetApplicableCommandSuggestion(RunspaceTabViewModel runspace, int cursorIndex) =>
        (cursorIndex < 0 || cursorIndex == runspace.CommandCaretIndex) &&
        (!runspace.IsDebuggerStopped || !runspace.IsWatchResumePending) &&
        runspace.SelectedCommandSuggestion is { } suggestion && runspace.CommandSuggestions.Contains(suggestion) &&
        !suggestion.Item.IsBlockedAtCaret(Math.Clamp(runspace.CommandCaretIndex, 0, runspace.CommandText.Length)) ? suggestion : null;

    private CommandTextEditResult ApplyCommandSuggestion(RunspaceTabViewModel runspace, CompletionSuggestionViewModel suggestion)
    {
        var result = _commandTextEditService.ApplyCompletion(runspace.CommandText, suggestion.Item, runspace.CommandCaretIndex);
        runspace.CommandText = result.Text;
        runspace.CommandCaretIndex = result.CaretIndex;
        return result;
    }

    public Task<IReadOnlyList<CompletionItem>> GetEditorCompletionsAsync(string text, int caretIndex, CancellationToken cancellationToken = default)
    {
        var runspace = SelectedRunspace;
        return runspace is null
            ? Task.FromResult<IReadOnlyList<CompletionItem>>([])
            : runspace.Session.CompleteEditorAsync(text, caretIndex, cancellationToken);
    }

    internal Task<CommentHelpScaffold?> CreateCommentHelpScaffoldAsync(string text, int caret, bool script, CancellationToken cancellationToken) =>
        script ? _commentHelpScaffoldService.CreateScriptAsync(text, cancellationToken)
            : _commentHelpScaffoldService.CreateAsync(text, caret, cancellationToken);

    private static IReadOnlyList<string> NormalizeLines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');

    private static void SortLineCollection(IList<int> lines)
    {
        var sorted = lines.OrderBy(static line => line).Distinct().ToArray();
        for (var index = lines.Count - 1; index >= 0; index--)
        {
            lines.RemoveAt(index);
        }

        foreach (var line in sorted)
        {
            lines.Add(line);
        }
    }

    private static void MoveCaretToLine(DocumentTabViewModel document, int targetLine, int targetColumn = 1)
    {
        var lines = NormalizeLines(document.Text);
        if (lines.Count == 0)
        {
            document.CaretLine = 1;
            document.CaretColumn = 1;
            document.CaretOffset = 0;
            return;
        }

        targetLine = Math.Clamp(targetLine, 1, lines.Count);
        var offset = 0;
        var currentLine = 1;
        while (currentLine < targetLine && offset < document.Text.Length)
        {
            var nextLineBreak = document.Text.IndexOfAny(['\r', '\n'], offset);
            if (nextLineBreak < 0)
            {
                offset = document.Text.Length;
                break;
            }

            offset = nextLineBreak + 1;
            if (document.Text[nextLineBreak] == '\r' &&
                offset < document.Text.Length &&
                document.Text[offset] == '\n')
            {
                offset++;
            }

            currentLine++;
        }

        document.CaretLine = targetLine;
        document.CaretColumn = Math.Clamp(targetColumn, 1, lines[targetLine - 1].Length + 1);
        document.CaretOffset = Math.Min(offset + document.CaretColumn - 1, document.Text.Length);
    }

    private ProviderItemViewModel CreateProviderItemViewModel(RunspaceTabViewModel owningRunspace, ProviderEntry entry,
        ProviderItemViewModel? parent = null)
    {
        var item = new ProviderItemViewModel(
            entry.Name,
            entry.DisplayPath,
            entry.ProviderName,
            entry.IsContainer,
            entry.Root,
            entry.Description,
            entry.RawValue)
        {
            LiteralProviderPath = entry.LiteralProviderPath,
            LocationPath = entry.LocationPath,
            ParentLocationPath = RunspaceTabViewModel.AddressOf(parent) ?? entry.ParentLocationPath,
            SizeBytes = entry.SizeBytes,
            LastModifiedUtc = entry.LastModifiedUtc
        };
        item.PropertyChanged += (_, args) =>
        {
            // A cached disclosure needs no reload or rebuild of the active Children selection.
            if (args.PropertyName == nameof(ProviderItemViewModel.IsExpanded) && item.IsExpanded &&
                (!item.HasLoadedChildren || item.LoadState == ProviderLoadState.Error))
            {
                _ = LoadProviderChildrenAsync(owningRunspace, item);
            }
        };

        return item;
    }

    private DocumentTabViewModel CreateDocumentTab(string title, string text, string? sourcePath = null, WorkspaceTextEncoding? encoding = null)
    {
        var document = new DocumentTabViewModel(title, text, sourcePath, encoding);
        TrackSourceNavigation(document);
        TrackBookmarks(document);
        TrackDocumentBreakpoints(document);
        document.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(DocumentTabViewModel.IsPreview) && !document.IsPreview && Documents.Contains(document))
            {
                RememberOpenedDocument(document);
            }
            if (args.PropertyName is nameof(DocumentTabViewModel.IsDirty) or nameof(DocumentTabViewModel.SourcePath) or
                nameof(DocumentTabViewModel.WorkingCopyPath) or nameof(DocumentTabViewModel.Text))
            {
                OnRestartEntryChanged(document);
            }
            if (args.PropertyName is nameof(DocumentTabViewModel.IsDirty) or nameof(DocumentTabViewModel.SourcePath))
            {
                RefreshFileExplorerDirtyState();
            }

            if (args.PropertyName == nameof(DocumentTabViewModel.SourcePath) && ReferenceEquals(document, SelectedDocument))
            {
                _fileExplorerRevealRevision++;
                RevertSelectedDocumentCommand.NotifyCanExecuteChanged();
                QueueExplorerFollow();
            }
            if (args.PropertyName == nameof(DocumentTabViewModel.SourcePath) ||
                (args.PropertyName == nameof(DocumentTabViewModel.IsDirty) && !document.IsDirty))
            {
                RefreshDocumentBreakpointPaths(document);
            }

            if ((args.PropertyName is nameof(DocumentTabViewModel.SourcePath) or nameof(DocumentTabViewModel.WorkingCopyPath)) &&
                SelectedRunspace is { } runspace)
            {
                // Save As can retarget the tab without changing any native breakpoint or the selection.
                ApplyBreakpointLinesToDocument(document, runspace.Breakpoints);
                if (runspace.CurrentDebuggerStop is not null)
                {
                    RefreshDebuggerExecutionMarker();
                }
            }
        };

        return document;
    }

    private FileExplorerItemViewModel CreateFileExplorerItem(WorkspaceFileEntry entry)
    {
        var item = new FileExplorerItemViewModel(entry.Name, entry.FullPath, entry.IsDirectory, entry.HasChildren)
        {
            HiddenAttribute = entry.HiddenAttribute
        };
        if (item.IsDirectory) item.DirectoryItems.SetFilter(_explorerVisibility);
        item.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(FileExplorerItemViewModel.IsExpanded) && !_applyingExplorerSession)
            {
                _explorerSessionDisclosureRevision++;
                QueueRecoveryCheckpoint();
                if (item.IsExpanded)
                {
                    _ = EnsureFileExplorerChildrenLoadedAsync(item);
                }
                else
                {
                    InvalidatePendingExplorerFollow();
                }
                SyncExplorerWatches();
            }
        };

        item.IsDirty = IsDocumentDirty(item.FullPath);
        ApplyExplorerParseCount(item);
        ApplyExplorerGitDecoration(item);
        return item;
    }

    private Task EnsureFileExplorerChildrenLoadedAsync(FileExplorerItemViewModel item)
    {
        if (!item.IsDirectory || item.LoadState is FileExplorerLoadState.Loaded or FileExplorerLoadState.Empty)
        {
            return Task.CompletedTask;
        }

        return item.ChildrenLoadTask is { IsCompleted: false } pending
            ? pending
            : item.ChildrenLoadTask = LoadFileExplorerChildrenAsync(item);
    }

    private async Task LoadFileExplorerChildrenAsync(FileExplorerItemViewModel item)
    {
        var loadRevision = ++item.ChildrenLoadRevision;
        var treeRevision = _workspaceTreeRevision;
        item.LoadErrorText = null;
        item.LoadState = FileExplorerLoadState.Loading;
        item.Children.Clear();
        item.Children.Add(FileExplorerItemViewModel.CreatePlaceholder(FileExplorerItemViewModel.LoadingLabel));

        try
        {
            var entries = await _workspaceFileService.GetEntriesAsync(item.FullPath).ConfigureAwait(false);
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!IsCurrent())
                {
                    return;
                }

                item.Children.Clear();
                foreach (var entry in entries)
                {
                    item.Children.Add(CreateFileExplorerItem(entry));
                }

                item.ChildrenLoaded = true;
                item.HasChildren = item.Children.Count > 0;
                item.LoadState = item.Children.Count > 0
                    ? FileExplorerLoadState.Loaded
                    : FileExplorerLoadState.Empty;
            });
        }
        catch (Exception ex)
        {
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!IsCurrent())
                {
                    return;
                }

                item.Children.Clear();
                item.Children.Add(FileExplorerItemViewModel.CreatePlaceholder(FileExplorerItemViewModel.LoadFailedLabel));
                item.ChildrenLoaded = false;
                item.LoadState = FileExplorerLoadState.Error;
                item.LoadErrorText = ex.Message;
            });
        }

        bool IsCurrent() => !_isDisposing && treeRevision == _workspaceTreeRevision && loadRevision == item.ChildrenLoadRevision;
    }

    private ExplorerFileOpen? _pendingExplorerFileOpen;

    public Task ActivateFileExplorerItemAsync(FileExplorerItemViewModel item) =>
        _uiDispatcher.CheckAccess()
            ? ActivateExplorerItemOnUiThread(item)
            : _uiDispatcher.InvokeAsync(() => ActivateExplorerItemOnUiThread(item));

    internal Task PreviewFileExplorerItemAsync(FileExplorerItemViewModel item) =>
        _uiDispatcher.CheckAccess()
            ? ActivateExplorerItemOnUiThread(item, preview: true)
            : _uiDispatcher.InvokeAsync(() => ActivateExplorerItemOnUiThread(item, preview: true));

    private Task ActivateExplorerItemOnUiThread(FileExplorerItemViewModel item, bool preview = false)
    {
        if (item.IsPlaceholder || IsExplorerFiltered && CaptureExplorerRow(item) is null)
        {
            return Task.CompletedTask;
        }

        if (item.IsDirectory)
        {
            if (!preview && item.HasChildren)
            {
                // The IsExpanded subscription owns lazy loading for every disclosure gesture.
                item.IsExpanded = !item.IsExpanded;
            }

            return Task.CompletedTask;
        }

        if (_activeExplorerRelocation?.Contains(item.FullPath) == true || _activeExplorerTrash?.Contains(item.FullPath) == true ||
            preview && _documentFileOperationInProgress || CaptureExplorerRow(item) is not { } row)
        {
            return Task.CompletedTask;
        }

        // Selection alone is not an open. Only reuse an explicit open of the same live row.
        if (_pendingExplorerFileOpen is { } pending && ReferenceEquals(pending.Item, item) &&
            (preview || !pending.IsPreview) && pending.CanPublish())
        {
            return pending.Completion;
        }

        var origin = SelectedDocument;
        var textRevision = origin?.TextRevision;
        var selection = _fileExplorerSelectionRevision;
        var intent = Interlocked.Read(ref _sourceRunIntent);
        var request = new ExplorerFileOpen(item, preview, () => row.IsCurrent() &&
            (!preview || !_documentFileOperationInProgress && _fileExplorerSelectionRevision == selection &&
                Interlocked.Read(ref _sourceRunIntent) == intent && origin?.TextRevision == textRevision));
        CancelExplorerBatchOpen();
        _pendingExplorerFileOpen = request;
        return request.Completion = OpenExplorerFileAsync(request);
    }

    private async Task OpenExplorerFileAsync(ExplorerFileOpen request)
    {
        var item = request.Item;
        try
        {
            await OpenDocumentFromPathAsync(item.FullPath, CancellationToken.None, IsCurrent, preview: request.IsPreview).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (IsCurrent())
                {
                    StatusText = $"Could not {(request.IsPreview ? "preview" : "open")} {item.Name}: {ex.Message}";
                }
            });
        }
        finally
        {
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (ReferenceEquals(_pendingExplorerFileOpen, request))
                {
                    _pendingExplorerFileOpen = null;
                }
            });
        }

        bool IsCurrent() => ReferenceEquals(_pendingExplorerFileOpen, request) && request.CanPublish();
    }

    private sealed record ExplorerFileOpen(FileExplorerItemViewModel Item, bool IsPreview, Func<bool> CanPublish)
    {
        public Task Completion { get; set; } = Task.CompletedTask;
    }

    private void AddSavedFileToExplorer(string filePath)
    {
        var segments = GetWorkspaceFileSegments(WorkspaceFolderPath, filePath);
        if (segments is null)
        {
            return;
        }

        var siblings = FileExplorerItems;
        var currentPath = WorkspaceFolderPath;
        for (var i = 0; i < segments.Length; i++)
        {
            currentPath = Path.Combine(currentPath, segments[i]);
            var isDirectory = i < segments.Length - 1;
            var existing = siblings.FirstOrDefault(item => PathsEqual(item.FullPath, currentPath));
            if (existing is null)
            {
                // A listing already in flight may predate this save.
                RefreshFileExplorerCommand.Cancel();
                var added = CreateFileExplorerItem(new WorkspaceFileEntry(segments[i], currentPath, isDirectory, isDirectory));
                var position = 0;
                while (position < siblings.Count && (siblings[position].IsDirectory != isDirectory
                        ? siblings[position].IsDirectory
                        : StringComparer.OrdinalIgnoreCase.Compare(siblings[position].Name, added.Name) <= 0))
                {
                    position++;
                }
                siblings.Insert(position, added);
                return;
            }

            if (!isDirectory || !existing.IsDirectory ||
                existing.LoadState is not (FileExplorerLoadState.Loaded or FileExplorerLoadState.Empty))
            {
                // Unopened folders still enumerate their real contents on expansion.
                return;
            }

            existing.ChildrenLoaded = true;
            existing.HasChildren = true;
            existing.LoadState = FileExplorerLoadState.Loaded;
            siblings = existing.Children;
        }
    }

    private void RefreshFileExplorerDirtyState()
    {
        foreach (var item in EnumerateFileExplorerItems(FileExplorerItems))
        {
            item.IsDirty = IsDocumentDirty(item.FullPath);
        }
    }

    private bool IsDocumentDirty(string path)
    {
        return Documents.Any(document => document.IsDirty && PathsEqual(document.SourcePath, path));
    }

    private static IEnumerable<FileExplorerItemViewModel> EnumerateFileExplorerItems(IEnumerable<FileExplorerItemViewModel> items)
    {
        foreach (var item in items)
        {
            yield return item;

            if (!item.IsDirectory) continue;
            foreach (var child in EnumerateFileExplorerItems(item.Children))
            {
                yield return child;
            }
        }
    }

    private string GetExecutableSourcePath(DocumentTabViewModel document)
    {
        if (!string.IsNullOrWhiteSpace(document.SourcePath))
        {
            return document.SourcePath;
        }

        if (string.IsNullOrWhiteSpace(document.WorkingCopyPath))
        {
            var debugDirectory = Path.Combine(_artifactRoot, "DebugSessions", Guid.NewGuid().ToString("N"));
            document.WorkingCopyPath = Path.Combine(debugDirectory, Path.ChangeExtension(Path.GetFileName(document.Title), ".ps1"));
        }

        return document.WorkingCopyPath;
    }

    private void QueueCompletionRefresh(RunspaceTabViewModel runspace)
    {
        if (ReferenceEquals(runspace, SelectedRunspace) && !ReferenceEquals(runspace, _commandSignatureCompletionOwner))
        {
            _ = RefreshCommandSuggestionsAsync(runspace, debounce: true);
        }
    }

    internal bool IsCommandCompletionRefreshPending => _commandCompletionRefresh is not null;

    internal void CancelPausedCommandCompletion()
    {
        if (SelectedRunspace is { IsDebuggerStopped: true } runspace)
            InvalidateCommandSuggestions(runspace);
    }

    public Task ForceRefreshCommandSuggestionsAsync(CancellationToken cancellationToken = default)
    {
        return SelectedRunspace is { } runspace
            ? RefreshCommandSuggestionsAsync(runspace, debounce: false, cancellationToken)
            : Task.CompletedTask;
    }

    private async Task RefreshCommandSuggestionsAsync(
        RunspaceTabViewModel runspace,
        bool debounce,
        CancellationToken cancellationToken = default)
    {
        InvalidateCommandSuggestions(runspace);

        var stop = runspace.CurrentDebuggerStop;
        var isStopped = runspace.IsDebuggerStopped;
        var frame = runspace.SelectedCallStackFrame;
        var caller = frame is { Index: > 0 } ? frame.FrameInfo : null;
        if (isStopped)
        {
            // SDK completion can invoke custom completers or dynamic parameters. Never do it on typing at a stop.
            if (debounce || stop is null || runspace.IsWatchResumePending)
            {
                return;
            }

            if (stop.IsAttachedRunspace)
            {
                runspace.StatusText = "Completion is unavailable in an attached runspace.";
                StatusText = runspace.StatusText;
                return;
            }

            if (caller is not null && (!caller.HasVerifiedLocalScope || caller.IsHostInfrastructure || stop.WasOwnedScriptBreakpoint))
            {
                runspace.StatusText = "Completion is unavailable in this caller frame. Select a verified local frame.";
                StatusText = runspace.StatusText;
                return;
            }
        }

        var text = runspace.CommandText;
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var caret = runspace.CommandCaretIndex;
        var cursor = Math.Clamp(caret, 0, text.Length);
        using var refresh = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _commandCompletionRefresh = refresh;
        try
        {
            if (debounce)
            {
                await Task.Delay(150, refresh.Token);
                // The SDK can offer a zero-width ::Member insertion before an existing ::Member.
                if (stop is null && !runspace.IsBusy && cursor > 0 && cursor < text.Length && text[cursor - 1] == ']' &&
                    await Task.Run(() => EditorCompletionTrigger.IsOccupiedStaticMemberSlot(text, cursor), refresh.Token))
                {
                    return;
                }
            }

            if (stop is not null)
            {
                runspace.InvalidateDebuggerCommandContext();
            }
            var completions = stop is null
                ? await runspace.Session.CompleteAsync(text, cursor, refresh.Token)
                : caller is null
                    ? await runspace.Session.CompletePausedDebuggerAsync(stop, text, cursor, refresh.Token)
                    : await runspace.Session.CompletePausedCallerAsync(stop, caller, text, cursor, cancellationToken: refresh.Token);
            if (!CanPublish() || completions.Count == 0)
            {
                return;
            }

            var token = refresh.Token;
            var rows = await Task.Run(() =>
            {
                var projected = new List<CompletionSuggestionViewModel>(completions.Count);
                foreach (var item in completions)
                {
                    token.ThrowIfCancellationRequested();
                    if (!item.IsBlockedAtCaret(cursor))
                    {
                        projected.Add(new CompletionSuggestionViewModel(item));
                    }
                }
                return projected.AsReadOnly();
            }, token);
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (rows.Count == 0 || !CanPublish())
                {
                    return;
                }

                // Let the virtualized list bind one complete ordered snapshot, not individual row additions.
                runspace.CommandSuggestions = rows;
                if (CanPublish() && ReferenceEquals(runspace.CommandSuggestions, rows))
                {
                    runspace.SelectedCommandSuggestion = rows[0];
                }
            });
        }
        catch (OperationCanceledException) when (refresh.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_commandCompletionRefresh, refresh))
            {
                _commandCompletionRefresh = null;
            }
        }

        bool CanPublish() => ReferenceEquals(_commandCompletionRefresh, refresh) && !refresh.IsCancellationRequested &&
            ReferenceEquals(SelectedRunspace, runspace) && ReferenceEquals(runspace.CurrentDebuggerStop, stop) &&
            runspace.IsDebuggerStopped == isStopped && (!isStopped ||
                !runspace.IsWatchResumePending && ReferenceEquals(runspace.SelectedCallStackFrame, frame)) &&
            runspace.CommandText == text && runspace.CommandCaretIndex == caret;
    }

    private void InvalidateCommandSuggestions(RunspaceTabViewModel runspace)
    {
        if (ReferenceEquals(SelectedRunspace, runspace))
        {
            _commandCompletionRefresh?.Cancel();
        }

        ClearCommandSuggestions(runspace);
    }

    private static void ClearCommandSuggestions(RunspaceTabViewModel runspace)
    {
        runspace.SelectedCommandSuggestion = null;
        if (runspace.CommandSuggestions.Count > 0)
        {
            runspace.CommandSuggestions = [];
        }
    }

    private async Task LoadProviderChildrenAsync(RunspaceTabViewModel runspace)
    {
        await LoadProviderChildrenAsync(runspace, runspace.SelectedProvider).ConfigureAwait(false);
    }

    private async Task ReloadSelectedProviderAsync()
    {
        var runspace = SelectedRunspace;
        var provider = runspace?.SelectedProvider;
        if (runspace is null || provider is not { IsContainer: true } || string.IsNullOrWhiteSpace(provider.DisplayPath))
        {
            return;
        }

        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            provider.LoadRequestVersion++;
            provider.ChildrenLoad = null;
            provider.Children.Clear();
            if (provider.IsContainer)
            {
                provider.Children.Add(new ProviderItemViewModel("(loading)", string.Empty, string.Empty, false, null, null, isPlaceholder: true));
            }

            provider.HasLoadedChildren = false;
            provider.LoadErrorText = string.Empty;
            provider.LoadState = ProviderLoadState.NotLoaded;
            runspace.ProviderChildren.Clear();
            runspace.ProviderChildrenStatusText = "Reloading children...";
            runspace.ProviderActionSummaryText = "Refreshing provider contents.";
        });

        await LoadProviderChildrenAsync(runspace, provider).ConfigureAwait(false);
    }

    private Task LoadProviderChildrenAsync(RunspaceTabViewModel runspace, ProviderItemViewModel? provider) =>
        _uiDispatcher.CheckAccess() ? GetProviderChildrenLoad(runspace, provider) :
            _uiDispatcher.InvokeAsync(() => GetProviderChildrenLoad(runspace, provider));

    private Task GetProviderChildrenLoad(RunspaceTabViewModel runspace, ProviderItemViewModel? provider)
    {
        if (_isDisposing || runspace.IsRetired || provider is not { IsContainer: true } || string.IsNullOrWhiteSpace(provider.DisplayPath))
        {
            return Task.CompletedTask;
        }

        if (provider.ChildrenLoad is { IsCompleted: false } pending) return pending;
        return provider.ChildrenLoad = LoadProviderChildrenCoreAsync(runspace, provider);
    }

    private async Task LoadProviderChildrenCoreAsync(RunspaceTabViewModel runspace, ProviderItemViewModel provider)
    {
        if (provider.HasLoadedChildren && provider.LoadState is not ProviderLoadState.Error)
        {
            if (ReferenceEquals(runspace.SelectedProvider, provider))
            {
                SyncProviderChildrenForSelection(runspace, provider);
                provider.LoadErrorText = string.Empty;
                runspace.ProviderChildrenStatusText = provider.LoadStateText;
                runspace.ProviderSummaryText = BuildProviderSummary(provider);
                runspace.ProviderSelectionDetailText = BuildProviderSelectionDetail(provider);
                runspace.ProviderActionSummaryText = provider.CanOpenInEditor
                    ? "Open In Editor is available for this file-backed item."
                    : provider.IsContainer
                        ? "Use Reload to refresh this container."
                        : "This provider item is not file-backed.";
                runspace.DetailsText = $"{provider.DisplayPath} contains {provider.Children.Count(static child => !child.IsPlaceholder)} items.";
            }
            return;
        }

        var requestVersion = ++provider.LoadRequestVersion;
        provider.LoadErrorText = string.Empty;
        provider.LoadState = ProviderLoadState.Loading;
        if (ReferenceEquals(runspace.SelectedProvider, provider))
        {
            runspace.ProviderChildrenStatusText = provider.LoadStateText;
            runspace.ProviderSummaryText = BuildProviderSummary(provider);
            runspace.ProviderSelectionDetailText = BuildProviderSelectionDetail(provider);
            runspace.ProviderActionSummaryText = "Loading provider children...";
            runspace.ProviderChildren.Clear();
        }

        try
        {
            var children = await runspace.Session.GetChildrenAsync(provider.LocationPath ?? provider.DisplayPath).ConfigureAwait(false);

            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_isDisposing || runspace.IsRetired || provider.LoadRequestVersion != requestVersion)
                {
                    return;
                }

                provider.Children.Clear();

                foreach (var child in children)
                {
                    var childViewModel = CreateProviderItemViewModel(runspace, child, provider);
                    provider.Children.Add(childViewModel);
                }

                provider.HasLoadedChildren = true;
                provider.LoadState = provider.Children.Count(static child => !child.IsPlaceholder) == 0
                    ? ProviderLoadState.Empty
                    : ProviderLoadState.Loaded;
                if (!ReferenceEquals(runspace.SelectedProvider, provider))
                {
                    return;
                }
                SyncProviderChildrenForSelection(runspace, provider);
                runspace.ProviderChildrenStatusText = provider.LoadStateText;
                runspace.DetailsText = $"{provider.DisplayPath} contains {provider.Children.Count(static child => !child.IsPlaceholder)} items.";
                runspace.ProviderSummaryText = BuildProviderSummary(provider);
                runspace.ProviderSelectionDetailText = BuildProviderSelectionDetail(provider);
                runspace.ProviderActionSummaryText = provider.CanOpenInEditor
                    ? "Open In Editor is available for this file-backed item."
                    : provider.IsContainer
                        ? "Use Reload to refresh this container."
                        : "This provider item is not file-backed.";
            });
        }
        catch (Exception exception)
        {
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_isDisposing || runspace.IsRetired || provider.LoadRequestVersion != requestVersion)
                {
                    return;
                }

                provider.Children.Clear();
                provider.HasLoadedChildren = false;
                provider.LoadErrorText = exception.Message;
                provider.LoadState = ProviderLoadState.Error;
                if (!ReferenceEquals(runspace.SelectedProvider, provider))
                {
                    return;
                }
                SyncProviderChildrenForSelection(runspace, provider);
                runspace.ProviderChildrenStatusText = provider.LoadStateText;
                runspace.DetailsText = provider.DisplayPath;
                runspace.ProviderSummaryText = BuildProviderSummary(provider);
                runspace.ProviderSelectionDetailText = BuildProviderSelectionDetail(provider);
                runspace.ProviderActionSummaryText = "Reload can retry the failed provider query.";
                runspace.ProviderDescriptionText = provider.LoadStateText;
            });
        }
    }

    private static void SyncProviderChildrenForSelection(RunspaceTabViewModel runspace, ProviderItemViewModel provider)
    {
        if (!ReferenceEquals(runspace.SelectedProvider, provider))
        {
            return;
        }

        runspace.ProviderChildren.Clear();
        foreach (var child in provider.Children.Where(static child => !child.IsPlaceholder))
        {
            runspace.ProviderChildren.Add(child);
        }
    }

    private void UpdateProviderInspector(RunspaceTabViewModel runspace)
    {
        if (runspace.IsDebuggerStopped || runspace.SelectedProvider is null)
        {
            UpdateProviderProperties(runspace, ProviderActionTarget(runspace));
            return;
        }

        runspace.ProviderRootText = runspace.SelectedProvider.Root;
        runspace.ProviderDescriptionText = string.IsNullOrWhiteSpace(runspace.SelectedProvider.Description)
            ? "No provider description available."
            : runspace.SelectedProvider.Description;
        runspace.ProviderChildrenStatusText = runspace.SelectedProvider.LoadStateText;
        runspace.ProviderSummaryText = BuildProviderSummary(runspace.SelectedProvider);
        runspace.ProviderSelectionDetailText = BuildProviderSelectionDetail(runspace.SelectedProvider);
        runspace.ProviderActionSummaryText = runspace.SelectedProvider.CanOpenInEditor
            ? "Open In Editor is available for this file-backed item."
            : runspace.SelectedProvider.IsContainer
                ? "Use Reload to refresh this container."
                : "This provider item is not file-backed.";
        UpdateProviderInspectionTarget(runspace);
    }

    private static ProviderItemViewModel? ProviderActionTarget(RunspaceTabViewModel runspace) =>
        runspace.SelectedProviderChild is { } child && runspace.HasVisibleProviderChild(child) ? child : runspace.SelectedProvider;

    private void UpdateProviderInspectionTarget(RunspaceTabViewModel runspace)
    {
        var target = ProviderActionTarget(runspace);
        UpdateProviderProperties(runspace, target);
        if (!runspace.IsDebuggerStopped && target is not null)
        {
            runspace.ProviderActionSummaryText = target.CanOpenInEditor
                ? "Open the selected file in the editor."
                : target.IsContainer ? "Activate a folder to browse it. Reload refreshes the current folder." : "This provider item is not file-backed.";
            EnsureInspectorTarget(runspace, target.RawValue ?? target, "Provider", target.DisplayPath, select: true);
        }
    }

    internal async Task ActivateProviderChildAsync(ProviderItemViewModel child)
    {
        if (SelectedRunspace is not { } runspace || !runspace.HasVisibleProviderChild(child))
        {
            return;
        }

        if (child.IsContainer)
        {
            runspace.SelectedProvider = child;
        }
        else if (child.CanOpenInEditor)
        {
            runspace.SelectedProviderChild = child;
            await OpenSelectedProviderItemAsync();
        }
    }

    private static string BuildProviderSummary(ProviderItemViewModel provider)
    {
        return provider.LoadState switch
        {
            ProviderLoadState.Loading => $"{provider.ProviderName} {provider.ItemKind.ToLowerInvariant()} at {provider.DisplayPath} (loading children)",
            ProviderLoadState.Empty => $"{provider.ProviderName} {provider.ItemKind.ToLowerInvariant()} at {provider.DisplayPath} (no children)",
            ProviderLoadState.Error => $"{provider.ProviderName} {provider.ItemKind.ToLowerInvariant()} at {provider.DisplayPath} (load failed)",
            _ => $"{provider.ProviderName} {provider.ItemKind.ToLowerInvariant()} at {provider.DisplayPath} ({provider.Children.Count(static child => !child.IsPlaceholder)} loaded children)"
        };
    }

    private static string BuildProviderSelectionDetail(ProviderItemViewModel provider)
    {
        if (string.IsNullOrWhiteSpace(provider.DisplayPath))
        {
            return $"{provider.ProviderName} {provider.ItemKind.ToLowerInvariant()}";
        }

        return $"{provider.ProviderName} {provider.ItemKind.ToLowerInvariant()} at {provider.DisplayPath}";
    }

    private void UpdateResultPresentationSummary(RunspaceTabViewModel runspace)
    {
        var totalCount = runspace.ResultRows.Count;
        var visibleCount = runspace.VisibleResultRows.Count;
        var groupCount = runspace.ResultGroups.Count;
        var groupLabel = runspace.SelectedResultGroup?.Name;
        var groupedSelection = runspace.GroupedResultsTreeSource?.RowSelection;
        var selectedOutputs = runspace.ShowGroupedResults && groupedSelection is { Count: > 1 }
            ? groupedSelection.SelectedItems.Count(static item => item?.Row is not null) : 0;
        var showingGroupDetail = selectedOutputs < 2 && runspace.ShowGroupedResults && runspace.GroupedFilter is null &&
            !string.IsNullOrWhiteSpace(groupLabel) && runspace.SelectedResultRow is null;
        runspace.ResultSummaryLineLimit = showingGroupDetail ? 2 : 1;

        if (runspace.IsHierarchicalResultsMode)
        {
            runspace.ResultSummaryText = $"{totalCount} output row{(totalCount == 1 ? string.Empty : "s")}. Hierarchical.";
        }
        else if (selectedOutputs > 1)
        {
            runspace.ResultSummaryText = $"{selectedOutputs:N0} outputs selected. {visibleCount:N0} matching rows.";
        }
        else if (runspace.GroupedFilter is not null)
        {
            runspace.ResultSummaryText = runspace.KeepGroupedResultFilter
                ? $"{visibleCount:N0} of {totalCount:N0} rows. Filter kept."
                : $"{visibleCount} of {totalCount} rows visible. Filtered.";
        }
        else if (runspace.SelectedResultGrouping == RunspaceTabViewModel.NoResultGrouping)
        {
            runspace.ResultSummaryText = $"{visibleCount} row{(visibleCount == 1 ? string.Empty : "s")} visible. Ungrouped.";
        }
        else
        {
            var groupingLabel = $"Grouped by {string.Join(", then ", runspace.ActiveResultGroupKeys.Select(key => ResultTableColumn.Label(key, compact: true)))}";
            var selectedGroupCount = runspace.SelectedResultGroup?.Count ?? 0;
            runspace.ResultSummaryText = showingGroupDetail
                ? $"Selected group: {selectedGroupCount} of {totalCount} row{(totalCount == 1 ? string.Empty : "s")}. '{groupLabel}'."
                : $"{totalCount} row{(totalCount == 1 ? string.Empty : "s")} across {groupCount} group{(groupCount == 1 ? string.Empty : "s")}. {groupingLabel}.";
        }

        if (runspace.ShowGroupedResults && runspace.CachedResultProjection is { } table &&
            runspace.EffectiveGroupOrder(table.Columns) is { } groupOrder)
        {
            runspace.ResultSummaryText += $" Groups: {groupOrder.Description}.";
        }

        if (runspace.SelectedResultExplorerMode == ResultExplorerMode.Hierarchical)
        {
            if (runspace.SelectedHierarchicalResultNode is { IsContinuation: true })
            {
                runspace.SelectedResultSummaryText = "Press Enter or choose Load more to extend this branch.";
                return;
            }
            if (runspace.SelectedHierarchicalResultNode?.RawValue is null)
            {
                runspace.SelectedResultSummaryText = totalCount == 0
                    ? "No result rows are currently visible."
                    : "Select a hierarchical node to inspect it.";
                return;
            }

            runspace.SelectedResultSummaryText =
                $"Selected {runspace.SelectedHierarchicalResultNode.Name} ({runspace.SelectedHierarchicalResultNode.TypeName}).";
            return;
        }

        if (runspace.SelectedResultRow?.Source is null)
        {
            runspace.SelectedResultSummaryText = totalCount == 0
                ? "No result rows are currently visible."
                : string.IsNullOrWhiteSpace(groupLabel)
                    ? "Select a result row or group to inspect it."
                    : $"Group '{groupLabel}' is selected. Expand it or select a row to inspect it.";
            return;
        }

        runspace.SelectedResultSummaryText =
            $"Selected {_objectDisplayTextService.DescribePassiveIdentity(runspace.SelectedResultRow.Source)} ({DescribeObjectType(runspace.SelectedResultRow.Source)}).";
    }

    private void ApplyChartProjection(RunspaceTabViewModel runspace, ChartProjection projection)
    {
        runspace.CurrentChartProjection = projection;
        runspace.SelectedChartDataRow = null;
        runspace.ChartDataHistory = runspace.ResultHistory;

        runspace.ChartDataRows = projection.Series.SelectMany(series => series.Points.Select(point =>
            new ChartDataRow(series.Name, point.Label, point.X, point.Y, point.OutputIndex, point.Size))).ToArray();

        runspace.ChartTitle = projection.Title;
        runspace.ChartMaximum = projection.Series.Count == 0
            ? 1
            : Math.Max(1, projection.Maximum);
        runspace.ChartPointCount = runspace.ChartDataRows.Count;
        runspace.ChartTotal = projection.Total;
        runspace.ChartAverage = projection.Average;
        runspace.ChartMinimum = projection.Minimum;
        runspace.ChartSummaryText = projection.Series.Count == 0
            ? RunspaceTabViewModel.ChartEmptySummary
            : $"Projected {projection.Series.Count} series across {runspace.ChartPointCount} points. Max {projection.Maximum:0.###}, Avg {projection.Average:0.###}.";
        if (projection.BubbleColumns is { } roles)
        {
            runspace.ChartSummaryText = $"{runspace.ChartPointCount} points. X: {roles.X}, Y: {roles.Y}, size: {roles.Size}.";
            if (projection.OmittedBubbleRows > 0)
                runspace.ChartSummaryText += $" {projection.OmittedBubbleRows} with missing coordinates or invalid size omitted.";
        }
        runspace.ChartExportStatus = projection.Series.Count == 0
            ? "Chart export is available when there is data."
            : "Click a point or select a Data row to inspect its source.";

        runspace.UpdateChartTypeOptions(projection.SupportedKinds.Select(static kind => kind.ToString()).ToArray());
        RefreshChartVisuals(runspace);
        if (ReferenceEquals(runspace, SelectedRunspace))
        {
            ExportChartCommand.NotifyCanExecuteChanged();
            ExportChartImageCommand.NotifyCanExecuteChanged();
        }
    }

    private async Task ExportChartAsync()
    {
        var runspace = SelectedRunspace;
        if (runspace is null || runspace.CurrentChartProjection is null || !runspace.CurrentChartProjection.HasData)
        {
            return;
        }

        var exportDirectory = Path.Combine(_artifactRoot, "Exports");
        var filePath = Path.Combine(exportDirectory, $"chart-{runspace.Name}-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}.csv");
        var builder = new StringBuilder();
        var includeSize = runspace.CurrentChartProjection.BubbleColumns is not null;
        builder.AppendLine(includeSize ? "Series,Label,X,Y,DisplayValue,Size,Output" : "Series,Label,X,Y,DisplayValue");

        foreach (var series in runspace.CurrentChartProjection.Series)
        {
            foreach (var point in series.Points)
            {
                builder
                    .Append(EscapeCsv(series.Name)).Append(',')
                    .Append(EscapeCsv(point.Label)).Append(',')
                    .Append(point.X.ToString("R", System.Globalization.CultureInfo.InvariantCulture)).Append(',')
                    .Append(point.Y.ToString("R", System.Globalization.CultureInfo.InvariantCulture)).Append(',')
                    .Append(EscapeCsv(point.DisplayValue));
                if (includeSize)
                    builder.Append(',').Append(point.Size?.ToString("R", System.Globalization.CultureInfo.InvariantCulture))
                        .Append(',').Append(point.OutputIndex + 1);
                builder.AppendLine();
            }
        }

        try
        {
            Directory.CreateDirectory(exportDirectory);
            await File.WriteAllTextAsync(filePath, builder.ToString()).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            await ReportArtifactStatusAsync(runspace, $"Cannot write the chart export: {error.Message}", isChartExport: true)
                .ConfigureAwait(false);
            return;
        }

        await ReportArtifactStatusAsync(runspace, $"Exported chart data to {filePath}", isChartExport: true).ConfigureAwait(false);
    }

    private async Task ReportArtifactStatusAsync(RunspaceTabViewModel runspace, string message, bool isChartExport = false)
    {
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (isChartExport)
            {
                runspace.ChartExportStatus = message;
            }

            runspace.StatusText = message;
            if (ReferenceEquals(runspace, SelectedRunspace))
            {
                StatusText = message;
            }
        });
    }

    private static void RefreshChartVisuals(RunspaceTabViewModel runspace)
    {
        var projection = runspace.CurrentChartProjection;
        var visuals = projection is null
            ? new ChartVisuals(ChartKind.Column, [], [], [])
            : ChartVisualFactory.Build(projection, ChartVisualFactory.SelectKind(projection, runspace.SelectedChartType));

        runspace.ChartSeries = visuals.Series;
        runspace.ChartPieSeries = visuals.IsPie ? visuals.Series : [];
        runspace.ChartHorizontalSeries = visuals.IsHorizontal ? visuals.Series : [];
        runspace.ChartCartesianSeries = visuals.IsPie || visuals.IsHorizontal ? [] : visuals.Series;
        // LiveCharts axes carry the bounds measured by their own chart instance.
        runspace.ChartHorizontalXAxes = visuals.IsHorizontal ? visuals.XAxes : [];
        runspace.ChartHorizontalYAxes = visuals.IsHorizontal ? visuals.YAxes : [];
        runspace.ChartXAxes = visuals.IsHorizontal ? [] : visuals.XAxes;
        runspace.ChartYAxes = visuals.IsHorizontal ? [] : visuals.YAxes;
    }

    private HierarchicalTreeDataGridSource<ResultTreeNodeViewModel> CreateResultsTreeSource(
        IEnumerable<string> columns,
        IEnumerable<ResultTreeNodeViewModel> nodes)
    {
        var nodeList = nodes as ResultTreeNodeViewModel[] ?? nodes.ToArray();
        var columnNames = columns.ToArray();
        var firstColumn = columnNames.FirstOrDefault() ?? "Result";
        var source = new HierarchicalTreeDataGridSource<ResultTreeNodeViewModel>(nodeList);
        source.Columns.Add(
            new HierarchicalExpanderColumn<ResultTreeNodeViewModel>(
                new TextColumn<ResultTreeNodeViewModel, string>(
                    ResultTableColumn.Label(firstColumn),
                    node => node.GetCell(firstColumn, firstColumn),
                    width: RunspaceTabViewModel.DefaultResultColumnWidth(hierarchical: false, 0),
                    options: new TextColumnOptions<ResultTreeNodeViewModel>
                    {
                        IsTextSearchEnabled = true,
                        MinWidth = new GridLength(RunspaceTabViewModel.MinimumResultColumnWidth(hierarchical: false, 0))
                    }) { Tag = firstColumn },
                node => node.Children));

        foreach (var column in columnNames.Skip(1))
        {
            source.Columns.Add(
                new TextColumn<ResultTreeNodeViewModel, string>(
                    ResultTableColumn.Label(column),
                    node => node.GetCell(column, firstColumn),
                    width: RunspaceTabViewModel.DefaultResultColumnWidth(hierarchical: false, 1),
                    options: new TextColumnOptions<ResultTreeNodeViewModel>
                    {
                        IsTextSearchEnabled = true,
                        MinWidth = new GridLength(RunspaceTabViewModel.MinimumResultColumnWidth(hierarchical: false, 1))
                    }) { Tag = column });
        }

        return source;
    }

    private static HierarchicalTreeDataGridSource<HierarchicalResultNodeViewModel> CreateHierarchicalResultsTreeSource(
        IEnumerable<HierarchicalResultNodeViewModel> nodes)
    {
        var source = new HierarchicalTreeDataGridSource<HierarchicalResultNodeViewModel>(nodes);
        source.Columns.Add(
            new HierarchicalExpanderColumn<HierarchicalResultNodeViewModel>(
                new TemplateColumn<HierarchicalResultNodeViewModel>(
                    "Index",
                    "ResultsHierarchyIndexCell",
                    width: RunspaceTabViewModel.DefaultResultColumnWidth(hierarchical: true, 0),
                    options: new TemplateColumnOptions<HierarchicalResultNodeViewModel>
                    {
                        IsTextSearchEnabled = true,
                        TextSearchValueSelector = node => node.Name,
                        MinWidth = new GridLength(RunspaceTabViewModel.MinimumResultColumnWidth(hierarchical: true, 0))
                    }),
                node => node.Children,
                node => node.HasChildren));
        source.Columns.Add(
            new TemplateColumn<HierarchicalResultNodeViewModel>(
                "Class",
                "ResultsHierarchyClassCell",
                width: RunspaceTabViewModel.DefaultResultColumnWidth(hierarchical: true, 1),
                options: new TemplateColumnOptions<HierarchicalResultNodeViewModel>
                {
                    IsTextSearchEnabled = true,
                    TextSearchValueSelector = node => node.MiddleText,
                    MinWidth = new GridLength(RunspaceTabViewModel.MinimumResultColumnWidth(hierarchical: true, 1))
                }));
        source.Columns.Add(
            new TemplateColumn<HierarchicalResultNodeViewModel>(
                "Contents",
                "ResultsHierarchyContentsCell",
                width: RunspaceTabViewModel.DefaultResultColumnWidth(hierarchical: true, 2),
                options: new TemplateColumnOptions<HierarchicalResultNodeViewModel>
                {
                    IsTextSearchEnabled = true,
                    TextSearchValueSelector = node => node.UsesKeyValueLayout ? null : node.Contents,
                    MinWidth = new GridLength(RunspaceTabViewModel.MinimumResultColumnWidth(hierarchical: true, 2))
                }));
        return source;
    }

    private HierarchicalTreeDataGridSource<ProviderItemViewModel> CreateProviderTreeSource(
        IEnumerable<ProviderItemViewModel> items)
    {
        var source = new HierarchicalTreeDataGridSource<ProviderItemViewModel>(items);
        source.Columns.Add(
            new HierarchicalExpanderColumn<ProviderItemViewModel>(
                new TextColumn<ProviderItemViewModel, string>(
                    "Name",
                    item => item.Name,
                    width: new GridLength(1.4, GridUnitType.Star),
                    options: new TextColumnOptions<ProviderItemViewModel>
                    {
                        IsTextSearchEnabled = true,
                        MinWidth = new GridLength(140)
                    }),
                item => item.Children,
                item => item.HasChildren,
                item => item.IsExpanded));
        source.Columns.Add(
            new TextColumn<ProviderItemViewModel, string>(
                "Provider",
                item => item.ProviderName,
                width: new GridLength(0.95, GridUnitType.Star),
                options: new TextColumnOptions<ProviderItemViewModel>
                {
                    MinWidth = new GridLength(92)
                }));
        source.Columns.Add(
            new TextColumn<ProviderItemViewModel, string>(
                "Kind",
                item => item.ItemKind,
                width: new GridLength(0.8, GridUnitType.Star),
                options: new TextColumnOptions<ProviderItemViewModel>
                {
                    MinWidth = new GridLength(82)
                }));
        source.Columns.Add(
            new TextColumn<ProviderItemViewModel, string>(
                "Path",
                item => item.DisplayPath,
                width: new GridLength(1.7, GridUnitType.Star),
                options: new TextColumnOptions<ProviderItemViewModel>
                {
                    MinWidth = new GridLength(180)
                }));
        return source;
    }

    private static string EscapeCsv(string text)
    {
        if (!text.Contains(',', StringComparison.Ordinal) &&
            !text.Contains('"', StringComparison.Ordinal) &&
            !text.Contains('\n'))
        {
            return text;
        }

        return "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    private async Task OpenSelectedProviderItemAsync()
    {
        var runspace = SelectedRunspace;
        var provider = runspace is null ? null : ProviderActionTarget(runspace);
        if (provider?.CanOpenInEditor != true)
        {
            return;
        }

        await OpenDocumentFromPathAsync(provider.DisplayPath).ConfigureAwait(false);
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (Documents.Any(document => PathsEqual(document.SourcePath, provider.DisplayPath)))
            {
                runspace!.StatusText = $"Opened provider item {provider.Name} in the editor.";
                StatusText = runspace.StatusText;
            }
        });
    }

    private void BeginTranscriptCommandBlock(RunspaceTabViewModel runspace, string commandText, long? consoleExecutionId = null)
    {
        var normalizedCommandText = commandText.TrimEnd();
        var promptText = string.IsNullOrWhiteSpace(runspace.CurrentPromptText)
            ? "PS> "
            : runspace.CurrentPromptText;

        var block = new ConsoleTranscriptBlockViewModel(promptText, normalizedCommandText) { ConsoleExecutionId = consoleExecutionId };
        runspace.TranscriptBlocks.Add(block);
        if (!runspace.IsConsoleScrollPaused) runspace.SelectTranscriptBlock(block);
        _activeTranscriptBlocks[runspace] = block;
    }

    private void AppendTranscriptEntry(RunspaceTabViewModel runspace, OutputEntryViewModel entry)
    {
        var block = GetActiveTranscriptBlock(runspace);
        block.Entries.Add(entry);
    }

    private void AppendPromptBlock(RunspaceTabViewModel runspace, string promptText)
    {
        if (_activeTranscriptBlocks.TryGetValue(runspace, out var block) &&
            block.HasCommandText &&
            string.IsNullOrWhiteSpace(block.CompletionPromptText))
        {
            block.CompletionPromptText = promptText;
            _activeTranscriptBlocks.Remove(runspace);
            return;
        }

        var promptBlock = new ConsoleTranscriptBlockViewModel(promptText, string.Empty)
        {
            IsExpanded = false
        };
        runspace.TranscriptBlocks.Add(promptBlock);
        if (!runspace.IsConsoleScrollPaused) runspace.SelectTranscriptBlock(promptBlock);
    }

    private ConsoleTranscriptBlockViewModel GetActiveTranscriptBlock(RunspaceTabViewModel runspace)
    {
        if (_activeTranscriptBlocks.TryGetValue(runspace, out var block))
        {
            return block;
        }

        block = new ConsoleTranscriptBlockViewModel(runspace.CurrentPromptText, string.Empty);
        runspace.TranscriptBlocks.Add(block);
        if (!runspace.IsConsoleScrollPaused) runspace.SelectTranscriptBlock(block);
        _activeTranscriptBlocks[runspace] = block;
        return block;
    }

    private void EnsureResultPresentationOptions(RunspaceTabViewModel runspace, ResultTableProjection projection)
    {
        _resultPresentationSync.Add(runspace);
        try
        {
            runspace.UpdateResultGroupingOptions(projection.Columns);
            runspace.UpdateResultSortColumns(projection.Columns);
        }
        finally
        {
            _resultPresentationSync.Remove(runspace);
        }
    }

    private static void ReplaceCollection(ObservableCollection<string> target, IEnumerable<string> values)
    {
        var desired = values.Distinct(StringComparer.Ordinal).ToArray();
        if (target.SequenceEqual(desired, StringComparer.Ordinal))
        {
            return;
        }

        target.Clear();
        foreach (var value in desired)
        {
            target.Add(value);
        }
    }

}
