using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Management.Automation;
using System.Text;
using System.Threading.Channels;
using System.Xml;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.Measure;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using SkiaSharp;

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
    private readonly IFunctionHelpScaffoldService _functionHelpScaffoldService;
    private readonly IHtmlPresentationService _htmlPresentationService;
    private readonly IObjectDisplayTextService _objectDisplayTextService;
    private readonly IOnlineHelpEnrichmentService _onlineHelpEnrichmentService;
    private readonly Dictionary<RunspaceTabViewModel, ConsoleTranscriptBlockViewModel> _activeTranscriptBlocks = [];
    private readonly HashSet<RunspaceTabViewModel> _resultPresentationSync = [];
    private readonly IResultTableProjectionService _resultTableProjectionService;
    private readonly IRegionExecutionService _regionExecutionService;
    private readonly IPowerShellSessionManager _sessionManager;
    private readonly ISnippetCatalog _snippetCatalog;
    private readonly IWorkspaceFileService _workspaceFileService;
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
        IRegionExecutionService regionExecutionService,
        IParagraphExecutionService paragraphExecutionService,
        ISnippetCatalog snippetCatalog,
        IWorkspaceFileService workspaceFileService,
        IWorkspaceFileDiscovery workspaceFileDiscovery,
        IWorkspaceTextSearch workspaceTextSearch,
        WorkspaceSymbolIndex workspaceSymbolIndex,
        WorkspaceDiagnosticsService workspaceDiagnostics,
        IWorkspaceSessionStore workspaceSessionStore,
        IXmlPresentationService xmlPresentationService,
        IBreakpointWorkspaceStore breakpointWorkspaceStore,
        IEditorAliasPreferenceStore editorAliasPreferenceStore,
        IUserSnippetStore userSnippetStore,
        IRunspaceProfileStore runspaceProfileStore,
        IScriptLaunchProfileStore scriptLaunchProfileStore,
        IScriptParseService scriptParseService,
        IFunctionHelpScaffoldService functionHelpScaffoldService,
        IOwnedScriptDebugLauncher ownedScriptDebugLauncher,
        string artifactRoot,
        bool persistBreakpoints = false,
        WorkspaceSessionPersistence workspaceSessionPersistence = WorkspaceSessionPersistence.Disabled)
    {
        _sessionManager = sessionManager;
        _chartProjectionService = chartProjectionService;
        _commandTextEditService = commandTextEditService;
        _htmlPresentationService = htmlPresentationService;
        _onlineHelpEnrichmentService = onlineHelpEnrichmentService;
        _objectDisplayTextService = objectDisplayTextService;
        _resultTableProjectionService = resultTableProjectionService;
        _resultsSnapshotStore = resultsSnapshotStore;
        _regionExecutionService = regionExecutionService;
        _paragraphExecutionService = paragraphExecutionService;
        _snippetCatalog = snippetCatalog;
        _userSnippetStore = userSnippetStore;
        _runspaceProfileStore = runspaceProfileStore;
        _scriptLaunchProfileStore = scriptLaunchProfileStore;
        _workspaceFileService = workspaceFileService;
        _workspaceFileDiscovery = workspaceFileDiscovery;
        _workspaceTextSearch = workspaceTextSearch;
        _workspaceSymbolIndex = workspaceSymbolIndex;
        _workspaceSessionStore = workspaceSessionStore;
        WorkspaceSessionEnabled = workspaceSessionPersistence == WorkspaceSessionPersistence.Enabled;
        ToggleWorkspaceCrashRecoveryCommand = new AsyncRelayCommand(ToggleCrashRecoveryAsync, CanToggleCrashRecovery);
        _xmlPresentationService = xmlPresentationService;
        _artifactRoot = artifactRoot;
        _breakpointWorkspaceStore = breakpointWorkspaceStore;
        _editorAliasPreferenceStore = editorAliasPreferenceStore;
        _ownedScriptDebugLauncher = ownedScriptDebugLauncher;
        _persistBreakpoints = persistBreakpoints;

        RunCommandCommand = new AsyncRelayCommand(RunCommandAsync, () => SelectedRunspace is { IsPausedWatchActive: false } tab &&
            (!tab.IsStartingProfile || tab.IsDebuggerStopped));
        RunDocumentCommand = new AsyncRelayCommand(RunDocumentAsync, CanRunAgainstDocument);
        RunParagraphCommand = new AsyncRelayCommand(RunParagraphAsync, CanRunAgainstDocument);
        RunSingleLineCommand = new AsyncRelayCommand(RunSingleLineAsync, CanRunAgainstDocument);
        NewDocumentCommand = new RelayCommand(CreateNewDocument);
        NavigateSourceBackCommand = new RelayCommand(() => NavigateSourceHistory(forward: false), () => _canNavigateSourceBack);
        NavigateSourceForwardCommand = new RelayCommand(() => NavigateSourceHistory(forward: true), () => _canNavigateSourceForward);
        Documents.CollectionChanged += OnSourceNavigationDocumentsChanged;
        CloseSelectedDocumentCommand = new AsyncRelayCommand(() => CloseDocumentAsync(SelectedDocument), CanCloseSelectedDocument);
        CloseDocumentCommand = new AsyncRelayCommand<DocumentTabViewModel?>(CloseDocumentAsync);
        CloseOtherDocumentsCommand = new AsyncRelayCommand<DocumentTabViewModel?>(CloseOtherDocumentsAsync);
        RevertSelectedDocumentCommand = new AsyncRelayCommand(() => RevertSelectedDocumentAsync(), CanRevertSelectedDocument);
        DebugDocumentCommand = new AsyncRelayCommand(DebugDocumentAsync, CanRunAgainstDocument);
        StartOrContinueDebugCommand = new AsyncRelayCommand(StartOrContinueDebugAsync, CanStartOrContinueDebug);
        RestartDebugCommand = new AsyncRelayCommand(RestartDebugAsync, CanRestartDebug);
        Documents.CollectionChanged += OnRestartDocumentsChanged;
        _scriptParseService = scriptParseService;
        _workspaceDiagnostics = workspaceDiagnostics;
        _functionHelpScaffoldService = functionHelpScaffoldService;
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
        TogglePropertyPaneCommand = new AsyncRelayCommand(TogglePropertyPaneAsync);
        StopCommand = new AsyncRelayCommand(StopAsync, CanStopOrCancelDebuggerCommand);
        NewRunspaceCommand = new AsyncRelayCommand(NewRunspaceAsync, () => Runspaces.Count > 0 && CanChangeRunspaceList);
        RefreshProvidersCommand = new AsyncRelayCommand(RefreshProvidersAsync, CanExecuteAgainstRunspace);
        LoadHelpCommand = new AsyncRelayCommand(LoadHelpAsync, CanExecuteAgainstRunspace, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        OpenHelpOnlineCommand = new AsyncRelayCommand(OpenHelpOnlineAsync, CanOpenHelpOnline);
        OpenHelpLinkCommand = new AsyncRelayCommand<string?>(OpenHelpLinkAsync);
        OpenHtmlPreviewCommand = new AsyncRelayCommand(OpenHtmlPreviewAsync, CanOpenHtmlPreview);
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
        StepIntoCommand = new AsyncRelayCommand(StepIntoAsync, CanStepInto);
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

    public ObservableCollection<FileExplorerItemViewModel> FileExplorerItems { get; } = [];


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

    public IAsyncRelayCommand OpenHelpOnlineCommand { get; }

    public IAsyncRelayCommand<string?> OpenHelpLinkCommand { get; }

    public IAsyncRelayCommand OpenHtmlPreviewCommand { get; }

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
            var previousDocument = _selectedDocument;
            if (SetProperty(ref _selectedDocument, value))
            {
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
                OnDebuggerDocumentChanged();
                if (_selectedRunspace is not null)
                {
                    RefreshBreakpointDisplay(_selectedRunspace);
                }

                UpdateCommandStates();
                QueueExplorerFollow();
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

    public async Task InitializeAsync()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;

        await LoadEditorPreferencesAsync().ConfigureAwait(false);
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

    internal bool IsProfileWritePending => !_breakpointWorkspaceWrite.IsCompleted || !_editorPreferenceWrite.IsCompleted;

    internal async Task FlushProfileWritesAsync()
    {
        do
        {
            await Task.WhenAll(_breakpointWorkspaceWrite, _editorPreferenceWrite);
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
            await Task.WhenAll(ownedCleanup, _breakpointWorkspaceWrite, _editorPreferenceWrite,
                _workspaceRecoveryWrite, _workspaceRecoveryPreferenceWrite).ConfigureAwait(false);
        }
        finally
        {
            _workspaceSessionLease?.Dispose();
            await _sessionManager.DisposeAsync().ConfigureAwait(false);
        }

        void StopWorkspaceWork()
        {
            ClearExplorerTransfer();
            StopWorkspaceRecovery();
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
            RefreshSourceNavigationState();
            StopDocumentParsing();
            RefreshFileExplorerCommand.Cancel();
            StopExplorerWatches();
            _folderSearchRoot?.Dispose();
            _folderSearchRoot = null;
            foreach (var runspace in Runspaces)
            {
                RetireRunspaceUi(runspace);
            }
        }
    }

    public async Task OpenFolderAsync(string folderPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            return;
        }

        var request = Interlocked.Increment(ref _workspaceOpenRequest);
        IWorkspaceFolderSearchRoot? searchRoot = null;
        try
        {
            folderPath = Path.GetFullPath(folderPath);
            searchRoot = await _workspaceTextSearch.CaptureFolderSearchRootAsync(folderPath, cancellationToken).ConfigureAwait(false);
            var entries = await _workspaceFileService.GetEntriesAsync(folderPath, cancellationToken).ConfigureAwait(false);
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_isDisposing || request != Volatile.Read(ref _workspaceOpenRequest) || cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                _fileExplorerRevealRevision++;
                _workspaceTreeRevision++;
                RefreshFileExplorerCommand.Cancel();
                _folderSearchRoot?.Dispose();
                _folderSearchRoot = searchRoot;
                searchRoot = null;
                ClearExplorerTransfer();
                WorkspaceFolderPath = folderPath;
                ClearWorkspaceReplacementUndo();
                ShowDocumentMap = false;
                IsFileExplorerVisible = true;
                SelectedFileExplorerItem = null;
                FileExplorerItems.Clear();
                foreach (var entry in entries)
                {
                    FileExplorerItems.Add(CreateFileExplorerItem(entry));
                }
                StatusText = $"Opened folder {folderPath}.";
                WorkspaceFolderCommitted?.Invoke();
                SyncExplorerWatches();
                QueueExplorerFollow();
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (request == Volatile.Read(ref _workspaceOpenRequest))
                {
                    StatusText = $"Could not open folder: {error.Message}";
                }
            });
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
        Func<CancellationToken, Task<string?>>? readSource = null, bool recordSourceJump = false, bool preview = false)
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

        var text = readSource is null
            ? await _workspaceFileService.ReadAllTextAsync(filePath, cancellationToken).ConfigureAwait(false)
            : await readSource(cancellationToken).ConfigureAwait(false);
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
            if (text is null || acceptsText?.Invoke(text) == false)
            {
                return false;
            }
            var retiring = preview ? Documents.FirstOrDefault(tab => tab is { IsPreview: true, IsDirty: false }) : null;
            var document = CreateDocumentTab(Path.GetFileName(filePath), text, filePath);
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
            _activeExplorerRelocation?.Contains(filePath) != true;

        bool? TrySelectOpenDocument()
        {
            if (Documents.FirstOrDefault(document => PathsEqual(document.SourcePath, filePath)) is not { } existing)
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

    internal DocumentTabViewModel? CreateHistoryDraft(RunspaceTabViewModel runspace, string text) =>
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
                UpdateInspectorFromTarget(runspace);
            }
            else if (args.PropertyName is nameof(RunspaceTabViewModel.CommandText) or nameof(RunspaceTabViewModel.CommandCaretIndex))
            {
                QueueCompletionRefresh(runspace);
            }
            else if (args.PropertyName == nameof(RunspaceTabViewModel.SelectedProvider))
            {
                runspace.SelectedProviderChild = null;
                runspace.ProviderChildren.Clear();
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
                if (args.PropertyName == nameof(RunspaceTabViewModel.PendingDebuggerCommand))
                {
                    UpdateCommandStates();
                }
            }
            else if (args.PropertyName is nameof(RunspaceTabViewModel.StopActionLabel) or nameof(RunspaceTabViewModel.PendingHostPrompt))
            {
                StopCommand.NotifyCanExecuteChanged();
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
                or nameof(RunspaceTabViewModel.GroupedResultsTreeSource) or nameof(RunspaceTabViewModel.ShowGroupedResults))
            {
                if (ReferenceEquals(SelectedRunspace, runspace))
                {
                    ExportGroupedResultsCommand.NotifyCanExecuteChanged();
                    OnPropertyChanged(nameof(CanOpenGroupedResultChart));
                    SetSelectedProviderLocationCommand.NotifyCanExecuteChanged();
                    if (args.PropertyName == nameof(RunspaceTabViewModel.SelectedWorkspaceTab) &&
                        runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.Chart)
                    {
                        PublishRichOutputPresentation(runspace, forceChart: true);
                    }
                }
            }
            else if (args.PropertyName is nameof(RunspaceTabViewModel.ActiveResultGroupKeys)
                or nameof(RunspaceTabViewModel.ActiveResultSort))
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
            submittedDraft: commandText).ConfigureAwait(false);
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

    private async Task RunSingleLineAsync()
    {
        var runspace = SelectedRunspace;
        var document = SelectedDocument;
        if (runspace is null || document is null)
        {
            return;
        }

        var line = GetCurrentLine(document);
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        document.KeepOpen();
        await RunAgainstRunspaceAsync(
            runspace,
            new ExecutionRequest(
                line,
                ExecutionKind.SingleLine,
                $"Line {document.CaretLine}",
                document.SourcePath,
                AddToHistory: true)).ConfigureAwait(false);
    }

    private Task DebugDocumentAsync() => LaunchDebugDocumentAsync(stepAtEntry: false);

    private async Task LaunchDebugDocumentAsync(bool stepAtEntry, RunToCursorPosition? cursor = null,
        ScriptLaunchOptions? launchOptions = null, bool startInDebugger = true)
    {
        var runspace = SelectedRunspace;
        var document = SelectedDocument;
        if (runspace is null || document is null || runspace.IsBusy)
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
                if (!_isDisposing && Interlocked.Read(ref _sourceRunIntent) == intent && !runspace.IsBusy &&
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
        var runspace = SelectedRunspace;
        var document = SelectedDocument;
        if (runspace is null || document is null || !CanToggleLineBreakpoint())
        {
            return;
        }

        var stop = runspace.CurrentDebuggerStop;
        var expectedStopId = stop?.StopId;
        var line = requestedLine ?? Math.Max(document.CaretLine, 1);
        try
        {
            var tracked = runspace.SourceBreakpointAnchors.FirstOrDefault(entry =>
                ReferenceEquals(entry.Value.Document, document) && entry.Value.Anchor.Line == line);
            if (tracked.Value is not null)
            {
                var removed = await runspace.Session.TryRemoveEditorLineBreakpointAsync(tracked.Key, expectedStopId).ConfigureAwait(false);
                await PublishBreakpointChangeAsync(runspace, removed
                    ? $"Breakpoint removed from line {line}." : "Breakpoint not removed. The debugger state or breakpoint changed.").ConfigureAwait(false);
                return;
            }

            var text = document.Text;
            var sourceRevision = document.TextRevision;
            var savedPath = !document.IsDirty && document.LastSavedText == text ? document.SourcePath : null;
            if (SourceBreakpointAnchor.Create(text, line) is not { } anchor)
            {
                await PublishBreakpointChangeAsync(runspace, "Set a breakpoint on a source line with content.").ConfigureAwait(false);
                return;
            }

            var matchesStop = stop is not null && IsBreakpointForDocument(document, stop.ScriptPath);
            if (stop is not null &&
                ((document.IsDirty && document.SourcePath is not null) ||
                 (matchesStop && !stop!.CallStack.Any(frame => IsBreakpointForDocument(document, frame.ScriptPath) &&
                     frame.DataTips?.SourceText == text))))
            {
                await PublishBreakpointChangeAsync(runspace,
                    "Finish debugging before setting a breakpoint in edited source.").ConfigureAwait(false);
                return;
            }

            var sourcePath = matchesStop ? stop!.ScriptPath : GetExecutableSourcePath(document);
            if (runspace.Session.GetBreakpointSnapshot().Any(bp => bp.Line == line && bp.Column == 0 &&
                PathsEqual(bp.Path, sourcePath) && !runspace.SourceBreakpointAnchors.ContainsKey(bp.Id)))
            {
                await PublishBreakpointChangeAsync(runspace, "Use Breakpoint Manager to change this existing breakpoint.").ConfigureAwait(false);
                return;
            }
            var breakpoint = await runspace.Session.TryAddEditorLineBreakpointAsync(sourcePath, line, expectedStopId,
                deferBinding: document.IsDirty && document.SourcePath is not null).ConfigureAwait(false);
            if (breakpoint is null)
            {
                await PublishBreakpointChangeAsync(runspace, "Breakpoint not set. Wait for an idle runspace or a local debugger stop.")
                    .ConfigureAwait(false);
                return;
            }
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (text != document.Text)
                {
                    anchor.Apply(text, document.Text, SourceTextEdit.Between(text, document.Text));
                }
                var witness = savedPath is not null && document.TextRevision == sourceRevision && !document.IsDirty &&
                    document.LastSavedText == text && PathsEqual(document.SourcePath, savedPath) &&
                    PathsEqual(breakpoint.Path, savedPath) && breakpoint.Line == line &&
                    breakpoint is { IsWorkspaceOwned: true, IsBindingSuppressed: false, Column: 0 }
                    ? new SavedSourceBreakpointWitness(savedPath, SavedSourceBreakpointWitness.Hash(text), line) : null;
                runspace.SourceBreakpointAnchors[breakpoint.Id] = new(document, anchor, witness);
            });
            await PublishBreakpointChangeAsync(runspace, $"Breakpoint set at line {line}.").ConfigureAwait(false);
        }
        catch (InvalidOperationException exception)
        {
            await PublishBreakpointChangeAsync(runspace, exception.Message).ConfigureAwait(false);
        }
    }

    private Task ToggleBookmarkAsync()
    {
        var document = SelectedDocument;
        if (document is null)
        {
            return Task.CompletedTask;
        }

        var line = Math.Max(document.CaretLine, 1);
        if (document.BookmarkLines.Contains(line))
        {
            document.BookmarkLines.Remove(line);
            StatusText = $"Bookmark cleared at line {line}.";
        }
        else
        {
            document.BookmarkLines.Add(line);
            SortLineCollection(document.BookmarkLines);
            StatusText = $"Bookmark set at line {line}.";
        }

        return Task.CompletedTask;
    }

    private Task MoveToBookmarkAsync(int direction)
    {
        var document = SelectedDocument;
        if (document is null || document.BookmarkLines.Count == 0)
        {
            return Task.CompletedTask;
        }

        var ordered = document.BookmarkLines.OrderBy(static line => line).ToArray();
        var currentLine = Math.Max(document.CaretLine, 1);
        var targetLine = direction >= 0
            ? ordered.FirstOrDefault(line => line > currentLine)
            : ordered.LastOrDefault(line => line < currentLine);

        if (targetLine == 0)
        {
            targetLine = direction >= 0 ? ordered[0] : ordered[^1];
        }

        var origin = CaptureSourceNavigationPoint();
        MoveCaretToLine(document, targetLine);
        RecordSourceJump(origin, document, document.CaretOffset);
        StatusText = $"Moved to bookmark on line {targetLine}.";
        return Task.CompletedTask;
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

    private Task RefreshProvidersAsync() => SelectedRunspace is { } runspace ? RefreshProvidersAsync(runspace) : Task.CompletedTask;

    private async Task RefreshProvidersAsync(RunspaceTabViewModel runspace, bool reportStatus = true)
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
            runspace.ProviderItems.Clear();
            runspace.ProviderChildren.Clear();
            foreach (var drive in drives)
            {
                runspace.ProviderItems.Add(CreateProviderItemViewModel(runspace, drive));
            }

            runspace.ProviderTreeSource = CreateProviderTreeSource(runspace.ProviderItems);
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
        if (!Uri.TryCreate(uriText, UriKind.Absolute, out var uri))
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
        new(() => RunRegionAsync(hotkeyNumber), CanRunAgainstDocument);

    private Task ResumeDebuggerAsync(DebugResumeActionKind action)
    {
        _pendingDebugRestart?.Cancellation.Cancel();
        return SelectedRunspace is { IsDebuggerStopped: true, CurrentDebuggerStop: { } stop } runspace
            ? LeaveWatchDebuggerStopAsync(runspace, () => runspace.Session.TryResumeDebuggerAsync(action, stop.StopId), stop)
            : Task.CompletedTask;
    }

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
        WatchContext context)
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
        }
    }

    private async Task RunAgainstRunspaceAsync(RunspaceTabViewModel runspace, ExecutionRequest request, string? submittedDraft = null,
        DebugEntry? debugEntry = null, PendingDebugRestart? restarting = null, bool startupProfile = false)
    {
        if (_isDisposing || runspace.IsRetired || (runspace.IsStartingProfile && !startupProfile)) return;
        Interlocked.Increment(ref _sourceRunIntent);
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
            request with { AllowHostInteraction = true, DebugLaunchId = restartableDelivery?.LaunchId },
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
            runspace.RestartableDebugDelivery = restartableDelivery;
            runspace.PendingHostPrompt = null;
            BeginTranscriptCommandBlock(runspace, startupProfile ? "Runspace startup profile" : request.ScriptText);
            runspace.IsBusy = true;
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
        var priority = pending.Any(IsSessionEventBoundary)
            ? Avalonia.Threading.DispatcherPriority.Default
            : Avalonia.Threading.DispatcherPriority.Background;
        if (!_isDisposing)
        {
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (!_isDisposing)
                {
                    ApplyEventBatch(runspace, deliveryId, pending);
                }
            }, priority);
        }
    }

    private static bool IsSessionEventBoundary(SessionEvent sessionEvent) =>
        sessionEvent is ExecutionStartedEvent or ExecutionCompletedEvent or DebuggerStoppedEvent or DebuggerResumedEvent or
            DebuggerCommandStartedEvent or DebuggerCommandCompletedEvent or BreakpointChangedEvent or HostPromptRequestedEvent or HostPromptClosedEvent;

    private void ApplyEventBatch(RunspaceTabViewModel runspace, long deliveryId, IReadOnlyList<SessionEvent> sessionEvents)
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

            foreach (var output in pendingOutputs)
            {
                var outputEntry = new OutputEntryViewModel("output", output.Text, output.Value, output.Timestamp);
                if (runspace.SelectedOutput is null)
                {
                    runspace.SelectedOutput = outputEntry;
                }

                if (output.Value is XmlDocument xmlDocument)
                {
                    ApplyXmlSurface(runspace, _xmlPresentationService.Format(xmlDocument));
                }
                else if (_xmlPresentationService.LooksLikeXml(output.Text))
                {
                    ApplyXmlSurface(runspace, _xmlPresentationService.Format(output.Text));
                }

                _ = TryCaptureHtmlSurfaceAsync(runspace, output.Value, output.Text, runspace.LastExecutionScriptText);

                runspace.ResultRows.Add(output.Value ?? output.Text);
                TrackInspectorTarget(runspace, output.Value, output.Text);
            }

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
                        var captured = new OutputEntryViewModel("output", output.Text, output.Value, output.Timestamp);
                        runspace.ConsoleEntries.Add(captured);
                        AppendTranscriptEntry(runspace, captured);
                        AppendConsoleLine(transcriptBuilder, output.Text);
                    }
                    pendingOutputs.Add(output);
                    break;

                case ErrorReceivedEvent error:
                    var errorEntry = new OutputEntryViewModel("error", error.Text, null, error.Timestamp);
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
                    ApplyEvent(runspace, deliveryId, sessionEvent, transcriptBuilder);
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

    private void ApplyEvent(RunspaceTabViewModel runspace, long deliveryId, SessionEvent sessionEvent, StringBuilder transcriptBuilder)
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
                runspace.SetInspectorSelectionLock(false);
                runspace.PendingHostPrompt = null;
                runspace.StatusText = $"Started {started.CommandText}.";
                runspace.ClearProgress();
                ClearResultPresentation(runspace);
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
                runspace.HtmlDocumentUri = null;
                runspace.HtmlFallbackText = "HTML output will appear here.";
                runspace.HtmlBlocks.Clear();
                runspace.HtmlDocumentContent = _htmlPresentationService.BuildDocument("HTML Output", runspace.HtmlFallbackText, HtmlContentKind.PlainText);
                runspace.HtmlSurfaceVersion++;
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
                runspace.RecordDebuggerStop(deliveryId, debugStop.StopInfo, debugStop.Timestamp);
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
                runspace.PendingHostPrompt = null;
                runspace.FinishPendingDebuggerCommand();
                if (runspace.CurrentDebuggerStop is not null)
                {
                    InvalidateCommandSuggestions(runspace);
                }

                PublishRichOutputPresentation(runspace, forceChart: true);
                ClearDebuggerSourceStop(runspace);
                runspace.IsBusy = false;
                runspace.IsDebuggerPausePending = false;
                runspace.IsDebuggerStopped = false;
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
                if (finishedProfile) _ = RefreshProvidersAsync(runspace, reportStatus: false);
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
        runspace.ConsoleEntries.Clear();
        runspace.ConsoleTranscript = string.Empty;
        runspace.TranscriptBlocks.Clear();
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

    private static void ApplyXmlSurface(RunspaceTabViewModel runspace, XmlPresentationResult presentation)
    {
        runspace.XmlText = presentation.Text;
        runspace.XmlStatusText = presentation.IsWellFormed
            ? "Formatted XML view."
            : string.IsNullOrWhiteSpace(presentation.ErrorMessage)
                ? "Raw XML-like text view."
                : $"XML parse fallback: {presentation.ErrorMessage}";
    }

    private async Task TryCaptureHtmlSurfaceAsync(
        RunspaceTabViewModel runspace,
        object? rawValue,
        string outputText,
        string sourceScript)
    {
        var forceHtml = LooksLikeHtmlPassthrough(sourceScript);

        if (rawValue is string htmlText && (forceHtml || _htmlPresentationService.LooksLikeHtml(htmlText)))
        {
            var rendered = await Task.Run(() => BuildHtmlSurfacePayload("HTML Output", htmlText, DetectHtmlContentKind(htmlText, forceHtml))).ConfigureAwait(false);
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                ApplyHtmlSurface(runspace, htmlText, rendered.DocumentContent, rendered.DocumentUri, rendered.RenderDocument));
            return;
        }

        if (forceHtml || _htmlPresentationService.LooksLikeHtml(outputText))
        {
            var rendered = await Task.Run(() => BuildHtmlSurfacePayload("HTML Output", outputText, DetectHtmlContentKind(outputText, forceHtml))).ConfigureAwait(false);
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                ApplyHtmlSurface(runspace, outputText, rendered.DocumentContent, rendered.DocumentUri, rendered.RenderDocument));
        }
    }

    private static bool LooksLikeHtmlPassthrough(string scriptText)
    {
        if (string.IsNullOrWhiteSpace(scriptText))
        {
            return false;
        }

        return scriptText.Contains("ConvertTo-Html", StringComparison.OrdinalIgnoreCase)
            || scriptText.Contains("Out-PSAhtml", StringComparison.OrdinalIgnoreCase)
            || scriptText.Contains("gethelpAsHtml", StringComparison.OrdinalIgnoreCase)
            || scriptText.Contains("Get-HelpAsHtml", StringComparison.OrdinalIgnoreCase);
    }

    private static void ApplyHtmlSurface(
        RunspaceTabViewModel runspace,
        string fallbackText,
        string documentContent,
        Uri? documentUri,
        HtmlRenderDocument renderDocument)
    {
        runspace.HtmlFallbackText = fallbackText;
        runspace.HtmlDocumentContent = documentContent;
        runspace.HtmlDocumentUri = documentUri;
        runspace.HtmlBlocks.Clear();
        foreach (var block in renderDocument.Blocks.Select(ToHtmlBlockViewModel))
        {
            runspace.HtmlBlocks.Add(block);
        }
        runspace.HtmlSurfaceVersion++;
    }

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

    private HtmlContentKind DetectHtmlContentKind(string content, bool forceHtml)
    {
        if (_htmlPresentationService.LooksLikeHtmlDocument(content))
        {
            return HtmlContentKind.FullDocument;
        }

        if (forceHtml || _htmlPresentationService.LooksLikeHtml(content))
        {
            return HtmlContentKind.Fragment;
        }

        return HtmlContentKind.PlainText;
    }

    private HtmlSurfacePayload BuildHtmlSurfacePayload(string title, string content, HtmlContentKind contentKind)
    {
        return new HtmlSurfacePayload(
            _htmlPresentationService.BuildDocument(title, content, contentKind),
            _htmlPresentationService.BuildDocumentUri(title, content, contentKind),
            _htmlPresentationService.BuildRenderDocument(title, content, contentKind));
    }

    private sealed record HtmlSurfacePayload(string DocumentContent, Uri DocumentUri, HtmlRenderDocument RenderDocument);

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
            capturedDisplayText: runspace.SelectedOutput.Text);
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

    private void TrackInspectorTarget(RunspaceTabViewModel runspace, object? rawValue, string capturedDisplayText)
    {
        if (rawValue is null)
        {
            return;
        }

        EnsureInspectorTarget(runspace, rawValue, "Output", detailText: null, capturedDisplayText: capturedDisplayText);
    }

    private void EnsureInspectorTarget(
        RunspaceTabViewModel runspace, object rawValue, string sourceKind, string? detailText, bool select = false,
        string? capturedDisplayText = null, DebuggerInspectorScope? debuggerScope = null)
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
        var matching = runspace.CapturedInspectorEntries.Where(entry =>
            RunspaceTabViewModel.MatchesInspectorFilter(filter, entry.Name, entry.DisplayValue, entry.TypeName));
        var sorted = (runspace.InspectorNameOrder switch
        {
            InspectorNameOrder.Ascending => matching.OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase),
            InspectorNameOrder.Descending => matching.OrderByDescending(entry => entry.Name, StringComparer.OrdinalIgnoreCase),
            _ => matching
        }).ToArray();
        var (visible, categories) = runspace.ProjectInspectorCategories(sorted, filter.Length != 0);

        // A filter never chooses a new target for Read Selected or changes where Copy Path points.
        runspace.IsUpdatingInspectorSelection = true;
        try
        {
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

            runspace.SelectedInspectorEntry = selection is null
                ? previousEntry is not null && matches.Contains(previousEntry) ? previousEntry : null
                : selection.SheetPath is { } sheetPath ? visible.FirstOrDefault(entry => entry.CapturedPath == sheetPath) : null;
            if (reprojectTree)
            {
                runspace.ProjectInspectorTree(filter);
            }

            if (origin == InspectorSelectionOrigin.Sheet && runspace.SelectedInspectorEntry is { } selectedEntry)
            {
                ApplyInspectorSheetSelection(runspace, selectedEntry);
            }
            else if (origin == InspectorSelectionOrigin.Tree)
            {
                if (reprojectTree)
                {
                    runspace.SelectedPropertyNode = treePath is null ? null : FindCapturedPath(runspace.PropertyTree, treePath);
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
            $"{visible.Length} summary entries • {CountPropertyNodes(runspace.PropertyTree)} tree nodes";
        runspace.NotifyInspectorFilterProjection();
    }

    private static PropertyNodeViewModel? FindCapturedPath(IEnumerable<PropertyNodeViewModel> nodes, string path)
    {
        foreach (var node in nodes)
        {
            if (node.CapturedPath == path)
            {
                return node;
            }
            if (FindCapturedPath(node.Children, path) is { } child)
            {
                return child;
            }
        }
        return null;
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
                commit = (value, cancellationToken) =>
                {
                    if (!IsCurrentEntry())
                    {
                        throw new InvalidOperationException("The selected property has changed.");
                    }

                    if (stop is not null)
                    {
                        runspace.InvalidateDebuggerCommandContext();
                    }
                    return runspace.Session.SetInspectablePropertyAsync(rawValue, propertyName, value, cancellationToken, stop, frame);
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
        runspace.InspectorSelectionSource = runspace.SelectedPropertyNode is null
            ? InspectorSelectionOrigin.None : InspectorSelectionOrigin.Tree;
        UpdateSelectedPropertyDetails(runspace);
    }

    private static void ApplyInspectorSheetSelection(RunspaceTabViewModel runspace, PropertyEntryViewModel entry)
    {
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
        DebugDocumentCommand.NotifyCanExecuteChanged();
        StartOrContinueDebugCommand.NotifyCanExecuteChanged();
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
        RefreshProvidersCommand.NotifyCanExecuteChanged();
        LoadHelpCommand.NotifyCanExecuteChanged();
        OpenHelpOnlineCommand.NotifyCanExecuteChanged();
        OpenHtmlPreviewCommand.NotifyCanExecuteChanged();
        RunRegion1Command.NotifyCanExecuteChanged();
        RunRegion2Command.NotifyCanExecuteChanged();
        RunRegion3Command.NotifyCanExecuteChanged();
        RunRegion4Command.NotifyCanExecuteChanged();
        RunRegion5Command.NotifyCanExecuteChanged();
        RunRegion6Command.NotifyCanExecuteChanged();
        RunRegion7Command.NotifyCanExecuteChanged();
        RunRegion8Command.NotifyCanExecuteChanged();
        RunRegion9Command.NotifyCanExecuteChanged();
        ContinueDebugCommand.NotifyCanExecuteChanged();
        PauseDebugCommand.NotifyCanExecuteChanged();
        StepIntoCommand.NotifyCanExecuteChanged();
        StepOverCommand.NotifyCanExecuteChanged();
        StepOutCommand.NotifyCanExecuteChanged();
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
        ExportGroupedResultsCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanOpenGroupedResultChart));
        SaveResultsSnapshotCommand.NotifyCanExecuteChanged();
        OpenSelectedProviderItemCommand.NotifyCanExecuteChanged();
        ReloadSelectedProviderCommand.NotifyCanExecuteChanged();
        SetSelectedProviderLocationCommand.NotifyCanExecuteChanged();
    }

    private bool CanExecuteAgainstRunspace() => SelectedRunspace is not null;

    private bool CanExecuteAgainstDocument() => SelectedRunspace is not null && SelectedDocument is not null;

    private bool CanRunAgainstDocument() => SelectedRunspace is { IsStartingProfile: false } && SelectedDocument is not null;

    private bool CanCloseSelectedDocument() => SelectedDocument is not null;

    private bool CanRevertSelectedDocument() => !string.IsNullOrWhiteSpace(SelectedDocument?.SourcePath);

    private bool CanStartOrContinueDebug() =>
        SelectedRunspace is { IsPausedWatchActive: false, PendingDebuggerCommand: null } tab &&
        (tab.IsDebuggerStopped || (!tab.IsStartingProfile && SelectedDocument is not null));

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

    private bool CanResumeDebugger() =>
        SelectedRunspace is { IsDebuggerStopped: true, IsPausedWatchActive: false, PendingDebuggerCommand: null };

    private bool CanStepInto() => CanResumeDebugger() ||
        (SelectedRunspace is { IsBusy: false, IsDebuggerStopped: false, IsStartingProfile: false } && SelectedDocument is not null);

    private bool CanNavigateBookmarks() => SelectedDocument?.BookmarkLines.Count > 0;

    private bool CanOpenHelpOnline() => !string.IsNullOrWhiteSpace(SelectedRunspace?.HelpContent?.OnlineHelpUri);

    private bool CanOpenHtmlPreview() => SelectedRunspace?.HtmlDocumentUri is not null;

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
        var runspace = SelectedRunspace;
        if (runspace is null || (cursorIndex >= 0 && cursorIndex != runspace.CommandCaretIndex) ||
            (runspace.IsDebuggerStopped && runspace.IsWatchResumePending))
        {
            return null;
        }

        if (runspace.SelectedCommandSuggestion is not { } suggestion || !runspace.CommandSuggestions.Contains(suggestion) ||
            suggestion.Item.IsBlockedAtCaret(Math.Clamp(runspace.CommandCaretIndex, 0, runspace.CommandText.Length)))
        {
            return null;
        }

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

    internal Task<FunctionHelpScaffold?> CreateFunctionHelpScaffoldAsync(string text, int caret, CancellationToken cancellationToken) =>
        _functionHelpScaffoldService.CreateAsync(text, caret, cancellationToken);

    private static string GetCurrentLine(DocumentTabViewModel document)
    {
        var lines = NormalizeLines(document.Text);
        if (lines.Count == 0)
        {
            return string.Empty;
        }

        var lineIndex = Math.Clamp(document.CaretLine - 1, 0, lines.Count - 1);
        return lines[lineIndex];
    }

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

    private ProviderItemViewModel CreateProviderItemViewModel(RunspaceTabViewModel owningRunspace, ProviderEntry entry)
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

    private DocumentTabViewModel CreateDocumentTab(string title, string text, string? sourcePath = null)
    {
        var document = new DocumentTabViewModel(title, text, sourcePath);
        TrackSourceNavigation(document);
        TrackDocumentBreakpoints(document);
        document.PropertyChanged += (_, args) =>
        {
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
        var item = new FileExplorerItemViewModel(entry.Name, entry.FullPath, entry.IsDirectory, entry.HasChildren);
        item.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(FileExplorerItemViewModel.IsExpanded))
            {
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
        if (item.IsPlaceholder)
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

        if (_activeExplorerRelocation?.Contains(item.FullPath) == true ||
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

    private async Task LoadProviderChildrenAsync(RunspaceTabViewModel runspace, ProviderItemViewModel? provider)
    {
        if (_isDisposing || runspace.IsRetired || provider is not { IsContainer: true } || string.IsNullOrWhiteSpace(provider.DisplayPath) || provider.IsLoading)
        {
            return;
        }

        if (provider.HasLoadedChildren && provider.LoadState is not ProviderLoadState.Error)
        {
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_isDisposing || runspace.IsRetired || !ReferenceEquals(runspace.SelectedProvider, provider))
                {
                    return;
                }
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
            });
            return;
        }

        var requestVersion = await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_isDisposing || runspace.IsRetired) return -1;
            provider.LoadRequestVersion++;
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

            return provider.LoadRequestVersion;
        });
        if (requestVersion < 0) return;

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
                    var childViewModel = CreateProviderItemViewModel(runspace, child);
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
        runspace.SelectedProviderChild is { } child && runspace.ProviderChildren.Contains(child) ? child : runspace.SelectedProvider;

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
        if (SelectedRunspace is not { } runspace || !runspace.ProviderChildren.Contains(child))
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

    private async Task OpenHtmlPreviewAsync()
    {
        var runspace = SelectedRunspace;
        if (runspace?.HtmlDocumentUri is null)
        {
            return;
        }

        var htmlDirectory = Path.Combine(_artifactRoot, "HtmlPreview");

        var title = "HTML Output";
        var html = string.IsNullOrWhiteSpace(runspace.HtmlDocumentContent)
            ? _htmlPresentationService.BuildDocument(title, runspace.HtmlFallbackText, DetectHtmlContentKind(runspace.HtmlFallbackText, forceHtml: false))
            : runspace.HtmlDocumentContent;
        var filePath = Path.Combine(htmlDirectory, $"{DateTime.UtcNow:yyyyMMdd-HHmmssfff}.html");
        try
        {
            Directory.CreateDirectory(htmlDirectory);
            await File.WriteAllTextAsync(filePath, html).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            await ReportArtifactStatusAsync(runspace, $"Cannot write the HTML preview: {error.Message}").ConfigureAwait(false);
            return;
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = filePath,
            UseShellExecute = true
        });

        await ReportArtifactStatusAsync(runspace, $"Opened HTML preview: {filePath}").ConfigureAwait(false);
    }

    private void RefreshVisibleResultRows(RunspaceTabViewModel runspace)
    {
        if (runspace.CachedResultProjection is not { } projection)
        {
            return;
        }
        EnsureResultPresentationOptions(runspace, projection);

        ReplaceCollection(runspace.VisibleResultColumns, projection.Columns);
        var matching = runspace.GroupedFilter?.Match(projection) ?? projection.Rows;
        var rows = ResultTableSorting.Sort(matching, runspace.ActiveResultSort).ToArray();

        runspace.VisibleResultRows.Clear();
        foreach (var item in rows)
        {
            runspace.VisibleResultRows.Add(item);
        }

        RefreshGroupedResultsTree(runspace, rows);
        ApplyActiveResultSelection(runspace, inspect: false);
    }

    private void UpdateResultPresentationSummary(RunspaceTabViewModel runspace)
    {
        var totalCount = runspace.ResultRows.Count;
        var visibleCount = runspace.VisibleResultRows.Count;
        var groupCount = runspace.ResultGroups.Count;
        var groupLabel = runspace.SelectedResultGroup?.Name;
        var showingGroupDetail = runspace.ShowGroupedResults && runspace.GroupedFilter is null &&
            !string.IsNullOrWhiteSpace(groupLabel) && runspace.SelectedResultRow is null;
        runspace.ResultSummaryLineLimit = showingGroupDetail ? 2 : 1;

        if (runspace.IsHierarchicalResultsMode)
        {
            runspace.ResultSummaryText = $"{totalCount} output row{(totalCount == 1 ? string.Empty : "s")}. Hierarchical.";
        }
        else if (runspace.GroupedFilter is not null)
        {
            runspace.ResultSummaryText = $"{visibleCount} of {totalCount} rows visible. Filtered.";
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

        runspace.ChartDataRows = projection.Series.SelectMany(series => series.Points.Select(point =>
            new ChartDataRow(series.Name, point.Label, point.X, point.Y))).ToArray();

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
        runspace.ChartExportStatus = projection.Series.Count == 0
            ? "Export chart data to CSV."
            : "Chart data ready to export.";

        runspace.UpdateChartTypeOptions(projection.SupportedKinds.Select(static kind => kind.ToString()).ToArray());
        RefreshChartVisuals(runspace);
        if (ReferenceEquals(runspace, SelectedRunspace))
        {
            ExportChartCommand.NotifyCanExecuteChanged();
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
        builder.AppendLine("Series,Label,X,Y,DisplayValue");

        foreach (var series in runspace.CurrentChartProjection.Series)
        {
            foreach (var point in series.Points)
            {
                builder
                    .Append(EscapeCsv(series.Name)).Append(',')
                    .Append(EscapeCsv(point.Label)).Append(',')
                    .Append(point.X.ToString("R", System.Globalization.CultureInfo.InvariantCulture)).Append(',')
                    .Append(point.Y.ToString("R", System.Globalization.CultureInfo.InvariantCulture)).Append(',')
                    .Append(EscapeCsv(point.DisplayValue))
                    .AppendLine();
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
        if (projection is null || !projection.HasData)
        {
            runspace.ChartSeries = Array.Empty<ISeries>();
            runspace.ChartCartesianSeries = Array.Empty<ISeries>();
            runspace.ChartHorizontalSeries = Array.Empty<ISeries>();
            runspace.ChartPieSeries = Array.Empty<ISeries>();
            runspace.ChartXAxes = Array.Empty<Axis>();
            runspace.ChartYAxes = Array.Empty<Axis>();
            return;
        }

        var selectedKind = Enum.TryParse<ChartKind>(runspace.SelectedChartType, true, out var parsedKind) &&
            projection.SupportedKinds.Contains(parsedKind)
            ? parsedKind
            : projection.SupportedKinds.FirstOrDefault();

        var activeSeries = selectedKind switch
        {
            ChartKind.Line when projection.UsesScatterCoordinates => BuildCoordinateLineSeries(projection),
            ChartKind.Line => BuildLineSeries(projection, filled: false),
            ChartKind.Area => BuildLineSeries(projection, filled: true),
            ChartKind.Pie => BuildPieSeries(projection, donut: false),
            ChartKind.Donut => BuildPieSeries(projection, donut: true),
            ChartKind.Scatter => BuildScatterSeries(projection),
            _ => BuildBarSeries(projection, selectedKind)
        };
        runspace.ChartSeries = activeSeries;

        if (selectedKind == ChartKind.Pie || selectedKind == ChartKind.Donut)
        {
            runspace.ChartCartesianSeries = Array.Empty<ISeries>();
            runspace.ChartHorizontalSeries = Array.Empty<ISeries>();
            runspace.ChartPieSeries = activeSeries;
            runspace.ChartXAxes = Array.Empty<Axis>();
            runspace.ChartYAxes = Array.Empty<Axis>();
            return;
        }

        var horizontal = selectedKind is ChartKind.Bar or ChartKind.StackedBar;
        runspace.ChartPieSeries = Array.Empty<ISeries>();

        var value = CreateChartAxis(projection.UsesScatterCoordinates ? "Y" : "Value");
        if (selectedKind is ChartKind.Bar or ChartKind.StackedBar or ChartKind.Column or ChartKind.StackedColumn)
        {
            var points = projection.Series.SelectMany(series => series.Points);
            if (points.All(point => point.Y >= 0)) value.MinLimit = 0;
            else if (points.All(point => point.Y <= 0)) value.MaxLimit = 0;
        }
        if (projection.UsesScatterCoordinates)
        {
            runspace.ChartXAxes = [CreateChartAxis("X")];
            runspace.ChartYAxes = [value];
            runspace.ChartCartesianSeries = activeSeries;
            runspace.ChartHorizontalSeries = [];
            return;
        }

        var categories = CreateChartAxis(null);
        categories.Labels = projection.CategoryLabels.ToArray();
        categories.Padding = new(2);
        categories.LabelsDensity = 1.15f;
        categories.MinSeparators = 1;
        categories.IsInverted = horizontal;
        if (horizontal)
        {
            // LiveCharts axes carry the bounds measured by their own chart instance.
            runspace.ChartHorizontalXAxes = [value];
            runspace.ChartHorizontalYAxes = [categories];
            runspace.ChartHorizontalSeries = activeSeries;
            runspace.ChartCartesianSeries = [];
        }
        else
        {
            runspace.ChartXAxes = [categories];
            runspace.ChartYAxes = [value];
            runspace.ChartCartesianSeries = activeSeries;
            runspace.ChartHorizontalSeries = [];
        }
    }

    private static Axis CreateChartAxis(string? name) => new()
    {
        Name = name,
        TextSize = 11,
        NameTextSize = 12,
        LabelsPaint = new SolidColorPaint(new SKColor(180, 193, 209)),
        NamePaint = new SolidColorPaint(new SKColor(180, 193, 209)),
        SeparatorsPaint = new SolidColorPaint(new SKColor(43, 55, 72)) { StrokeThickness = 1 }
    };

    private static readonly SKColor[] ChartColors = [new(84, 164, 236), new(56, 192, 154), new(238, 169, 90), new(220, 120, 145)];

    private static ISeries[] BuildBarSeries(ChartProjection projection, ChartKind kind) =>
        projection.Series.Select<ChartSeriesProjection, ISeries>((series, index) =>
        {
            var values = AlignChartValues(projection, series);
            var fill = new SolidColorPaint(ChartColors[index % ChartColors.Length]);
            return kind switch
            {
                ChartKind.Bar => new RowSeries<double?> { Name = series.Name, Values = values, MaxBarWidth = 32, Fill = fill },
                ChartKind.StackedBar => new StackedRowSeries<double?> { Name = series.Name, Values = values, MaxBarWidth = 32, Fill = fill },
                ChartKind.StackedColumn => new StackedColumnSeries<double?> { Name = series.Name, Values = values, MaxBarWidth = 32, Fill = fill },
                _ => new ColumnSeries<double?> { Name = series.Name, Values = values, MaxBarWidth = 32, Fill = fill }
            };
        }).ToArray();

    private static double?[] AlignChartValues(ChartProjection projection, ChartSeriesProjection series)
    {
        // A missing value must leave a gap, not shift later values into a different category or stack.
        var values = new double?[projection.CategoryLabels.Count];
        foreach (var point in series.Points) values[(int)point.X - 1] = point.Y;
        return values;
    }

    private static ISeries[] BuildLineSeries(ChartProjection projection, bool filled) =>
        projection.Series
            .Select((series, index) => new LineSeries<double?>
            {
                Name = series.Name,
                Values = AlignChartValues(projection, series),
                Fill = filled ? new SolidColorPaint(ChartColors[index % ChartColors.Length].WithAlpha(80)) : null,
                Stroke = new SolidColorPaint(ChartColors[index % ChartColors.Length], 2),
                GeometrySize = 8,
                LineSmoothness = 0.35
            })
            .Cast<ISeries>()
            .ToArray();

    private static ISeries[] BuildScatterSeries(ChartProjection projection) =>
        projection.Series
            .Select(series => new ScatterSeries<ObservablePoint>
            {
                Name = series.Name,
                Values = series.Points.Select(point => new ObservablePoint(
                    projection.UsesScatterCoordinates ? point.X : point.X - 1, point.Y)).ToArray(),
                GeometrySize = 10
            })
            .Cast<ISeries>()
            .ToArray();

    private static ISeries[] BuildCoordinateLineSeries(ChartProjection projection) =>
        projection.Series.Select(series => new LineSeries<ObservablePoint>
        {
            Name = series.Name,
            Values = series.Points.Select(static point => new ObservablePoint(point.X, point.Y)).ToArray(),
            Fill = null,
            GeometrySize = 8,
            LineSmoothness = 0
        }).Cast<ISeries>().ToArray();

    private static ISeries[] BuildPieSeries(ChartProjection projection, bool donut)
    {
        var primarySeries = projection.Series.FirstOrDefault();
        if (primarySeries is null)
        {
            return Array.Empty<ISeries>();
        }

        return primarySeries.Points
            .Select(point => new PieSeries<double>
            {
                Name = point.Label,
                Values = [point.Y],
                InnerRadius = donut ? 48 : 0,
                DataLabelsPosition = PolarLabelsPosition.Middle,
                DataLabelsFormatter = chartPoint => point.Label
            })
            .Cast<ISeries>()
            .ToArray();
    }

    private HierarchicalTreeDataGridSource<ResultTreeNodeViewModel> CreateResultsTreeSource(
        IEnumerable<string> columns,
        IEnumerable<ResultTreeNodeViewModel> nodes)
    {
        var nodeList = nodes.ToArray();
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

    private static IEnumerable<ResultTreeNodeViewModel> BuildResultTreeNodes(
        RunspaceTabViewModel runspace,
        IReadOnlyList<ResultTableRow> sortedRows,
        string firstColumn)
    {
        return BuildLevel(sortedRows, 0, null);

        IEnumerable<ResultTreeNodeViewModel> BuildLevel(IEnumerable<ResultTableRow> rows, int depth, ResultGroupPath? parent)
        {
            if (depth == runspace.ActiveResultGroupKeys.Count)
            {
                return rows.Select(row => new ResultTreeNodeViewModel(GetPrimaryResultLabel(row, firstColumn), row));
            }

            var column = RunspaceTabViewModel.ResultGroupColumnKey(runspace.ActiveResultGroupKeys[depth]);
            var buckets = rows.GroupBy(row => row.GetGroupingKey(column))
                .Select(group => (Rows: group, First: group.MinBy(row => row.OutputIndex)!))
                .Select(bucket => (bucket.Rows, bucket.First, Caption: GroupCaption(bucket.Rows.Key, bucket.First[column])))
                .ToArray();
            var repeatedCaptions = buckets.GroupBy(bucket => bucket.Caption, StringComparer.Ordinal)
                .Where(captions => captions.Count() > 1).Select(captions => captions.Key).ToHashSet(StringComparer.Ordinal);
            var usedCaptions = buckets.Select(bucket => bucket.Caption).ToHashSet(StringComparer.Ordinal);
            var presentFirst = buckets.OrderBy(bucket => bucket.Rows.Key.Kind switch
            {
                ResultGroupingKind.Blank => 1,
                ResultGroupingKind.Deferred => 2,
                ResultGroupingKind.ReadError => 3,
                _ => 0
            });
            var sortKey = runspace.ActiveResultSort.FirstOrDefault(key => key.Column == column);
            // Primary sort has already ordered these rows; secondary group keys need their own typed comparison.
            var ordered = column == runspace.SelectedResultSortColumn ? presentFirst :
                sortKey.Column is not null ? presentFirst.ThenBy(bucket => bucket.Rows.First(), ResultTableSorting.ByColumn(sortKey)) :
                    presentFirst.ThenBy(bucket => bucket.Caption, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(bucket => bucket.Caption, StringComparer.Ordinal).ThenBy(bucket => bucket.Rows.Key.Kind);
            return ordered.Select(bucket =>
            {
                var group = bucket.Rows;
                var path = new ResultGroupPath(parent, column, group.Key);
                var name = bucket.Caption;
                if (repeatedCaptions.Contains(name))
                {
                    var qualifier = column == ResultTableColumn.OutputClassKey
                        ? bucket.First.OutputClass?.FullName ?? group.Key.KindLabel : group.Key.KindLabel;
                    var qualified = $"{name} ({qualifier})";
                    name = qualified;
                    for (var ordinal = 2; !usedCaptions.Add(name); ordinal++)
                    {
                        name = $"{qualified} #{ordinal}";
                    }
                }
                var resultGroup = new ResultGroupViewModel(name, group.Count());
                var label = $"{name} ({resultGroup.ItemCountLabel})";
                return new ResultTreeNodeViewModel($"{ResultTableColumn.Label(column)} : {label}", groupKey: name,
                    children: BuildLevel(group, depth + 1, path), displayLabel: label)
                {
                    GroupPath = path,
                    Group = resultGroup
                };
            });
        }

        static string GroupCaption(ResultGroupingKey key, string display) => key.Kind switch
        {
            ResultGroupingKind.Blank => "(blank)",
            ResultGroupingKind.Deferred => "(deferred)",
            ResultGroupingKind.ReadError => "(read failed)",
            _ when display is "(blank)" or "(deferred)" or "(read failed)" => $"\"{display}\"",
            _ => display
        };
    }

    private static string GetPrimaryResultLabel(ResultTableRow row, string firstColumn)
    {
        var label = row[firstColumn];
        if (!string.IsNullOrWhiteSpace(label))
        {
            return label;
        }

        return row.Source?.GetType().Name ?? "<result>";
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

    private void BeginTranscriptCommandBlock(RunspaceTabViewModel runspace, string commandText)
    {
        var normalizedCommandText = commandText.TrimEnd();
        var promptText = string.IsNullOrWhiteSpace(runspace.CurrentPromptText)
            ? "PS> "
            : runspace.CurrentPromptText;

        var block = new ConsoleTranscriptBlockViewModel(promptText, normalizedCommandText);
        runspace.TranscriptBlocks.Add(block);
        runspace.SelectTranscriptBlock(block);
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
        runspace.SelectTranscriptBlock(promptBlock);
    }

    private ConsoleTranscriptBlockViewModel GetActiveTranscriptBlock(RunspaceTabViewModel runspace)
    {
        if (_activeTranscriptBlocks.TryGetValue(runspace, out var block))
        {
            return block;
        }

        block = new ConsoleTranscriptBlockViewModel(runspace.CurrentPromptText, string.Empty);
        runspace.TranscriptBlocks.Add(block);
        runspace.SelectTranscriptBlock(block);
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
