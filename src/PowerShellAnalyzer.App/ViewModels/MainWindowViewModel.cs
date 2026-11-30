using System.Collections.ObjectModel;
using System.Collections;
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
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using SkiaSharp;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel : ViewModelBase, IAsyncDisposable
{
    private static readonly TimeSpan EventBatchInterval = TimeSpan.FromMilliseconds(33);
    private const int EventBatchSize = 32;
    private volatile bool _isDisposing;
    private readonly IChartProjectionService _chartProjectionService;
    private readonly string _artifactRoot;
    private CancellationTokenSource? _commandCompletionRefresh;
    private readonly ICommandTextEditService _commandTextEditService;
    private readonly IHtmlPresentationService _htmlPresentationService;
    private readonly IHelpContentCache _helpContentCache;
    private readonly IObjectDisplayTextService _objectDisplayTextService;
    private readonly IObjectInspectionService _objectInspectionService;
    private readonly IOnlineHelpEnrichmentService _onlineHelpEnrichmentService;
    private readonly Dictionary<RunspaceTabViewModel, ConsoleTranscriptBlockViewModel> _activeTranscriptBlocks = [];
    private readonly HashSet<RunspaceTabViewModel> _resultPresentationSync = [];
    private readonly IResultTableProjectionService _resultTableProjectionService;
    private readonly IRegionExecutionService _regionExecutionService;
    private readonly IPowerShellSessionManager _sessionManager;
    private readonly ISnippetCatalog _snippetCatalog;
    private readonly IWorkspaceFileService _workspaceFileService;
    private readonly IXmlPresentationService _xmlPresentationService;
    private bool _initialized;
    private int _untitledDocumentCounter = 1;

    public MainWindowViewModel(
        IPowerShellSessionManager sessionManager,
        IChartProjectionService chartProjectionService,
        ICommandTextEditService commandTextEditService,
        IHelpContentCache helpContentCache,
        IHtmlPresentationService htmlPresentationService,
        IOnlineHelpEnrichmentService onlineHelpEnrichmentService,
        IObjectDisplayTextService objectDisplayTextService,
        IObjectInspectionService objectInspectionService,
        IResultTableProjectionService resultTableProjectionService,
        IRegionExecutionService regionExecutionService,
        ISnippetCatalog snippetCatalog,
        IWorkspaceFileService workspaceFileService,
        IXmlPresentationService xmlPresentationService,
        string artifactRoot)
    {
        _sessionManager = sessionManager;
        _chartProjectionService = chartProjectionService;
        _commandTextEditService = commandTextEditService;
        _helpContentCache = helpContentCache;
        _htmlPresentationService = htmlPresentationService;
        _onlineHelpEnrichmentService = onlineHelpEnrichmentService;
        _objectDisplayTextService = objectDisplayTextService;
        _objectInspectionService = objectInspectionService;
        _resultTableProjectionService = resultTableProjectionService;
        _regionExecutionService = regionExecutionService;
        _snippetCatalog = snippetCatalog;
        _workspaceFileService = workspaceFileService;
        _xmlPresentationService = xmlPresentationService;
        _artifactRoot = artifactRoot;

        RunCommandCommand = new AsyncRelayCommand(RunCommandAsync, CanExecuteAgainstRunspace);
        RunDocumentCommand = new AsyncRelayCommand(RunDocumentAsync, CanExecuteAgainstDocument);
        RunParagraphCommand = new AsyncRelayCommand(RunParagraphAsync, CanExecuteAgainstDocument);
        RunSingleLineCommand = new AsyncRelayCommand(RunSingleLineAsync, CanExecuteAgainstDocument);
        NewDocumentCommand = new RelayCommand(CreateNewDocument);
        CloseSelectedDocumentCommand = new RelayCommand(CloseSelectedDocument, CanCloseSelectedDocument);
        CloseDocumentCommand = new RelayCommand<DocumentTabViewModel?>(CloseDocument);
        DebugDocumentCommand = new AsyncRelayCommand(DebugDocumentAsync, CanExecuteAgainstDocument);
        StartOrContinueDebugCommand = new AsyncRelayCommand(StartOrContinueDebugAsync, CanStartOrContinueDebug);
        ParseDocumentCommand = new AsyncRelayCommand(ParseDocumentAsync, CanExecuteAgainstDocument);
        ToggleBreakpointCommand = new AsyncRelayCommand(ToggleBreakpointAsync, CanToggleLineBreakpoint);
        ToggleBreakpointEnabledCommand = new AsyncRelayCommand<LineBreakpointViewModel?>(
            breakpoint => ChangeBreakpointAsync(breakpoint, remove: false), CanChangeBreakpoint);
        RemoveBreakpointCommand = new AsyncRelayCommand<LineBreakpointViewModel?>(
            breakpoint => ChangeBreakpointAsync(breakpoint, remove: true), CanChangeBreakpoint);
        ToggleBookmarkCommand = new AsyncRelayCommand(ToggleBookmarkAsync, CanExecuteAgainstDocument);
        NextBookmarkCommand = new AsyncRelayCommand(() => MoveToBookmarkAsync(1), CanNavigateBookmarks);
        PreviousBookmarkCommand = new AsyncRelayCommand(() => MoveToBookmarkAsync(-1), CanNavigateBookmarks);
        TogglePropertyPaneCommand = new AsyncRelayCommand(TogglePropertyPaneAsync);
        StopCommand = new AsyncRelayCommand(StopAsync, () => SelectedRunspace is not null);
        NewRunspaceCommand = new AsyncRelayCommand(NewRunspaceAsync);
        RefreshProvidersCommand = new AsyncRelayCommand(RefreshProvidersAsync, CanExecuteAgainstRunspace);
        LoadHelpCommand = new AsyncRelayCommand(LoadHelpAsync, CanExecuteAgainstRunspace);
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
        StepIntoCommand = new AsyncRelayCommand(StepIntoAsync, CanStepInto);
        StepOverCommand = new AsyncRelayCommand(() => ResumeDebuggerAsync(DebugResumeActionKind.StepOver), CanResumeDebugger);
        StepOutCommand = new AsyncRelayCommand(() => ResumeDebuggerAsync(DebugResumeActionKind.StepOut), CanResumeDebugger);
        EvaluateWatchExpressionCommand = new AsyncRelayCommand(EvaluateWatchExpressionAsync, CanAddOrUpdateWatchExpression);
        EvaluateWatchNowCommand = new AsyncRelayCommand(EvaluateWatchExpressionNowAsync, CanEvaluateWatchNow);
        TogglePinWatchEntryCommand = new RelayCommand<DebuggerWatchEntryViewModel?>(TogglePinWatchEntry);
        RefreshWatchEntryCommand = new AsyncRelayCommand<DebuggerWatchEntryViewModel?>(RefreshWatchEntryAsync);
        EditWatchEntryCommand = new RelayCommand<DebuggerWatchEntryViewModel?>(EditWatchEntry);
        RemoveWatchEntryCommand = new RelayCommand<DebuggerWatchEntryViewModel?>(RemoveWatchEntry);
        MovePinnedWatchUpCommand = new RelayCommand<DebuggerWatchEntryViewModel?>(MovePinnedWatchUp);
        MovePinnedWatchDownCommand = new RelayCommand<DebuggerWatchEntryViewModel?>(MovePinnedWatchDown);
        RemoveWatchExpressionCommand = new RelayCommand(RemoveSelectedWatchExpression, CanRemoveSelectedWatchExpression);
        RefreshDebuggerStateCommand = new AsyncRelayCommand(RefreshSelectedDebuggerFrameAsync, CanResumeDebugger);
        ExportChartCommand = new AsyncRelayCommand(ExportChartAsync, CanExportChart);
        ToggleFileExplorerCommand = new RelayCommand(ToggleFileExplorer);
        OpenSelectedProviderItemCommand = new AsyncRelayCommand(OpenSelectedProviderItemAsync, CanOpenSelectedProviderItem);
        ReloadSelectedProviderCommand = new AsyncRelayCommand(ReloadSelectedProviderAsync, CanReloadSelectedProvider);
    }

    public ObservableCollection<RunspaceTabViewModel> Runspaces { get; } = [];

    public ObservableCollection<DocumentTabViewModel> Documents { get; } = [];

    public ObservableCollection<FileExplorerItemViewModel> FileExplorerItems { get; } = [];

    public ObservableCollection<SnippetDefinition> Snippets { get; } = [];

    public IAsyncRelayCommand RunCommandCommand { get; }

    public IAsyncRelayCommand RunDocumentCommand { get; }

    public IAsyncRelayCommand RunParagraphCommand { get; }

    public IAsyncRelayCommand RunSingleLineCommand { get; }

    public IRelayCommand NewDocumentCommand { get; }

    public IRelayCommand CloseSelectedDocumentCommand { get; }

    public IRelayCommand<DocumentTabViewModel?> CloseDocumentCommand { get; }

    public IAsyncRelayCommand DebugDocumentCommand { get; }

    public IAsyncRelayCommand StartOrContinueDebugCommand { get; }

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

    public IAsyncRelayCommand StepIntoCommand { get; }

    public IAsyncRelayCommand StepOverCommand { get; }

    public IAsyncRelayCommand StepOutCommand { get; }

    public IAsyncRelayCommand EvaluateWatchExpressionCommand { get; }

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

    public IAsyncRelayCommand OpenSelectedProviderItemCommand { get; }

    public IAsyncRelayCommand ReloadSelectedProviderCommand { get; }

    private RunspaceTabViewModel? _selectedRunspace;

    public RunspaceTabViewModel? SelectedRunspace
    {
        get => _selectedRunspace;
        set
        {
            var previousRunspace = _selectedRunspace;
            if (SetProperty(ref _selectedRunspace, value))
            {
                _commandCompletionRefresh?.Cancel();
                if (previousRunspace is not null)
                {
                    ClearCommandSuggestions(previousRunspace);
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
            if (SetProperty(ref _selectedDocument, value))
            {
                OnDebuggerDocumentChanged();
                if (_selectedRunspace is not null)
                {
                    RefreshBreakpointDisplay(_selectedRunspace);
                }

                UpdateCommandStates();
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
        set => SetProperty(ref _isFileExplorerVisible, value);
    }

    private string _workspaceFolderPath = "No folder opened.";
    private long _workspaceOpenRequest;

    public string WorkspaceFolderPath
    {
        get => _workspaceFolderPath;
        set => SetProperty(ref _workspaceFolderPath, value);
    }

    private FileExplorerItemViewModel? _selectedFileExplorerItem;

    public FileExplorerItemViewModel? SelectedFileExplorerItem
    {
        get => _selectedFileExplorerItem;
        set => SetProperty(ref _selectedFileExplorerItem, value);
    }

    public async Task InitializeAsync()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;

        var snippets = await _snippetCatalog.GetSnippetsAsync().ConfigureAwait(false);

        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            foreach (var snippet in snippets)
            {
                Snippets.Add(snippet);
            }
        });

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

        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            var starterDocument = CreateDocumentTab("Workspace.ps1", starterText);
            Documents.Add(starterDocument);
            SelectedDocument = starterDocument;
        });

        await NewRunspaceAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        _isDisposing = true;
        _commandCompletionRefresh?.Cancel();
        foreach (var runspace in Runspaces)
        {
            CancelRichOutputTimer(runspace);
        }
        await _sessionManager.DisposeAsync().ConfigureAwait(false);
    }

    public async Task OpenFolderAsync(string folderPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            return;
        }

        var request = Interlocked.Increment(ref _workspaceOpenRequest);
        IReadOnlyList<WorkspaceFileEntry> entries;
        try
        {
            folderPath = Path.GetFullPath(folderPath);
            entries = await _workspaceFileService.GetEntriesAsync(folderPath, cancellationToken).ConfigureAwait(false);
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
            return;
        }

        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (request != Volatile.Read(ref _workspaceOpenRequest) || cancellationToken.IsCancellationRequested)
            {
                return;
            }

            WorkspaceFolderPath = folderPath;
            IsFileExplorerVisible = true;
            FileExplorerItems.Clear();
            foreach (var entry in entries)
            {
                FileExplorerItems.Add(CreateFileExplorerItem(entry));
            }
            StatusText = $"Opened folder {folderPath}.";
        });
    }

    public async Task OpenDocumentFromPathAsync(string filePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        var existing = Documents.FirstOrDefault(document => PathsEqual(document.SourcePath, filePath));
        if (existing is not null)
        {
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => SelectedDocument = existing);
            return;
        }

        var text = await _workspaceFileService.ReadAllTextAsync(filePath, cancellationToken).ConfigureAwait(false);
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            var alreadyOpened = Documents.FirstOrDefault(document => PathsEqual(document.SourcePath, filePath));
            if (alreadyOpened is not null)
            {
                SelectedDocument = alreadyOpened;
                return;
            }

            var document = CreateDocumentTab(Path.GetFileName(filePath), text, filePath);
            document.IsDirty = false;
            Documents.Add(document);
            SelectedDocument = document;
            StatusText = $"Opened {document.Title}";
        });
    }

    public async Task SaveSelectedDocumentAsync(CancellationToken cancellationToken = default)
    {
        var document = SelectedDocument;
        if (document is null || string.IsNullOrWhiteSpace(document.SourcePath))
        {
            return;
        }

        await SaveDocumentToPathAsync(document, document.SourcePath, cancellationToken).ConfigureAwait(false);
    }

    public Task SaveSelectedDocumentAsAsync(string filePath, CancellationToken cancellationToken = default) =>
        SelectedDocument is { } document ? SaveDocumentAsAsync(document, filePath, cancellationToken) : Task.CompletedTask;

    internal async Task SaveDocumentAsAsync(DocumentTabViewModel document, string filePath, CancellationToken cancellationToken = default)
    {
        if (!Documents.Contains(document) || string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        await SaveDocumentToPathAsync(document, filePath, cancellationToken).ConfigureAwait(false);
    }

    public async Task SaveAllDocumentsAsync(CancellationToken cancellationToken = default)
    {
        var documents = Documents
            .Where(document => document.IsDirty && !string.IsNullOrWhiteSpace(document.SourcePath))
            .ToArray();

        foreach (var document in documents)
        {
            await SaveDocumentToPathAsync(document, document.SourcePath!, cancellationToken).ConfigureAwait(false);
        }

        if (documents.Length > 0)
        {
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                StatusText = $"Saved {documents.Length} document{(documents.Length == 1 ? string.Empty : "s")}.";
            });
        }
    }

    public async Task RevertSelectedDocumentAsync(CancellationToken cancellationToken = default)
    {
        var document = SelectedDocument;
        if (document is null || string.IsNullOrWhiteSpace(document.SourcePath))
        {
            return;
        }

        var text = await _workspaceFileService.ReadAllTextAsync(document.SourcePath, cancellationToken).ConfigureAwait(false);
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            document.LoadPersistedText(text, document.SourcePath);
            StatusText = $"Reverted {document.Title}.";
            RefreshFileExplorerDirtyState();
        });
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
        var title = $"Untitled{_untitledDocumentCounter++}.ps1";
        var document = CreateDocumentTab(title, string.Empty);
        Documents.Add(document);
        SelectedDocument = document;
        StatusText = $"Created {title}";
    }

    private void CloseSelectedDocument()
    {
        CloseDocument(SelectedDocument);
    }

    public void CloseOtherDocuments()
    {
        var selected = SelectedDocument;
        if (selected is null)
        {
            return;
        }

        var others = Documents.Where(document => !ReferenceEquals(document, selected)).ToArray();
        var blocked = others.Where(document => document.IsDirty).ToArray();
        if (blocked.Length > 0)
        {
            StatusText = $"Save {blocked[0].Title} before closing other documents.";
            return;
        }

        foreach (var document in others)
        {
            Documents.Remove(document);
        }

        SelectedDocument = selected;
        StatusText = others.Length == 0
            ? $"Only {selected.Title} is open."
            : $"Closed {others.Length} other document{(others.Length == 1 ? string.Empty : "s")}.";
    }

    private void CloseDocument(DocumentTabViewModel? document)
    {
        if (document is null)
        {
            return;
        }

        if (document.IsDirty)
        {
            StatusText = $"Save {document.Title} before closing it.";
            return;
        }

        var index = Documents.IndexOf(document);
        if (index < 0)
        {
            return;
        }

        var wasSelected = ReferenceEquals(SelectedDocument, document);
        Documents.RemoveAt(index);

        if (Documents.Count == 0)
        {
            CreateNewDocument();
            return;
        }

        if (wasSelected)
        {
            SelectedDocument = Documents[Math.Clamp(index - 1, 0, Documents.Count - 1)];
        }

        StatusText = $"Closed {document.Title}";
    }

    private async Task NewRunspaceAsync()
    {
        var name = $"runspace{Runspaces.Count + 1}";
        var session = await _sessionManager.CreateSessionAsync(name).ConfigureAwait(false);
        var runspace = new RunspaceTabViewModel(name, session);
        runspace.GroupedResultsTreeSource = CreateResultsTreeSource(runspace.VisibleResultColumns, Array.Empty<ResultTreeNodeViewModel>());
        runspace.ProviderTreeSource = CreateProviderTreeSource(runspace.ProviderItems);
        runspace.ChartTypeChanged += (_, _) => RefreshChartVisuals(runspace);
        runspace.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(RunspaceTabViewModel.SelectedOutput))
            {
                UpdateInspectorFromSelection(runspace);
            }
            else if (args.PropertyName == nameof(RunspaceTabViewModel.SelectedDebuggerLocal))
            {
                UpdateInspectorFromDebuggerLocal(runspace);
            }
            else if (args.PropertyName == nameof(RunspaceTabViewModel.SelectedWatchEntry))
            {
                if (runspace.SelectedWatchEntry is not null)
                {
                    if (runspace.EditingWatchEntry is not null && !ReferenceEquals(runspace.EditingWatchEntry, runspace.SelectedWatchEntry))
                    {
                        runspace.EditingWatchEntry = null;
                    }

                    runspace.WatchExpressionInput = runspace.SelectedWatchEntry.Expression;
                }

                UpdateInspectorFromWatchEntry(runspace);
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
                _ = LoadProviderChildrenAsync(runspace);
                UpdateProviderInspector(runspace);
                UpdateCommandStates();
            }
            else if (args.PropertyName == nameof(RunspaceTabViewModel.SelectedProviderChild))
            {
                if (runspace.SelectedProviderChild is not null)
                {
                    runspace.SelectedProvider = runspace.SelectedProviderChild;
                }
            }
            else if (args.PropertyName == nameof(RunspaceTabViewModel.InspectorSearchText))
            {
                RefreshInspectorPresentation(runspace);
            }
            else if (args.PropertyName == nameof(RunspaceTabViewModel.SelectedInspectorEntry))
            {
                UpdateSelectedPropertyFromInspectorEntry(runspace);
            }
            else if (args.PropertyName == nameof(RunspaceTabViewModel.SelectedPropertyNode))
            {
                UpdateSelectedPropertyDetails(runspace);
            }
            else if (args.PropertyName is nameof(RunspaceTabViewModel.IsDebuggerStopped) or nameof(RunspaceTabViewModel.IsBusy))
            {
                if (args.PropertyName == nameof(RunspaceTabViewModel.IsDebuggerStopped))
                {
                    runspace.IsWatchResumePending = false;
                    InvalidateWatchContext(runspace);
                }

                UpdateCommandStates();
            }
            else if (args.PropertyName == nameof(RunspaceTabViewModel.WatchExpressionInput))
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
            else if (args.PropertyName == nameof(RunspaceTabViewModel.SelectedWorkspaceTab) &&
                runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.Chart && ReferenceEquals(SelectedRunspace, runspace))
            {
                PublishRichOutputPresentation(runspace, forceChart: true);
            }
            else if (args.PropertyName is nameof(RunspaceTabViewModel.SelectedResultGrouping)
                or nameof(RunspaceTabViewModel.SelectedResultSortColumn)
                or nameof(RunspaceTabViewModel.IsResultSortDescending))
            {
                if (_resultPresentationSync.Contains(runspace))
                {
                    return;
                }

                RefreshVisibleResultRows(runspace);
            }
        };

        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            var hierarchy = CreateHierarchicalResultsTreeSource(runspace.HierarchicalResultRoots);
            TrackResultSelection(runspace, hierarchy, ResultExplorerMode.Hierarchical);
            runspace.HierarchicalResultsTreeSource = hierarchy;
            Runspaces.Add(runspace);
            SelectedRunspace = runspace;
        });

        await RefreshProvidersAsync().ConfigureAwait(false);
        await RefreshPromptAsync(runspace).ConfigureAwait(false);
        UpdateCommandStates();
    }

    private async Task RunCommandAsync()
    {
        var runspace = SelectedRunspace;
        if (runspace is null)
        {
            return;
        }

        var draft = runspace.CommandText;
        var commandText = draft.Trim();
        if (string.IsNullOrWhiteSpace(commandText))
        {
            return;
        }

        if (runspace.IsDebuggerStopped)
        {
            var stop = runspace.CurrentDebuggerStop;
            var frameIndex = GetSelectedDebuggerFrameIndex(runspace);
            runspace.AddCommandToHistory(commandText);
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                BeginTranscriptCommandBlock(runspace, commandText);
                runspace.StatusText = $"Debugger command: {commandText}";
                StatusText = runspace.StatusText;
            });

            var summary = await runspace.Session.ExecuteDebuggerCommandAsync(
                commandText,
                frameIndex).ConfigureAwait(false);
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                ApplyDebuggerExecutionSummary(runspace, stop, summary, commandText);
                if (runspace.CommandText == draft)
                {
                    runspace.CommandText = string.Empty;
                }
            });
            await RefreshPromptAsync(runspace).ConfigureAwait(false);
            return;
        }

        runspace.AddCommandToHistory(commandText);
        await RunAgainstRunspaceAsync(
            runspace,
            new ExecutionRequest(commandText, ExecutionKind.SingleLine, commandText, null, AddToHistory: true),
            submittedDraft: draft).ConfigureAwait(false);
    }

    private async Task RunDocumentAsync()
    {
        var runspace = SelectedRunspace;
        var document = SelectedDocument;
        if (runspace is null || document is null)
        {
            return;
        }

        await RunAgainstRunspaceAsync(
            runspace,
            new ExecutionRequest(
                document.Text,
                ExecutionKind.Script,
                document.DisplayTitle,
                document.SourcePath,
                AddToHistory: true)).ConfigureAwait(false);
    }

    private async Task RunParagraphAsync()
    {
        var runspace = SelectedRunspace;
        var document = SelectedDocument;
        if (runspace is null || document is null)
        {
            return;
        }

        var paragraph = GetCurrentParagraph(document);
        if (string.IsNullOrWhiteSpace(paragraph))
        {
            return;
        }

        await RunAgainstRunspaceAsync(
            runspace,
            new ExecutionRequest(
                paragraph,
                ExecutionKind.Paragraph,
                $"Paragraph {document.CaretLine}",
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

    private async Task LaunchDebugDocumentAsync(bool stepAtEntry)
    {
        var runspace = SelectedRunspace;
        var document = SelectedDocument;
        if (runspace is null || document is null || (stepAtEntry && runspace.IsBusy))
        {
            return;
        }

        var debugSourcePath = GetExecutableSourcePath(document);
        string? fileTextOverride = null;
        if (string.IsNullOrWhiteSpace(document.SourcePath))
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(debugSourcePath)!);
                await File.WriteAllTextAsync(debugSourcePath, document.Text).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                await ReportArtifactStatusAsync(runspace, $"Cannot prepare the debug script: {error.Message}").ConfigureAwait(false);
                return;
            }
        }
        else if (document.IsDirty)
        {
            fileTextOverride = document.Text;
        }

        var escapedPath = debugSourcePath.Replace("'", "''", StringComparison.Ordinal);
        var invocation = $"& '{escapedPath}'";

        await RunAgainstRunspaceAsync(
            runspace,
            new ExecutionRequest(
                invocation,
                ExecutionKind.File,
                $"Debug {document.DisplayTitle}",
                debugSourcePath,
                AddToHistory: true,
                StartInDebugger: true,
                FileTextOverride: fileTextOverride,
                StepAtEntry: stepAtEntry)).ConfigureAwait(false);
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

    private async Task ParseDocumentAsync()
    {
        var runspace = SelectedRunspace;
        var document = SelectedDocument;
        if (runspace is null || document is null)
        {
            return;
        }

        var issues = await runspace.Session.ParseAsync(document.Text).ConfigureAwait(false);
        var summary = issues.Count switch
        {
            0 => "Parse succeeded.",
            1 => $"1 issue at line {issues[0].Line}, column {issues[0].Column}: {issues[0].Message}",
            _ => $"{issues.Count} issues. First: line {issues[0].Line}, column {issues[0].Column}: {issues[0].Message}"
        };

        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            document.ParseSummary = summary;
            document.ParseIssues.Clear();
            foreach (var issue in issues)
            {
                document.ParseIssues.Add(new ParseIssueViewModel(issue.Message, issue.Line, issue.Column, issue.ExtentText ?? string.Empty));
            }
            StatusText = summary;
        });
    }

    private async Task ToggleBreakpointAsync()
    {
        var runspace = SelectedRunspace;
        var document = SelectedDocument;
        if (runspace is null || document is null)
        {
            return;
        }

        var line = Math.Max(document.CaretLine, 1);
        try
        {
            var sourcePath = runspace.CurrentDebuggerStop is { ScriptPath: var stoppedPath } && IsBreakpointForDocument(document, stoppedPath)
                ? stoppedPath
                : GetExecutableSourcePath(document);
            var breakpoint = await runspace.Session.ToggleLineBreakpointAsync(sourcePath, line).ConfigureAwait(false);
            await PublishBreakpointChangeAsync(runspace, breakpoint is null
                ? $"Breakpoint removed from line {line}."
                : $"Breakpoint set at line {line}.").ConfigureAwait(false);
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

        MoveCaretToLine(document, targetLine);
        StatusText = $"Moved to bookmark on line {targetLine}.";
        return Task.CompletedTask;
    }

    private async Task StopAsync()
    {
        if (SelectedRunspace is { } runspace)
        {
            await LeaveDebuggerStopAsync(runspace, () => runspace.Session.StopAsync()).ConfigureAwait(false);
        }
    }

    private Task TogglePropertyPaneAsync()
    {
        IsPropertyPaneVisible = !IsPropertyPaneVisible;
        StatusText = IsPropertyPaneVisible ? "Property pane shown." : "Property pane hidden.";
        return Task.CompletedTask;
    }

    private async Task RefreshProvidersAsync()
    {
        var runspace = SelectedRunspace;
        if (runspace is null)
        {
            return;
        }

        var drives = await runspace.Session.GetDrivesAsync().ConfigureAwait(false);

        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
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

            runspace.StatusText = $"Loaded {runspace.ProviderItems.Count} provider roots.";
            StatusText = runspace.StatusText;
        });
    }

    private async Task LoadHelpAsync()
    {
        var runspace = SelectedRunspace;
        if (runspace is null || string.IsNullOrWhiteSpace(runspace.HelpQuery))
        {
            return;
        }

        await LoadHelpForQueryAsync(runspace.HelpQuery.Trim(), activateHelpTab: false).ConfigureAwait(false);
    }

    public async Task LoadHelpForQueryAsync(string query, bool activateHelpTab = true)
    {
        var runspace = SelectedRunspace;
        if (runspace is null || string.IsNullOrWhiteSpace(query))
        {
            return;
        }

        try
        {
            var normalizedQuery = query.Trim();
            var help = await _helpContentCache
                .GetOrAddAsync(
                    normalizedQuery,
                    async cancellationToken =>
                    {
                        var localHelp = await runspace.Session.GetHelpAsync(normalizedQuery, cancellationToken).ConfigureAwait(false);
                        return await _onlineHelpEnrichmentService.EnrichAsync(localHelp, cancellationToken).ConfigureAwait(false);
                    })
                .ConfigureAwait(false);

            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                runspace.HelpQuery = normalizedQuery;
                runspace.HelpContent = help;
                runspace.HelpStatusText = help.HasOnlineEnrichment
                    ? $"Loaded help for {help.CommandName} with online examples and prose."
                    : help.IsPartialLocalHelp
                        ? $"Loaded partial local help for {help.CommandName}. Open Web Help for the full reference."
                    : $"Loaded help for {help.CommandName}.";
                if (activateHelpTab)
                {
                    runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Help;
                }

                runspace.StatusText = runspace.HelpStatusText;
                StatusText = runspace.StatusText;
                OpenHelpOnlineCommand.NotifyCanExecuteChanged();
            });
        }
        catch (Exception ex)
        {
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                runspace.HelpQuery = query.Trim();
                runspace.HelpContent = null;
                runspace.HelpStatusText = $"No help topic found for '{query.Trim()}'. {ex.Message}";
                if (activateHelpTab)
                {
                    runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Help;
                }

                runspace.StatusText = runspace.HelpStatusText;
                StatusText = runspace.StatusText;
                OpenHelpOnlineCommand.NotifyCanExecuteChanged();
            });
        }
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
        new(() => RunRegionAsync(hotkeyNumber), CanExecuteAgainstDocument);


    private async Task RunRegionAsync(int hotkeyNumber)
    {
        var runspace = SelectedRunspace;
        var document = SelectedDocument;
        if (runspace is null || document is null)
        {
            return;
        }

        var region = _regionExecutionService.TryGetRegion(document.Text, hotkeyNumber);
        if (region is null)
        {
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                StatusText = $"No #region @{hotkeyNumber} found in {document.DisplayTitle}.";
            });

            return;
        }

        await RunAgainstRunspaceAsync(
            runspace,
            new ExecutionRequest(
                region.ScriptText,
                ExecutionKind.Selection,
                $"Region @{hotkeyNumber}",
                document.SourcePath,
                AddToHistory: true)).ConfigureAwait(false);
    }

    private async Task ResumeDebuggerAsync(DebugResumeActionKind action)
    {
        if (SelectedRunspace is { } runspace)
        {
            await LeaveDebuggerStopAsync(runspace, () => runspace.Session.ResumeDebuggerAsync(action)).ConfigureAwait(false);
        }
    }

    private Task LeaveDebuggerStopAsync(RunspaceTabViewModel runspace, Func<Task> resume) =>
        LeaveWatchDebuggerStopAsync(runspace, async () =>
        {
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (runspace.IsDebuggerStopped)
                {
                    InvalidateCommandSuggestions(runspace);
                }
            });
            await resume().ConfigureAwait(false);
        });

    private void RemoveSelectedWatchExpression()
    {
        var runspace = SelectedRunspace;
        if (runspace?.SelectedWatchEntry is null)
        {
            return;
        }

        RemoveWatchEntry(runspace.SelectedWatchEntry);
    }

    private bool CanRemoveSelectedWatchExpression() =>
        SelectedRunspace?.SelectedWatchEntry is not null;

    private void TogglePinWatchEntry(DebuggerWatchEntryViewModel? watchEntry)
    {
        var runspace = SelectedRunspace;
        if (runspace is null || watchEntry is null)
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
            watchEntry.IsPinned = true;
            watchEntry.PinnedOrder = runspace.PinnedWatchEntries.Count == 0
                ? 0
                : runspace.PinnedWatchEntries.Max(static entry => entry.PinnedOrder) + 1;
            runspace.StatusText = $"Pinned watch: {watchEntry.Expression}";
        }

        SyncPinnedWatchEntries(runspace);
        runspace.SelectedWatchEntry = watchEntry;
        StatusText = runspace.StatusText;
    }

    private void EditWatchEntry(DebuggerWatchEntryViewModel? watchEntry)
    {
        var runspace = SelectedRunspace;
        if (runspace is null || watchEntry is null)
        {
            return;
        }

        runspace.SelectedWatchEntry = watchEntry;
        runspace.EditingWatchEntry = watchEntry;
        runspace.WatchExpressionInput = watchEntry.Expression;
        runspace.StatusText = $"Editing watch: {watchEntry.Expression}";
        StatusText = runspace.StatusText;
    }

    private void RemoveWatchEntry(DebuggerWatchEntryViewModel? watchEntry)
    {
        var runspace = SelectedRunspace;
        if (runspace is null || watchEntry is null)
        {
            return;
        }

        if (ReferenceEquals(runspace.EditingWatchEntry, watchEntry))
        {
            runspace.EditingWatchEntry = null;
        }

        watchEntry.WatchRequestVersion++;
        runspace.WatchEntries.Remove(watchEntry);
        runspace.PinnedWatchEntries.Remove(watchEntry);
        runspace.SelectedWatchEntry = runspace.WatchEntries.FirstOrDefault();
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

        runspace.PinnedWatchEntries.Clear();
        foreach (var entry in orderedPinned)
        {
            runspace.PinnedWatchEntries.Add(entry);
        }

        runspace.NotifyDebuggerWatchStateChanged();
    }

    private DebuggerWatchEntryViewModel ResolveWatchEntryForInput(RunspaceTabViewModel runspace, string expression)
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

        return runspace.WatchEntries.FirstOrDefault(item => string.Equals(item.Expression, expression, StringComparison.Ordinal))
               ?? new DebuggerWatchEntryViewModel(expression);
    }

    private void ApplyDeferredWatchState(RunspaceTabViewModel runspace, DebuggerWatchEntryViewModel watchEntry, string expression)
    {
        if (!runspace.WatchEntries.Contains(watchEntry))
        {
            runspace.WatchEntries.Add(watchEntry);
        }

        watchEntry.WatchRequestVersion++;
        watchEntry.Expression = expression;
        SetDeferredWatchValue(runspace, watchEntry);
        runspace.SelectedWatchEntry = watchEntry;
        runspace.EditingWatchEntry = null;
        SyncPinnedWatchEntries(runspace);
    }

    private static void SetDeferredWatchValue(RunspaceTabViewModel runspace, DebuggerWatchEntryViewModel watchEntry)
    {
        watchEntry.CanEvaluateInDebugger = runspace.IsDebuggerStopped;
        watchEntry.CanEvaluateInRunspace = !runspace.IsDebuggerStopped;
        watchEntry.EvaluationState = DebuggerWatchEvaluationState.Deferred;
        watchEntry.EvaluationSource = DebuggerWatchEvaluationSource.None;
        watchEntry.IsStale = false;
        watchEntry.Status = "Deferred";
        watchEntry.RawValue = null;
        watchEntry.TypeName = string.Empty;
        watchEntry.DisplayValue = "<deferred until next stop or live evaluation>";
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
        watchEntry.EvaluationSource = context.Source;
        watchEntry.FrameDisplay = context.FrameDisplay;
        watchEntry.IsStale = false;
        watchEntry.Status = "Evaluating";
        watchEntry.DisplayValue = "<evaluating...>";
        watchEntry.CanEvaluateInDebugger = runspace.IsDebuggerStopped;
        watchEntry.CanEvaluateInRunspace = !runspace.IsDebuggerStopped;
    }

    private void ApplyWatchResult(
        RunspaceTabViewModel runspace,
        DebuggerWatchEntryViewModel existing,
        DebuggerWatchResult result,
        WatchContext context)
    {
        existing.CanEvaluateInDebugger = runspace.IsDebuggerStopped;
        existing.CanEvaluateInRunspace = !runspace.IsDebuggerStopped;
        if (result.RequiresExplicitEvaluation)
        {
            existing.EvaluationState = DebuggerWatchEvaluationState.ManualOnly;
            existing.EvaluationSource = DebuggerWatchEvaluationSource.None;
            existing.Status = "Manual only";
            existing.RawValue = null;
            existing.TypeName = string.Empty;
            existing.DisplayValue = "<use Refresh to evaluate>";
            existing.LastUpdatedFrame = string.Empty;
            existing.LastUpdatedFrameIndex = -1;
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
        existing.TypeName = DescribeObjectType(existing.RawValue);
        existing.DisplayValue = result.Errors.Count > 0
            ? string.Join(Environment.NewLine, result.Errors)
            : result.OutputObjects.Count == 0
                ? "<no result>"
                : result.DisplayValue;
        existing.FrameDisplay = context.FrameDisplay;
        existing.LastUpdatedFrame = context.FrameDisplay;
        existing.LastUpdatedFrameIndex = context.FrameIndex;
    }

    private async Task RunAgainstRunspaceAsync(RunspaceTabViewModel runspace, ExecutionRequest request, string? submittedDraft = null)
    {
        runspace.LastExecutionScriptText = request.ScriptText;
        var reader = await runspace.Session.ExecuteAsync(request).ConfigureAwait(false);

        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            BeginTranscriptCommandBlock(runspace, request.ScriptText);
            runspace.IsBusy = true;
            runspace.StatusText = $"Running {request.DisplayName ?? request.Kind.ToString()}...";
            StatusText = runspace.StatusText;
            if (submittedDraft is not null && runspace.CommandText == submittedDraft)
            {
                runspace.CommandText = string.Empty;
            }
        });

        _ = Task.Run(() => ConsumeEventsAsync(runspace, reader));
    }

    private async Task ConsumeEventsAsync(RunspaceTabViewModel runspace, ChannelReader<SessionEvent> reader)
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
                    await FlushEventBatchAsync(runspace, batch).ConfigureAwait(false);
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
                    sessionEvent is ExecutionStartedEvent or ExecutionCompletedEvent or DebuggerStoppedEvent or
                        DebuggerResumedEvent or DebuggerCommandCompletedEvent or BreakpointChangedEvent)
                {
                    await FlushEventBatchAsync(runspace, batch).ConfigureAwait(false);
                }
            }
        }

        if (batch.Count > 0)
        {
            await FlushEventBatchAsync(runspace, batch).ConfigureAwait(false);
        }
    }

    private async Task FlushEventBatchAsync(RunspaceTabViewModel runspace, List<SessionEvent> batch)
    {
        if (batch.Count == 0)
        {
            return;
        }

        var pending = batch.ToArray();
        batch.Clear();
        var priority = pending.Any(item => item is ExecutionStartedEvent or ExecutionCompletedEvent or
            DebuggerStoppedEvent or DebuggerResumedEvent or DebuggerCommandCompletedEvent or BreakpointChangedEvent)
            ? Avalonia.Threading.DispatcherPriority.Default
            : Avalonia.Threading.DispatcherPriority.Background;
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => ApplyEventBatch(runspace, pending), priority);
    }

    private void ApplyEventBatch(RunspaceTabViewModel runspace, IReadOnlyList<SessionEvent> sessionEvents)
    {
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
                TrackInspectorTarget(runspace, output.Value);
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

                default:
                    FlushPendingOutputs();
                    ApplyEvent(runspace, sessionEvent, transcriptBuilder);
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

    private void ApplyEvent(RunspaceTabViewModel runspace, SessionEvent sessionEvent, StringBuilder transcriptBuilder)
    {
        switch (sessionEvent)
        {
            case ExecutionStartedEvent started:
                runspace.StatusText = $"Started {started.CommandText}.";
                runspace.ClearProgress();
                ClearResultPresentation(runspace);
                runspace.ClearChart();
                runspace.InspectorTargets.Clear();
                runspace.PropertyTree.Clear();
                CancelInspectorEdits(runspace);
                runspace.InspectorEntries.Clear();
                runspace.SelectedInspectorTarget = null;
                runspace.CurrentInspectorSnapshot = null;
                runspace.CurrentInspectorRawValue = null;
                runspace.InspectorSearchText = string.Empty;
                runspace.InspectorSourceLabel = "No object selected.";
                runspace.InspectorSourceDetailText = string.Empty;
                runspace.InspectorTypeName = string.Empty;
                runspace.InspectorPreviewText = string.Empty;
                runspace.InspectorStatsText = string.Empty;
                runspace.InspectorRawText = string.Empty;
                runspace.SelectedInspectorEntry = null;
                runspace.SelectedPropertyNode = null;
                runspace.SelectedPropertyName = "Select a property node to inspect it.";
                runspace.SelectedPropertyTypeName = string.Empty;
                runspace.SelectedPropertyValue = string.Empty;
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
                break;

            case DebuggerResumedEvent debugResume:
                InvalidateCommandSuggestions(runspace);
                ClearDebuggerSourceStop(runspace);
                runspace.IsDebuggerStopped = false;
                SetWatchEntriesEvaluable(runspace, canEvaluate: false);
                RefreshBreakpointDisplay(runspace);
                runspace.DebugLocation = $"Debugger resumed: {debugResume.Action}.";
                runspace.StatusText = runspace.DebugLocation;
                runspace.DebuggerLocals.Clear();
                runspace.CallStackFrames.Clear();
                runspace.SelectedCallStackFrame = null;
                runspace.SelectedDebuggerLocal = null;
                break;

            case ExecutionCompletedEvent completed:
                if (runspace.CurrentDebuggerStop is not null)
                {
                    InvalidateCommandSuggestions(runspace);
                }

                PublishRichOutputPresentation(runspace, forceChart: true);
                ClearDebuggerSourceStop(runspace);
                runspace.IsBusy = false;
                runspace.IsDebuggerStopped = false;
                SetWatchEntriesEvaluable(runspace, canEvaluate: false);
                RefreshBreakpointDisplay(runspace);
                runspace.StatusText = completed.Summary.WasStopped
                    ? "Execution stopped."
                    : $"Completed with {completed.Summary.OutputObjects.Count} outputs and {completed.Summary.Errors.Count} errors.";
                runspace.ClearProgress();
                runspace.DebuggerLocals.Clear();
                runspace.CallStackFrames.Clear();
                runspace.SelectedCallStackFrame = null;
                runspace.SelectedDebuggerLocal = null;
                _ = RefreshPromptAsync(runspace);
                break;
        }
    }

    private static void SetWatchEntriesEvaluable(RunspaceTabViewModel runspace, bool canEvaluate)
    {
        foreach (var watchEntry in runspace.WatchEntries)
        {
            watchEntry.CanEvaluateInDebugger = canEvaluate;
            watchEntry.CanEvaluateInRunspace = !canEvaluate;
            if (!canEvaluate && watchEntry.EvaluationSource == DebuggerWatchEvaluationSource.DebuggerFrame)
            {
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

    private async Task RefreshPromptAsync(RunspaceTabViewModel runspace)
    {
        if (runspace.IsDebuggerStopped)
        {
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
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
            var promptText = await runspace.Session.GetPromptTextAsync().ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(promptText))
            {
                return;
            }

            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (runspace.IsBusy)
                {
                    return;
                }

                runspace.CurrentPromptText = promptText;
                AppendConsoleLine(runspace, promptText);
                AppendPromptBlock(runspace, promptText);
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

    private void PopulateDebuggerLocals(RunspaceTabViewModel runspace, IReadOnlyList<DebugVariableInfo> locals)
    {
        runspace.DebuggerLocals.Clear();
        runspace.InspectorEntries.Clear();

        foreach (var local in locals)
        {
            runspace.DebuggerLocals.Add(new DebuggerVariableViewModel(local));
            runspace.InspectorEntries.Add(new PropertyEntryViewModel(local.Name, $"{local.TypeName} = {local.DisplayValue}"));
        }

        // Automatic selection must not inspect arbitrary objects or ETS wrappers on every stop.
        // Selecting an object explicitly in Locals still opens it in the Inspector.
        runspace.SelectedDebuggerLocal = runspace.DebuggerLocals.FirstOrDefault(
            static local => !local.VariableInfo.IsTypeOnly && local.RawValue is not PSObject);
        if (runspace.SelectedDebuggerLocal is null)
        {
            runspace.SelectedPropertyNode = null;
            UpdateSelectedPropertyDetails(runspace);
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
        if (runspace.IsDebuggerStopped)
        {
            return;
        }

        runspace.InspectorEntries.Clear();

        if (runspace.SelectedOutput?.RawValue is null)
        {
            runspace.DetailsText = "Select output or break in the debugger to inspect state.";
            return;
        }

        UpdateInspectorFromValue(runspace, runspace.SelectedOutput.RawValue);
    }

    private void UpdateInspectorFromDebuggerLocal(RunspaceTabViewModel runspace)
    {
        if (!runspace.IsDebuggerStopped || runspace.SelectedDebuggerLocal is null)
        {
            return;
        }

        UpdateInspectorFromValue(runspace, runspace.SelectedDebuggerLocal.RawValue ?? runspace.SelectedDebuggerLocal.DisplayValue);
        runspace.InspectorSourceLabel = $"Debugger local {runspace.SelectedDebuggerLocal.Name}";
        if (runspace.SelectedDebuggerLocal.RawValue is not null)
        {
            EnsureInspectorTarget(runspace, runspace.SelectedDebuggerLocal.RawValue, "Debugger local", runspace.SelectedDebuggerLocal.Name);
        }
    }

    private void UpdateInspectorFromWatchEntry(RunspaceTabViewModel runspace)
    {
        if (!runspace.IsDebuggerStopped || runspace.SelectedWatchEntry is not { } entry ||
            entry.EvaluationState == DebuggerWatchEvaluationState.Evaluating)
        {
            return;
        }

        UpdateInspectorFromValue(runspace, entry.RawValue ?? entry.DisplayValue);
        runspace.InspectorSourceLabel = $"Watch {entry.Expression}";
        if (entry.RawValue is not null)
        {
            EnsureInspectorTarget(runspace, entry.RawValue, "Watch", entry.Expression);
        }
    }

    private void UpdateInspectorFromTarget(RunspaceTabViewModel runspace)
    {
        if (runspace.IsDebuggerStopped)
        {
            return;
        }

        if (runspace.SelectedInspectorTarget is null)
        {
            return;
        }

        UpdateInspectorFromValue(runspace, runspace.SelectedInspectorTarget.RawValue);
    }

    private void TrackInspectorTarget(RunspaceTabViewModel runspace, object? rawValue)
    {
        if (rawValue is null)
        {
            return;
        }

        EnsureInspectorTarget(runspace, rawValue, "Output", detailText: null);
    }

    private void EnsureInspectorTarget(
        RunspaceTabViewModel runspace, object rawValue, string sourceKind, string? detailText, bool select = false)
    {
        var existing = runspace.FindInspectorTarget(rawValue);
        if (existing is null)
        {
            var identity = _objectDisplayTextService.DescribeIdentity(rawValue);
            var displayName = $"({runspace.InspectorTargets.Count + 1}) {sourceKind}: {identity}";
            existing = new InspectorTargetViewModel(
                displayName,
                rawValue,
                sourceKind,
                DescribeObjectType(rawValue),
                detailText ?? identity);
            runspace.InspectorTargets.Add(existing);
        }

        if ((select || runspace.SelectedInspectorTarget is null) &&
            !ReferenceEquals(runspace.SelectedInspectorTarget, existing))
        {
            runspace.SelectedInspectorTarget = existing;
            if (runspace.IsDebuggerStopped)
            {
                UpdateInspectorFromValue(runspace, rawValue);
            }
        }
        else if (select && !ReferenceEquals(runspace.CurrentInspectorRawValue, rawValue))
        {
            UpdateInspectorFromTarget(runspace);
        }
    }

    private void UpdateInspectorFromValue(RunspaceTabViewModel runspace, object rawValue)
    {
        var selectedProperty = ReferenceEquals(runspace.CurrentInspectorRawValue, rawValue)
            ? runspace.SelectedInspectorEntry?.Name : null;
        runspace.CurrentInspectorRawValue = rawValue;
        runspace.CurrentInspectorSnapshot = _objectInspectionService.Inspect(rawValue);
        runspace.InspectorTypeName = DescribeInspectorType(rawValue);
        runspace.InspectorPreviewText = runspace.CurrentInspectorSnapshot.DetailsText;
        runspace.InspectorRawText = BuildInspectorRawText(rawValue, runspace.CurrentInspectorSnapshot.DetailsText);
        RefreshInspectorPresentation(runspace, selectedProperty);
    }

    private static PropertyNodeViewModel ToPropertyNodeViewModel(ObjectInspectionNode node) =>
        new(
            node.Name,
            node.TypeName,
            node.DisplayValue,
            node.Children.Select(ToPropertyNodeViewModel).ToArray());

    private static void CancelInspectorEdits(RunspaceTabViewModel runspace)
    {
        foreach (var entry in runspace.InspectorEntries)
        {
            if (entry.IsEditing || entry.IsCommitting)
            {
                entry.CancelEdit();
            }
        }
    }

    private void RefreshInspectorPresentation(RunspaceTabViewModel runspace, string? selectedProperty = null)
    {
        CancelInspectorEdits(runspace);
        runspace.InspectorEntries.Clear();
        runspace.PropertyTree.Clear();

        var snapshot = runspace.CurrentInspectorSnapshot;
        if (snapshot is null)
        {
            runspace.InspectorSourceLabel = "No object selected.";
            runspace.InspectorSourceDetailText = string.Empty;
            runspace.InspectorTypeName = string.Empty;
            runspace.InspectorPreviewText = string.Empty;
            runspace.InspectorStatsText = string.Empty;
            runspace.InspectorRawText = string.Empty;
            runspace.SelectedInspectorEntry = null;
            runspace.SelectedPropertyNode = null;
            UpdateSelectedPropertyDetails(runspace);
            return;
        }

        var filter = runspace.InspectorSearchText.Trim();

        foreach (var entry in BuildInspectorEntries(runspace, filter))
        {
            runspace.InspectorEntries.Add(entry);
        }

        foreach (var node in snapshot.Tree.Select(node => ToFilteredPropertyNodeViewModel(node, filter)).Where(static node => node is not null))
        {
            runspace.PropertyTree.Add(node!);
        }

        ApplyInspectorSourceMetadata(runspace);
        runspace.DetailsText = snapshot.DetailsText;
        runspace.InspectorStatsText = $"{runspace.InspectorEntries.Count} summary entries • {CountPropertyNodes(runspace.PropertyTree)} tree nodes";

        if (runspace.SelectedInspectorEntry is null || !runspace.InspectorEntries.Contains(runspace.SelectedInspectorEntry))
        {
            runspace.SelectedInspectorEntry = runspace.InspectorEntries.FirstOrDefault(item => item.Name == selectedProperty)
                ?? runspace.InspectorEntries.FirstOrDefault();
        }

        var selectedNode = runspace.SelectedPropertyNode;
        if (selectedNode is null || !ContainsNode(runspace.PropertyTree, selectedNode))
        {
            runspace.SelectedPropertyNode = runspace.PropertyTree.FirstOrDefault();
        }

        UpdateSelectedPropertyDetails(runspace);
    }

    private static bool MatchesInspectorFilter(string filter, params string?[] values)
    {
        if (string.IsNullOrWhiteSpace(filter))
        {
            return true;
        }

        return values.Any(value => value?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true);
    }

    private IEnumerable<PropertyEntryViewModel> BuildInspectorEntries(RunspaceTabViewModel runspace, string filter)
    {
        var rawValue = runspace.CurrentInspectorRawValue;
        if (rawValue is null)
        {
            yield break;
        }

        var psObject = PSObject.AsPSObject(rawValue);
        foreach (var property in psObject.Properties
                     .Where(static property => property is not null && property.IsGettable))
        {
            object? propertyValue;
            string displayValue;
            var readSucceeded = true;

            try
            {
                propertyValue = property.Value;
                displayValue = FormatInspectorPropertyValue(propertyValue);
            }
            catch (Exception exception)
            {
                readSucceeded = false;
                propertyValue = null;
                displayValue = $"<error: {exception.Message}>";
            }

            var type = ResolveInspectorPropertyType(psObject, property, propertyValue);
            var typeName = type?.Name ?? property.TypeNameOfValue ?? string.Empty;

            if (!MatchesInspectorFilter(filter, property.Name, displayValue, typeName))
            {
                continue;
            }

            var isEditable = readSucceeded && property.IsSettable && IsSupportedInspectorEditType(type);
            var enumOptions = type is not null && ResolveUnderlyingInspectorType(type)?.IsEnum == true
                ? Enum.GetNames(ResolveUnderlyingInspectorType(type)!)
                : null;

            PropertyEntryViewModel? entry = null;
            bool IsCurrentEntry() => ReferenceEquals(SelectedRunspace, runspace) &&
                ReferenceEquals(runspace.CurrentInspectorRawValue, rawValue) &&
                entry is not null && runspace.InspectorEntries.Contains(entry);

            Func<object?, CancellationToken, Task>? commit = null;
            Action? refresh = null;
            if (isEditable)
            {
                var propertyName = property.Name;
                commit = (value, cancellationToken) =>
                {
                    if (!IsCurrentEntry())
                    {
                        throw new InvalidOperationException("The selected property has changed.");
                    }

                    return runspace.Session.SetInspectablePropertyAsync(rawValue, propertyName, value, cancellationToken);
                };
                refresh = () =>
                {
                    if (!IsCurrentEntry())
                    {
                        return;
                    }

                    try
                    {
                        UpdateInspectorFromValue(runspace, rawValue);
                        runspace.CachedResultProjection = null;
                    }
                    catch (Exception exception)
                    {
                        StatusText = $"Value saved, but Properties could not refresh: {exception.Message}";
                    }
                };
            }

            entry = new PropertyEntryViewModel(
                property.Name,
                displayValue,
                typeName,
                isEditable,
                type,
                enumOptions,
                commit,
                refresh);

            if (readSucceeded)
            {
                entry.UpdateCurrentValue(propertyValue);
            }
            yield return entry;
        }
    }

    private static Type? ResolveInspectorPropertyType(PSObject target, PSPropertyInfo property, object? value)
    {
        if (property is PSProperty && property.IsSettable && target.BaseObject is { } baseObject)
        {
            var declared = baseObject.GetType().GetProperties()
                .FirstOrDefault(member => member.Name == property.Name && member.GetSetMethod() is not null &&
                    member.GetIndexParameters().Length == 0)?.PropertyType;
            if (declared is not null && declared != typeof(object))
            {
                return declared;
            }
        }

        return value?.GetType();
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

    private static string FormatInspectorPropertyValue(object? value) =>
        value switch
        {
            null => string.Empty,
            bool boolValue => boolValue ? "True" : "False",
            IFormattable formattable => formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty
        };

    private static PropertyNodeViewModel? ToFilteredPropertyNodeViewModel(ObjectInspectionNode node, string filter)
    {
        var children = node.Children
            .Select(child => ToFilteredPropertyNodeViewModel(child, filter))
            .Where(static child => child is not null)
            .Select(static child => child!)
            .ToArray();

        if (!MatchesInspectorFilter(filter, node.Name, node.TypeName, node.DisplayValue) && children.Length == 0)
        {
            return null;
        }

        return new PropertyNodeViewModel(node.Name, node.TypeName, node.DisplayValue, children);
    }

    private static bool ContainsNode(IEnumerable<PropertyNodeViewModel> nodes, PropertyNodeViewModel selectedNode)
    {
        foreach (var node in nodes)
        {
            if (ReferenceEquals(node, selectedNode))
            {
                return true;
            }

            if (ContainsNode(node.Children, selectedNode))
            {
                return true;
            }
        }

        return false;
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
        nodes.Sum(node => 1 + CountPropertyNodes(node.Children));

    private void ApplyInspectorSourceMetadata(RunspaceTabViewModel runspace)
    {
        var selectedTarget = runspace.SelectedInspectorTarget;
        if (selectedTarget is not null && ReferenceEquals(selectedTarget.RawValue, runspace.CurrentInspectorRawValue))
        {
            runspace.InspectorSourceLabel = selectedTarget.SourceKind;
            runspace.InspectorSourceDetailText = selectedTarget.DetailText;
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
            var typeNames = psObject.TypeNames;
            var powerShellType = typeNames.FirstOrDefault(static name => !string.IsNullOrWhiteSpace(name));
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

    private static string BuildInspectorRawText(object rawValue, string fallbackText)
    {
        if (rawValue is XmlNode xmlNode)
        {
            return xmlNode.OuterXml;
        }

        if (rawValue is System.Management.Automation.PSObject psObject &&
            psObject.BaseObject is XmlNode psXmlNode)
        {
            return psXmlNode.OuterXml;
        }

        return fallbackText;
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
        if (runspace.SelectedPropertyNode is null)
        {
            runspace.SelectedPropertyName = "Select a property node to inspect it.";
            runspace.SelectedPropertyTypeName = string.Empty;
            runspace.SelectedPropertyValue = string.Empty;
            return;
        }

        runspace.SelectedPropertyName = runspace.SelectedPropertyNode.Name;
        runspace.SelectedPropertyTypeName = runspace.SelectedPropertyNode.TypeName;
        runspace.SelectedPropertyValue = runspace.SelectedPropertyNode.DisplayValue;
    }

    private void UpdateSelectedPropertyFromInspectorEntry(RunspaceTabViewModel runspace)
    {
        if (runspace.SelectedInspectorEntry is null)
        {
            return;
        }

        var matchingNode = FindPropertyNode(
            runspace.PropertyTree,
            runspace.SelectedInspectorEntry.Name,
            runspace.SelectedInspectorEntry.Value);

        if (matchingNode is not null)
        {
            runspace.SelectedPropertyNode = matchingNode;
            return;
        }

        runspace.SelectedPropertyName = runspace.SelectedInspectorEntry.Name;
        runspace.SelectedPropertyTypeName = string.Empty;
        runspace.SelectedPropertyValue = runspace.SelectedInspectorEntry.Value;
    }

    private static PropertyNodeViewModel? FindPropertyNode(IEnumerable<PropertyNodeViewModel> nodes, string name, string? value = null)
    {
        foreach (var node in nodes)
        {
            if (string.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase) &&
                (string.IsNullOrWhiteSpace(value) || node.DisplayValue.Contains(value, StringComparison.OrdinalIgnoreCase)))
            {
                return node;
            }

            var childMatch = FindPropertyNode(node.Children, name, value);
            if (childMatch is not null)
            {
                return childMatch;
            }
        }

        return null;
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
        DebugDocumentCommand.NotifyCanExecuteChanged();
        StartOrContinueDebugCommand.NotifyCanExecuteChanged();
        ParseDocumentCommand.NotifyCanExecuteChanged();
        ToggleBreakpointCommand.NotifyCanExecuteChanged();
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
        StepIntoCommand.NotifyCanExecuteChanged();
        StepOverCommand.NotifyCanExecuteChanged();
        StepOutCommand.NotifyCanExecuteChanged();
        EvaluateWatchExpressionCommand.NotifyCanExecuteChanged();
        EvaluateWatchNowCommand.NotifyCanExecuteChanged();
        RemoveWatchExpressionCommand.NotifyCanExecuteChanged();
        RefreshDebuggerStateCommand.NotifyCanExecuteChanged();
        ExportChartCommand.NotifyCanExecuteChanged();
        OpenSelectedProviderItemCommand.NotifyCanExecuteChanged();
        ReloadSelectedProviderCommand.NotifyCanExecuteChanged();
    }

    private bool CanExecuteAgainstRunspace() => SelectedRunspace is not null;

    private bool CanExecuteAgainstDocument() => SelectedRunspace is not null && SelectedDocument is not null;

    private bool CanCloseSelectedDocument() => SelectedDocument is not null;

    private bool CanStartOrContinueDebug() =>
        SelectedRunspace is not null &&
        (SelectedRunspace.IsDebuggerStopped || SelectedDocument is not null);

    private bool CanAddOrUpdateWatchExpression() =>
        SelectedRunspace is not null &&
        !string.IsNullOrWhiteSpace(SelectedRunspace.WatchExpressionInput);

    private bool CanEvaluateWatchNow() =>
        SelectedRunspace is not null &&
        !SelectedRunspace.IsDebuggerStopped &&
        (!string.IsNullOrWhiteSpace(SelectedRunspace.WatchExpressionInput) || SelectedRunspace.SelectedWatchEntry is not null);

    private bool CanResumeDebugger() => SelectedRunspace?.IsDebuggerStopped == true;

    private bool CanStepInto() => CanResumeDebugger() ||
        (SelectedRunspace is { IsBusy: false } && SelectedDocument is not null);

    private bool CanNavigateBookmarks() => SelectedDocument?.BookmarkLines.Count > 0;

    private bool CanOpenHelpOnline() => !string.IsNullOrWhiteSpace(SelectedRunspace?.HelpContent?.OnlineHelpUri);

    private bool CanOpenHtmlPreview() => SelectedRunspace?.HtmlDocumentUri is not null;

    private bool CanExportChart() => SelectedRunspace?.ChartBars.Count > 0;

    private bool CanOpenSelectedProviderItem() => SelectedRunspace?.SelectedProvider?.CanOpenInEditor == true;

    private bool CanReloadSelectedProvider() => SelectedRunspace?.SelectedProvider is not null;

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
            (runspace.IsDebuggerStopped && (runspace.IsWatchResumePending || GetSelectedDebuggerFrameIndex(runspace) != 0)))
        {
            return null;
        }

        var suggestion = runspace.SelectedCommandSuggestion;
        if (suggestion is null || !runspace.CommandSuggestions.Contains(suggestion))
        {
            suggestion = runspace.CommandSuggestions.FirstOrDefault();
        }

        if (suggestion is null)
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
            : runspace.Session.CompleteAsync(text, caretIndex, cancellationToken);
    }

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

    private static string GetCurrentParagraph(DocumentTabViewModel document)
    {
        var lines = NormalizeLines(document.Text);
        if (lines.Count == 0)
        {
            return string.Empty;
        }

        var lineIndex = Math.Clamp(document.CaretLine - 1, 0, lines.Count - 1);
        var start = lineIndex;
        var end = lineIndex;

        while (start > 0 && !string.IsNullOrWhiteSpace(lines[start - 1]))
        {
            start--;
        }

        while (end < lines.Count - 1 && !string.IsNullOrWhiteSpace(lines[end + 1]))
        {
            end++;
        }

        return string.Join(Environment.NewLine, lines.Skip(start).Take(end - start + 1));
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
            entry.RawValue);
        item.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ProviderItemViewModel.IsExpanded) && item.IsExpanded)
            {
                _ = LoadProviderChildrenAsync(owningRunspace, item);
            }
        };

        return item;
    }

    private DocumentTabViewModel CreateDocumentTab(string title, string text, string? sourcePath = null)
    {
        var document = new DocumentTabViewModel(title, text, sourcePath);
        document.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(DocumentTabViewModel.IsDirty) or nameof(DocumentTabViewModel.SourcePath))
            {
                RefreshFileExplorerDirtyState();
            }
        };

        return document;
    }

    private FileExplorerItemViewModel CreateFileExplorerItem(WorkspaceFileEntry entry)
    {
        var item = new FileExplorerItemViewModel(entry.Name, entry.FullPath, entry.IsDirectory, entry.HasChildren);
        item.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(FileExplorerItemViewModel.IsExpanded) && item.IsExpanded)
            {
                _ = EnsureFileExplorerChildrenLoadedAsync(item);
            }
        };

        item.IsDirty = IsDocumentDirty(item.FullPath);
        return item;
    }

    private async Task EnsureFileExplorerChildrenLoadedAsync(FileExplorerItemViewModel item, CancellationToken cancellationToken = default)
    {
        if (!item.IsDirectory || item.LoadState is FileExplorerLoadState.Loading or FileExplorerLoadState.Loaded or FileExplorerLoadState.Empty)
        {
            return;
        }

        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            item.LoadErrorText = null;
            item.LoadState = FileExplorerLoadState.Loading;
            item.Children.Clear();
            item.Children.Add(FileExplorerItemViewModel.CreatePlaceholder("<loading>"));
        });

        try
        {
            var entries = await _workspaceFileService.GetEntriesAsync(item.FullPath, cancellationToken).ConfigureAwait(false);
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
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
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                item.LoadState = item.ChildrenLoaded ? item.LoadState : FileExplorerLoadState.NotLoaded;
                item.Children.Clear();
                if (item.IsDirectory && item.HasChildren && !item.ChildrenLoaded)
                {
                    item.Children.Add(FileExplorerItemViewModel.CreatePlaceholder("<loading>"));
                }
            });
        }
        catch (Exception ex)
        {
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                item.Children.Clear();
                item.Children.Add(FileExplorerItemViewModel.CreatePlaceholder("<failed to load>"));
                item.ChildrenLoaded = false;
                item.LoadState = FileExplorerLoadState.Error;
                item.LoadErrorText = ex.Message;
            });
        }
    }

    public async Task ActivateFileExplorerItemAsync(FileExplorerItemViewModel item)
    {
        if (item.IsPlaceholder)
        {
            return;
        }

        if (item.IsDirectory)
        {
            if (item.HasChildren)
            {
                // The IsExpanded subscription owns lazy loading for every disclosure gesture.
                item.IsExpanded = !item.IsExpanded;
            }

            return;
        }

        try
        {
            await OpenDocumentFromPathAsync(item.FullPath).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
                StatusText = $"Could not open {item.Name}: {ex.Message}");
        }
    }

    private async Task SaveDocumentToPathAsync(DocumentTabViewModel document, string filePath, CancellationToken cancellationToken)
    {
        var savedText = document.Text;
        await _workspaceFileService.WriteAllTextAsync(filePath, savedText, cancellationToken).ConfigureAwait(false);
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            document.SourcePath = filePath;
            document.Title = Path.GetFileName(filePath);
            document.IsDirty = document.Text != savedText;
            StatusText = $"Saved {document.Title}";
            AddSavedFileToExplorer(filePath);
            RefreshFileExplorerDirtyState();
        });
    }

    private void AddSavedFileToExplorer(string filePath)
    {
        if (!Path.IsPathFullyQualified(WorkspaceFolderPath) || !Path.IsPathFullyQualified(filePath))
        {
            return;
        }

        var relative = Path.GetRelativePath(WorkspaceFolderPath, filePath);
        if (Path.IsPathRooted(relative))
        {
            return;
        }

        var segments = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments[0] is ".." or ".")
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
        if (ReferenceEquals(runspace, SelectedRunspace))
        {
            _ = RefreshCommandSuggestionsAsync(runspace, debounce: true);
        }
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
        if (isStopped)
        {
            // SDK completion can invoke custom completers or dynamic parameters. Never do it on typing at a stop.
            if (debounce || stop is null || runspace.IsWatchResumePending)
            {
                return;
            }

            if (GetSelectedDebuggerFrameIndex(runspace) != 0)
            {
                runspace.StatusText = "Completion is unavailable for caller frames. Select the top (stopped) frame.";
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
            }

            var completions = stop is null
                ? await runspace.Session.CompleteAsync(text, cursor, refresh.Token)
                : await runspace.Session.CompletePausedDebuggerAsync(stop, text, cursor, refresh.Token);
            if (refresh.IsCancellationRequested || !ReferenceEquals(SelectedRunspace, runspace) ||
                !ReferenceEquals(runspace.CurrentDebuggerStop, stop) || runspace.IsDebuggerStopped != isStopped ||
                (isStopped && runspace.IsWatchResumePending) ||
                runspace.CommandText != text || runspace.CommandCaretIndex != caret)
            {
                return;
            }

            foreach (var completion in completions)
            {
                runspace.CommandSuggestions.Add(new CompletionSuggestionViewModel(completion));
            }

            runspace.SelectedCommandSuggestion = runspace.CommandSuggestions.FirstOrDefault();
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
            runspace.CommandSuggestions.Clear();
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
        if (runspace is null || provider is null || string.IsNullOrWhiteSpace(provider.DisplayPath))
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
        if (provider is null || string.IsNullOrWhiteSpace(provider.DisplayPath) || provider.IsLoading)
        {
            return;
        }

        if (provider.HasLoadedChildren && provider.LoadState is not ProviderLoadState.Error)
        {
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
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
            });
            return;
        }

        var requestVersion = await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            provider.LoadRequestVersion++;
            provider.LoadErrorText = string.Empty;
            provider.LoadState = ProviderLoadState.Loading;
            runspace.ProviderChildrenStatusText = provider.LoadStateText;
            runspace.ProviderSummaryText = BuildProviderSummary(provider);
            runspace.ProviderSelectionDetailText = BuildProviderSelectionDetail(provider);
            runspace.ProviderActionSummaryText = "Loading provider children...";
            if (ReferenceEquals(runspace.SelectedProvider, provider))
            {
                runspace.ProviderChildren.Clear();
            }

            return provider.LoadRequestVersion;
        });

        try
        {
            var children = await runspace.Session.GetChildrenAsync(provider.DisplayPath).ConfigureAwait(false);

            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (provider.LoadRequestVersion != requestVersion)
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
                if (provider.LoadRequestVersion != requestVersion)
                {
                    return;
                }

                provider.Children.Clear();
                provider.HasLoadedChildren = false;
                provider.LoadErrorText = exception.Message;
                provider.LoadState = ProviderLoadState.Error;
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
            return;
        }

        UpdateInspectorFromValue(runspace, runspace.SelectedProvider.RawValue ?? runspace.SelectedProvider);
        runspace.DetailsText = runspace.SelectedProvider.DisplayPath;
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
        EnsureInspectorTarget(
            runspace,
            runspace.SelectedProvider.RawValue ?? runspace.SelectedProvider,
            "Provider",
            _objectDisplayTextService.DescribeIdentity(runspace.SelectedProvider.RawValue ?? runspace.SelectedProvider));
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

    private static void RebuildResultGroups(RunspaceTabViewModel runspace, IReadOnlyList<ResultTableRow> rows)
    {
        runspace.ResultGroups.Clear();

        if (string.Equals(runspace.SelectedResultGrouping, RunspaceTabViewModel.NoResultGrouping, StringComparison.Ordinal))
        {
            return;
        }

        var groups = rows
            .GroupBy(row => GetGroupKey(runspace.SelectedResultGrouping, row), StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase);

        foreach (var group in groups)
        {
            var viewModel = new ResultGroupViewModel(group.Key);
            foreach (var item in group)
            {
                viewModel.Items.Add(item.Source);
            }

            runspace.ResultGroups.Add(viewModel);
        }
    }

    private void RefreshVisibleResultRows(RunspaceTabViewModel runspace)
    {
        var projection = runspace.CachedResultProjection;
        var knownRows = projection?.Rows.Count ?? 0;
        if (projection is null || knownRows != runspace.ResultRows.Count)
        {
            projection = _resultTableProjectionService.Append(projection, runspace.ResultRows.Skip(knownRows));
            runspace.CachedResultProjection = projection;
        }
        runspace.ResultsPresentationDirty = false;
        EnsureResultPresentationOptions(runspace, projection);
        RebuildResultGroups(runspace, projection.Rows);

        ReplaceCollection(runspace.VisibleResultColumns, projection.Columns);
        var rows = ApplyResultSort(runspace, projection.Rows).ToArray();

        runspace.VisibleResultRows.Clear();
        foreach (var item in rows)
        {
            runspace.VisibleResultRows.Add(item);
        }

        RefreshGroupedResultsTree(runspace, rows);
        AppendHierarchicalResults(runspace);
        ApplyActiveResultSelection(runspace, inspect: false);
    }

    private void UpdateResultPresentationSummary(RunspaceTabViewModel runspace)
    {
        var totalCount = runspace.ResultRows.Count;
        var visibleCount = runspace.VisibleResultRows.Count;
        var groupCount = runspace.ResultGroups.Count;
        var groupLabel = runspace.SelectedResultGroup?.Name;

        if (runspace.IsHierarchicalResultsMode)
        {
            runspace.ResultSummaryText = $"{totalCount} output row{(totalCount == 1 ? string.Empty : "s")}. Hierarchical.";
        }
        else if (runspace.SelectedResultGrouping == RunspaceTabViewModel.NoResultGrouping)
        {
            runspace.ResultSummaryText = $"{visibleCount} row{(visibleCount == 1 ? string.Empty : "s")} visible. Ungrouped.";
        }
        else
        {
            var groupingLabel = $"Grouped by {runspace.SelectedResultGrouping.Trim('(', ')')}";
            runspace.ResultSummaryText = string.IsNullOrWhiteSpace(groupLabel) || runspace.SelectedResultRow is not null
                ? $"{totalCount} row{(totalCount == 1 ? string.Empty : "s")} across {groupCount} group{(groupCount == 1 ? string.Empty : "s")}. {groupingLabel}."
                : $"Selected group '{groupLabel}' with {runspace.SelectedResultGroup?.Items.Count ?? 0} item{((runspace.SelectedResultGroup?.Items.Count ?? 0) == 1 ? string.Empty : "s")} from {totalCount} total. {groupingLabel}.";
        }

        if (runspace.SelectedResultExplorerMode == ResultExplorerMode.Hierarchical)
        {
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
            $"Selected {_objectDisplayTextService.DescribeIdentity(runspace.SelectedResultRow.Source)} ({DescribeObjectType(runspace.SelectedResultRow.Source)}).";
    }

    private void RefreshChartProjection(RunspaceTabViewModel runspace)
    {
        var projection = _chartProjectionService.Project(runspace.ResultRows);
        runspace.CurrentChartProjection = projection;

        var activeSeries = projection.Series.FirstOrDefault();

        runspace.ChartBars.Clear();
        foreach (var point in activeSeries?.Points ?? Array.Empty<ChartPointProjection>())
        {
            runspace.ChartBars.Add(new ChartBarPoint(
                point.Label,
                point.Y,
                point.DisplayValue,
                projection.Total == 0 ? 0 : (point.Y / projection.Total) * 100d));
        }

        runspace.ChartTitle = projection.Title;
        runspace.ChartMaximum = projection.Series.Count == 0
            ? 1
            : Math.Max(1, projection.Maximum);
        runspace.ChartPointCount = projection.Series.Sum(static item => item.Points.Count);
        runspace.ChartTotal = projection.Total;
        runspace.ChartAverage = projection.Average;
        runspace.ChartMinimum = projection.Minimum;
        runspace.ChartSummaryText = projection.Series.Count == 0
            ? "Chart projection will appear when numeric output is available."
            : $"Projected {projection.Series.Count} series across {runspace.ChartPointCount} points. Max {projection.Maximum:0.###}, Avg {projection.Average:0.###}.";
        runspace.ChartExportStatus = projection.Series.Count == 0
            ? "Export chart data to CSV."
            : "Chart data ready to export.";

        SyncChartTypeOptions(runspace, projection);
        RefreshChartVisuals(runspace);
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
                    .Append(point.X.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)).Append(',')
                    .Append(point.Y.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)).Append(',')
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

    private static void SyncChartTypeOptions(RunspaceTabViewModel runspace, ChartProjection projection)
    {
        var optionNames = projection.SupportedKinds
            .Select(static kind => kind.ToString())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        runspace.ChartTypeOptions.Clear();
        foreach (var option in optionNames)
        {
            runspace.ChartTypeOptions.Add(option);
        }

        if (optionNames.Length == 0)
        {
            runspace.SelectedChartType = nameof(ChartKind.Column);
            return;
        }

        if (!optionNames.Contains(runspace.SelectedChartType, StringComparer.Ordinal))
        {
            runspace.SelectedChartType = optionNames[0];
        }
    }

    private static void RefreshChartVisuals(RunspaceTabViewModel runspace)
    {
        var projection = runspace.CurrentChartProjection;
        if (projection is null || !projection.HasData)
        {
            runspace.ChartSeries = Array.Empty<ISeries>();
            runspace.ChartCartesianSeries = Array.Empty<ISeries>();
            runspace.ChartPieSeries = Array.Empty<ISeries>();
            runspace.ChartXAxes = Array.Empty<Axis>();
            runspace.ChartYAxes = Array.Empty<Axis>();
            return;
        }

        var selectedKind = Enum.TryParse<ChartKind>(runspace.SelectedChartType, true, out var parsedKind)
            ? parsedKind
            : projection.SupportedKinds.FirstOrDefault();

        var activeSeries = selectedKind switch
        {
            ChartKind.Line => BuildLineSeries(projection, filled: false),
            ChartKind.Area => BuildLineSeries(projection, filled: true),
            ChartKind.Pie => BuildPieSeries(projection, donut: false),
            ChartKind.Donut => BuildPieSeries(projection, donut: true),
            ChartKind.Scatter => BuildScatterSeries(projection),
            _ => BuildColumnSeries(projection)
        };
        runspace.ChartSeries = activeSeries;

        if (selectedKind == ChartKind.Pie || selectedKind == ChartKind.Donut)
        {
            runspace.ChartCartesianSeries = Array.Empty<ISeries>();
            runspace.ChartPieSeries = activeSeries;
            runspace.ChartXAxes = Array.Empty<Axis>();
            runspace.ChartYAxes = Array.Empty<Axis>();
            return;
        }

        runspace.ChartCartesianSeries = activeSeries;
        runspace.ChartPieSeries = Array.Empty<ISeries>();

        if (selectedKind == ChartKind.Scatter && projection.UsesScatterCoordinates)
        {
            runspace.ChartXAxes = [new Axis { Name = "X" }];
        }
        else
        {
            var labels = projection.Series.FirstOrDefault()?.Points.Select(static point => point.Label).ToArray() ?? [];
            runspace.ChartXAxes = [new Axis { Labels = labels }];
        }

        runspace.ChartYAxes = [new Axis { Name = "Value" }];
    }

    private static ISeries[] BuildColumnSeries(ChartProjection projection) =>
        projection.Series
            .Select(series => new ColumnSeries<double>
            {
                Name = series.Name,
                Values = series.Points.Select(static point => point.Y).ToArray(),
                MaxBarWidth = 32
            })
            .Cast<ISeries>()
            .ToArray();

    private static ISeries[] BuildLineSeries(ChartProjection projection, bool filled) =>
        projection.Series
            .Select(series => new LineSeries<double>
            {
                Name = series.Name,
                Values = series.Points.Select(static point => point.Y).ToArray(),
                Fill = filled ? new SolidColorPaint(new SKColor(37, 99, 235, 80)) : null,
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
                Values = series.Points.Select(static point => new ObservablePoint(point.X, point.Y)).ToArray(),
                GeometrySize = 10
            })
            .Cast<ISeries>()
            .ToArray();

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
                    firstColumn,
                    node => node.GetCell(firstColumn, firstColumn),
                    width: new GridLength(1.45, GridUnitType.Star),
                    options: new TextColumnOptions<ResultTreeNodeViewModel>
                    {
                        IsTextSearchEnabled = true,
                        MinWidth = new GridLength(156)
                    }),
                node => node.Children));

        foreach (var column in columnNames.Skip(1))
        {
            source.Columns.Add(
                new TextColumn<ResultTreeNodeViewModel, string>(
                    column,
                    node => node.GetCell(column, firstColumn),
                    width: new GridLength(1, GridUnitType.Star),
                    options: new TextColumnOptions<ResultTreeNodeViewModel>
                    {
                        IsTextSearchEnabled = true,
                        MinWidth = new GridLength(96)
                    }));
        }

        return source;
    }

    private static HierarchicalTreeDataGridSource<HierarchicalResultNodeViewModel> CreateHierarchicalResultsTreeSource(
        IEnumerable<HierarchicalResultNodeViewModel> nodes)
    {
        var source = new HierarchicalTreeDataGridSource<HierarchicalResultNodeViewModel>(nodes);
        source.Columns.Add(
            new HierarchicalExpanderColumn<HierarchicalResultNodeViewModel>(
                new TextColumn<HierarchicalResultNodeViewModel, string>(
                    "Index",
                    node => node.Name,
                    width: new GridLength(0.8, GridUnitType.Star),
                    options: new TextColumnOptions<HierarchicalResultNodeViewModel>
                    {
                        IsTextSearchEnabled = true,
                        MinWidth = new GridLength(110)
                    }),
                node => node.Children));
        source.Columns.Add(
            new TextColumn<HierarchicalResultNodeViewModel, string>(
                "Class",
                node => node.TypeName,
                width: new GridLength(1, GridUnitType.Star),
                options: new TextColumnOptions<HierarchicalResultNodeViewModel>
                {
                    IsTextSearchEnabled = true,
                    MinWidth = new GridLength(126)
                }));
        source.Columns.Add(
            new TextColumn<HierarchicalResultNodeViewModel, string>(
                "Contents",
                node => node.Contents,
                width: new GridLength(1.5, GridUnitType.Star),
                options: new TextColumnOptions<HierarchicalResultNodeViewModel>
                {
                    IsTextSearchEnabled = true,
                    MinWidth = new GridLength(180)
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

    private IEnumerable<ResultTreeNodeViewModel> BuildResultTreeNodes(
        RunspaceTabViewModel runspace,
        IReadOnlyList<ResultTableRow> sortedRows)
    {
        var columnNames = runspace.VisibleResultColumns.ToArray();
        var firstColumn = columnNames.FirstOrDefault() ?? "Result";

        if (string.Equals(runspace.SelectedResultGrouping, RunspaceTabViewModel.NoResultGrouping, StringComparison.Ordinal))
        {
            return sortedRows.Select(row => new ResultTreeNodeViewModel(GetPrimaryResultLabel(row, firstColumn), row));
        }

        return sortedRows
            .GroupBy(row => GetGroupKey(runspace.SelectedResultGrouping, row), StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => new ResultTreeNodeViewModel(
                $"{runspace.SelectedResultGrouping.Trim('(', ')')} : {group.Key} ({group.Count()} item{(group.Count() == 1 ? string.Empty : "s")})",
                groupKey: group.Key,
                children: group.Select(row => new ResultTreeNodeViewModel(GetPrimaryResultLabel(row, firstColumn), row))));
    }

    private HierarchicalResultNodeViewModel BuildHierarchicalResultTreeNode(
        string name,
        object? value,
        int depth,
        int maxDepth,
        int maxChildren,
        HashSet<object> visited)
    {
        if (value is null)
        {
            return new HierarchicalResultNodeViewModel(name, "null", "<null>");
        }

        var type = value.GetType();
        if (!type.IsValueType)
        {
            if (!visited.Add(value))
            {
                return new HierarchicalResultNodeViewModel(name, type.Name, "<cycle>", value);
            }
        }

        IReadOnlyList<HierarchicalResultNodeViewModel> children;
        if (depth >= maxDepth || IsHierarchicalLeafValue(type))
        {
            children = Array.Empty<HierarchicalResultNodeViewModel>();
        }
        else if (value is IDictionary dictionary)
        {
            children = dictionary.Cast<DictionaryEntry>()
                .Take(maxChildren)
                .Select(entry => BuildHierarchicalResultTreeNode(entry.Key?.ToString() ?? "<key>", entry.Value, depth + 1, maxDepth, maxChildren, visited))
                .ToArray();
        }
        else if (value is not string && value is not XmlNode && value is IEnumerable enumerable)
        {
            children = enumerable.Cast<object?>()
                .Take(maxChildren)
                .Select((item, index) => BuildHierarchicalResultTreeNode(index.ToString(), item, depth + 1, maxDepth, maxChildren, visited))
                .ToArray();
        }
        else
        {
            children = PSObject.AsPSObject(value).Properties
                .Where(static property => property is not null && property.IsGettable)
                .Take(maxChildren)
                .Select(property =>
                {
                    object? childValue;
                    try
                    {
                        childValue = property.Value;
                    }
                    catch (Exception exception)
                    {
                        return new HierarchicalResultNodeViewModel(property.Name, property.TypeNameOfValue ?? property.MemberType.ToString(), $"<error: {exception.Message}>");
                    }

                    return BuildHierarchicalResultTreeNode(property.Name, childValue, depth + 1, maxDepth, maxChildren, visited);
                })
                .ToArray();
        }

        return new HierarchicalResultNodeViewModel(
            name,
            type.Name,
            FormatHierarchicalResultContents(value, type, children.Count),
            value,
            children);
    }

    private static string FormatHierarchicalResultContents(object value, Type type, int childCount)
    {
        if (value is IDictionary dictionary)
        {
            return $"[{dictionary.Count} item{(dictionary.Count == 1 ? string.Empty : "s")}]";
        }

        if (value is not string && value is not XmlNode && value is IEnumerable enumerable)
        {
            if (value is ICollection collection)
            {
                return $"[{collection.Count} item{(collection.Count == 1 ? string.Empty : "s")}]";
            }

            var count = enumerable.Cast<object?>().Take(25).Count();
            return $"[{count} item{(count == 1 ? string.Empty : "s")}]";
        }

        var display = value.ToString() ?? "<null>";
        if (string.Equals(display, type.FullName, StringComparison.Ordinal) ||
            string.Equals(display, type.Name, StringComparison.Ordinal))
        {
            return childCount > 0
                ? $"[{childCount} item{(childCount == 1 ? string.Empty : "s")}]"
                : display;
        }

        return display;
    }

    private static bool IsHierarchicalLeafValue(Type type) =>
        type.IsPrimitive ||
        type.IsEnum ||
        type == typeof(string) ||
        type == typeof(DateTime) ||
        type == typeof(DateTimeOffset) ||
        type == typeof(TimeSpan) ||
        type == typeof(Guid) ||
        type == typeof(decimal);

    private static IEnumerable<ResultTableRow> ApplyResultSort(RunspaceTabViewModel runspace, IEnumerable<ResultTableRow> rows)
    {
        if (string.IsNullOrWhiteSpace(runspace.SelectedResultSortColumn))
        {
            return rows;
        }

        return runspace.IsResultSortDescending
            ? rows.OrderByDescending(row => row[runspace.SelectedResultSortColumn], StringComparer.OrdinalIgnoreCase)
            : rows.OrderBy(row => row[runspace.SelectedResultSortColumn], StringComparer.OrdinalIgnoreCase);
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
        var provider = runspace?.SelectedProvider;
        if (provider?.CanOpenInEditor != true)
        {
            return;
        }

        await OpenDocumentFromPathAsync(provider.DisplayPath).ConfigureAwait(false);
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            runspace!.StatusText = $"Opened provider item {provider.Name} in the editor.";
            StatusText = runspace.StatusText;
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
            var selectedGrouping = runspace.SelectedResultGrouping;
            var selectedSort = runspace.SelectedResultSortColumn;
            var groupingOptions = new List<string> { RunspaceTabViewModel.NoResultGrouping, RunspaceTabViewModel.TypeResultGrouping };
            groupingOptions.AddRange(projection.Columns.Where(static column => !string.Equals(column, "Type", StringComparison.Ordinal)));

            ReplaceCollection(runspace.ResultGroupingOptions, groupingOptions);
            runspace.SelectedResultGrouping = groupingOptions.Contains(selectedGrouping, StringComparer.Ordinal)
                ? selectedGrouping : RunspaceTabViewModel.TypeResultGrouping;

            ReplaceCollection(runspace.ResultSortColumns, projection.Columns);
            runspace.SelectedResultSortColumn = projection.Columns.Contains(selectedSort, StringComparer.Ordinal)
                ? selectedSort : projection.Columns.FirstOrDefault() ?? "Type";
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

    private static string GetGroupKey(string groupingOption, ResultTableRow row)
    {
        if (string.Equals(groupingOption, RunspaceTabViewModel.TypeResultGrouping, StringComparison.Ordinal))
        {
            return row["Type"];
        }

        if (string.Equals(groupingOption, RunspaceTabViewModel.NoResultGrouping, StringComparison.Ordinal))
        {
            return "All Results";
        }

        var value = row[groupingOption];
        return string.IsNullOrWhiteSpace(value) ? "(blank)" : value;
    }
}
