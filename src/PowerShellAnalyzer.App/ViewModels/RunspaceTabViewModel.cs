using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using Avalonia.Collections;
using Avalonia.Controls;
using LiveChartsCore;
using LiveChartsCore.Kernel.Sketches;
using LiveChartsCore.Measure;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using ChartDisplayKind = PowerShellAnalyzer.Application.Models.ChartKind;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel : ViewModelBase
{
    private string? _currentLocationPath;

    public string? CurrentLocationPath
    {
        get => _currentLocationPath;
        internal set => SetProperty(ref _currentLocationPath, value);
    }

    public const string NoResultGrouping = ResultTableColumn.NoGrouping;
    public const string TypeResultGrouping = ResultTableColumn.GroupByOutputClass;
    internal const string ChartEmptySummary = "Run a command that returns numbers or objects with numeric properties.";

    public RunspaceTabViewModel(string name, IPowerShellSession session, string? workspaceSlot = null)
    {
        _name = name;
        WorkspaceSlot = workspaceSlot ?? name;
        Session = session;
        ProviderChildrenView = new Avalonia.Collections.DataGridCollectionView(ProviderChildren);
        ProviderChildren.CollectionChanged += (_, _) => NotifyProviderChildFilterCounts();
        InspectorTargets.CollectionChanged += OnInspectorTargetsChanged;
        WatchEntries.CollectionChanged += OnWatchEntriesChanged;
        PinnedWatchEntries.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(DebuggerWatchSummary));
            OnPropertyChanged(nameof(DebuggerPinnedWatchSummary));
            OnPropertyChanged(nameof(DebuggerStateSummary));
        };
        ResultGroupingOptions.Add(NoResultGrouping);
        ResultGroupingOptions.Add(TypeResultGrouping);
        ResultSortColumns.Add("Type");
    }

    internal IPowerShellSession Session { get; }

    private string _name;
    public string Name => _name;
    internal void Rename(string name) => SetProperty(ref _name, name, nameof(Name));
    internal string WorkspaceSlot { get; }
    internal volatile bool IsRetired;

    private string? _pendingStartupProfile;
    internal string? PendingStartupProfile
    {
        get => _pendingStartupProfile;
        set
        {
            if (SetProperty(ref _pendingStartupProfile, value))
            {
                OnPropertyChanged(nameof(IsStartingProfile));
                if (IsStartingProfile) CancelProviderAddress();
                NotifyProviderNavigation();
            }
        }
    }
    public bool IsStartingProfile => PendingStartupProfile is not null;
    internal string? StartupProfileWarning { get; init; }

    private bool _canCloseTab;
    public bool CanCloseTab
    {
        get => _canCloseTab;
        internal set => SetProperty(ref _canCloseTab, value);
    }

    internal long ExecutionDeliveryId { get; set; }
    // A queued request can supersede a restart before its delivery reaches the UI.
    private long _latestExecutionRequestId;
    internal long LatestExecutionRequestId => Interlocked.Read(ref _latestExecutionRequestId);
    internal long ReserveExecutionRequest() => Interlocked.Increment(ref _latestExecutionRequestId);
    internal RestartableDebugDelivery? RestartableDebugDelivery { get; set; }

    private HostPromptRequest? _pendingHostPrompt;

    public HostPromptRequest? PendingHostPrompt
    {
        get => _pendingHostPrompt;
        internal set
        {
            if (SetProperty(ref _pendingHostPrompt, value))
            {
                OnPropertyChanged(nameof(HasPendingHostPrompt));
                OnPropertyChanged(nameof(CanBrowseDebuggerStopHistory));
            }
        }
    }

    public bool HasPendingHostPrompt => PendingHostPrompt is not null;

    public ObservableCollection<OutputEntryViewModel> ConsoleEntries { get; } = [];

    public ObservableCollection<ConsoleTranscriptBlockViewModel> TranscriptBlocks { get; } = [];

    public ObservableCollection<ProviderItemViewModel> ProviderItems { get; } = [];

    public ObservableCollection<ProviderItemViewModel> ProviderChildren { get; } = [];

    private IReadOnlyList<PropertyEntryViewModel> _inspectorEntries = [];

    public IReadOnlyList<PropertyEntryViewModel> InspectorEntries
    {
        get => _inspectorEntries;
        private set => SetProperty(ref _inspectorEntries, value);
    }

    public ObservableCollection<InspectorTargetViewModel> InspectorTargets { get; } = [];
    private readonly Dictionary<object, InspectorTargetViewModel> _inspectorTargetsByValue = new(ReferenceEqualityComparer.Instance);
    private int _lastInspectorTargetOrdinal;
    internal List<InspectorTargetViewModel> DebuggerInspectorTargets { get; } = [];

    internal InspectorTargetViewModel? FindInspectorTarget(object value) => _inspectorTargetsByValue.GetValueOrDefault(value);
    internal int NextInspectorTargetOrdinal => _lastInspectorTargetOrdinal + 1;

    private void OnInspectorTargetsChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (args.Action == NotifyCollectionChangedAction.Reset)
        {
            _lastInspectorTargetOrdinal = 0;
            _inspectorTargetsByValue.Clear();
            DebuggerInspectorTargets.Clear();
            foreach (var target in InspectorTargets)
            {
                IndexTarget(target);
            }
            SetInspectorSelectionLock(false);
            NotifyInspectorSelectionLockAvailability();
            return;
        }

        if (args.OldItems is not null)
        {
            foreach (InspectorTargetViewModel target in args.OldItems)
            {
                if (target.DebuggerScope is null)
                {
                    _inspectorTargetsByValue.Remove(target.RawValue);
                }
                else
                {
                    DebuggerInspectorTargets.Remove(target);
                }
            }
        }
        if (args.NewItems is not null)
        {
            foreach (InspectorTargetViewModel target in args.NewItems)
            {
                IndexTarget(target);
            }
        }
        if (args.OldItems?.Contains(SelectedInspectorTarget) == true)
        {
            SetInspectorSelectionLock(false);
            NotifyInspectorSelectionLockAvailability();
        }

        void IndexTarget(InspectorTargetViewModel target)
        {
            _lastInspectorTargetOrdinal = Math.Max(_lastInspectorTargetOrdinal, target.PickerOrdinal ?? 0);
            if (target.DebuggerScope is null)
            {
                _inspectorTargetsByValue.TryAdd(target.RawValue, target);
            }
            else
            {
                DebuggerInspectorTargets.Add(target);
            }
        }
    }


    public ObservableCollection<DebuggerWatchEntryViewModel> WatchEntries { get; } = [];

    public ObservableCollection<DebuggerWatchEntryViewModel> PinnedWatchEntries { get; } = [];

    private long _watchContextVersion;

    internal long WatchContextVersion
    {
        get => _watchContextVersion;
        set => SetProperty(ref _watchContextVersion, value);
    }

    private long _debuggerCommandContextVersion;

    internal long DebuggerCommandContextVersion => _debuggerCommandContextVersion;

    internal void InvalidateDebuggerCommandContext()
    {
        _debuggerCommandContextVersion++;
        OnPropertyChanged(nameof(DebuggerCommandContextVersion));
    }

    internal bool IsApplyingDebuggerStop { get; set; }

    private bool _isWatchResumePending;
    internal bool IsWatchResumePending
    {
        get => _isWatchResumePending;
        set
        {
            if (_isWatchResumePending != value)
            {
                _isWatchResumePending = value;
                OnPropertyChanged(nameof(IsWatchResumePending));
                OnPropertyChanged(nameof(CanEditBreakpointActions));
            }
        }
    }

    public ObservableCollection<string> ActiveBreakpoints { get; } = [];

    public ObservableCollection<BreakpointViewModel> Breakpoints { get; } = [];

    private string _breakpointWorkspaceStatusText = string.Empty;
    public string BreakpointWorkspaceStatusText
    {
        get => _breakpointWorkspaceStatusText;
        internal set => SetProperty(ref _breakpointWorkspaceStatusText, value);
    }
    internal Dictionary<int, TrackedSourceBreakpoint> SourceBreakpointAnchors { get; } = [];
    internal volatile bool IsUpdatingReloadedBreakpoints;

    private DebugStopInfo? _currentDebuggerStop;
    internal DebugStopInfo? CurrentDebuggerStop
    {
        get => _currentDebuggerStop;
        set
        {
            var wasEditable = CanEditBreakpointActions;
            if (ReferenceEquals(_currentDebuggerStop, value)) return;
            _currentDebuggerStop = value;
            OnPropertyChanged(nameof(CurrentDebuggerStop));
            OnPropertyChanged(nameof(HasActiveBreakpointHits));
            if (wasEditable != CanEditBreakpointActions)
            {
                OnPropertyChanged(nameof(CanEditBreakpointActions));
            }
        }
    }

    private string _debuggerStopReason = string.Empty;
    public string DebuggerStopReason
    {
        get => _debuggerStopReason;
        internal set => SetProperty(ref _debuggerStopReason, value);
    }

    public ObservableCollection<object?> ResultRows { get; } = [];

    public ObservableCollection<string> VisibleResultColumns { get; } = [];

    public IReadOnlyList<ResultTableRow> VisibleResultRows { get; internal set; } = [];

    public IReadOnlyList<ResultGroupViewModel> ResultGroups { get; internal set; } = [];

    private bool _isGroupedResultsUpdating;
    public bool IsGroupedResultsUpdating
    {
        get => _isGroupedResultsUpdating;
        internal set
        {
            if (SetProperty(ref _isGroupedResultsUpdating, value)) OnPropertyChanged(nameof(GroupedResultSummaryText));
        }
    }

    internal AvaloniaList<HierarchicalResultNodeViewModel> HierarchicalResultRoots { get; } = [];
    internal long HierarchyFindRevision { get; private set; }

    internal void NotifyHierarchyFindChanged()
    {
        HierarchyFindRevision++;
        OnPropertyChanged(nameof(HierarchyFindRevision));
    }

    internal ResultTableProjection? CachedResultProjection { get; set; }
    internal CancellationTokenSource ResultHistory { get; set; } = new();
    internal object? TableProjectionRequest { get; set; }
    internal object? ChartProjectionRequest { get; set; }
    internal bool ChartRefreshRequested { get; set; }
    internal int ChartSampleCountScheduled { get; set; }
    internal bool ResultsPresentationDirty { get; set; }
    internal bool ChartPresentationDirty { get; set; }
    internal long LastRichOutputPresentationAt { get; set; }
    internal IDisposable? RichOutputRefreshTimer { get; set; }

    public ObservableCollection<string> ResultGroupingOptions { get; } = [];

    public ObservableCollection<string> ResultSortColumns { get; } = [];

    private IReadOnlyList<ChartDataRow> _chartDataRows = [];
    private bool _isCapturedResultsChart;
    private ChartDataRow? _selectedChartDataRow;

    internal CancellationTokenSource? ChartDataHistory { get; set; }

    public ChartDataRow? SelectedChartDataRow
    {
        get => _selectedChartDataRow;
        set
        {
            if (ReferenceEquals(_selectedChartDataRow, value)) return;
            _selectedChartDataRow = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelectedChartSource));
        }
    }

    public bool HasSelectedChartSource => SelectedChartDataRow?.OutputIndex is not null;

    public bool IsCapturedResultsChart
    {
        get => _isCapturedResultsChart;
        internal set => SetProperty(ref _isCapturedResultsChart, value);
    }

    public IReadOnlyList<ChartDataRow> ChartDataRows
    {
        get => _chartDataRows;
        set
        {
            if (!SetProperty(ref _chartDataRows, value)) return;
            OnPropertyChanged(nameof(HasChartData));
            OnPropertyChanged(nameof(ShowChartMetrics));
            OnPropertyChanged(nameof(ShowHeatScale));
            OnPropertyChanged(nameof(HeatScaleMinimum));
            OnPropertyChanged(nameof(HeatScaleMaximum));
            OnPropertyChanged(nameof(HasConstantHeatScale));
        }
    }

    private IReadOnlyList<HtmlBlockViewModel> _htmlBlocks = [];
    public IReadOnlyList<HtmlBlockViewModel> HtmlBlocks => _resultsHtmlBlocks ?? _htmlBlocks;

    private IReadOnlyList<CompletionSuggestionViewModel> _commandSuggestions = [];

    public IReadOnlyList<CompletionSuggestionViewModel> CommandSuggestions
    {
        get => _commandSuggestions;
        internal set => SetProperty(ref _commandSuggestions, value);
    }

    private string _commandText = string.Empty;

    internal long CommandTextRevision { get; private set; }

    private PendingDebuggerConsoleCommand? _pendingDebuggerCommand;
    internal PendingDebuggerConsoleCommand? PendingDebuggerCommand
    {
        get => _pendingDebuggerCommand;
        set
        {
            if (SetProperty(ref _pendingDebuggerCommand, value))
            {
                NotifyDebuggerConsoleStopActionChanged();
            }
        }
    }

    internal void NotifyDebuggerConsoleStopActionChanged()
    {
        OnPropertyChanged(nameof(StopActionLabel));
        OnPropertyChanged(nameof(StopActionHint));
    }

    public string StopActionLabel => PendingDebuggerCommand is { CanInterrupt: true } ? "Cancel Eval" : "Stop";

    public string StopActionHint => PendingDebuggerCommand is { CanInterrupt: true }
        ? "Cancel this Debug Console evaluation without resuming the script (Shift+F5)"
        : "Stop execution (Shift+F5)";

    internal void FinishPendingDebuggerCommand(Guid? submissionId = null)
    {
        if (PendingDebuggerCommand is { } pending && (submissionId is null || pending.SubmissionId == submissionId))
        {
            PendingDebuggerCommand = null;
            pending.Applied.TrySetResult();
        }
    }

    internal sealed record PendingDebuggerConsoleCommand(Guid SubmissionId, long TextRevision, long StopId)
    {
        public TaskCompletionSource Applied { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool CanInterrupt { get; set; }
        public bool InterruptRequested { get; set; }
    }

    public string CommandText
    {
        get => _commandText;
        set
        {
            if (_commandText != value)
            {
                if (!_applyingHistory) ResetCommandHistoryNavigation();
                CommandTextRevision++;
                SetProperty(ref _commandText, value);
            }
        }
    }

    private int _commandCaretIndex;

    public int CommandCaretIndex
    {
        get => _commandCaretIndex;
        set => SetProperty(ref _commandCaretIndex, value);
    }

    private RunspaceWorkspaceTab _selectedWorkspaceTab = RunspaceWorkspaceTab.Console;

    public RunspaceWorkspaceTab SelectedWorkspaceTab
    {
        get => _selectedWorkspaceTab;
        set
        {
            if (SetProperty(ref _selectedWorkspaceTab, value))
            {
                OnPropertyChanged(nameof(SelectedWorkspaceTabIndex));
                if (value != RunspaceWorkspaceTab.ProviderExplorer) CancelProviderAddress();
                NotifyProviderNavigation();
            }
        }
    }

    public int SelectedWorkspaceTabIndex
    {
        get => (int)SelectedWorkspaceTab;
        set
        {
            var tab = Enum.IsDefined(typeof(RunspaceWorkspaceTab), value)
                ? (RunspaceWorkspaceTab)value
                : RunspaceWorkspaceTab.Console;
            SelectedWorkspaceTab = tab;
        }
    }

    private string _statusText = "Creating runspace...";

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    private XmlPresentationResult? _xmlPreview;

    public XmlPresentationResult? XmlPreview
    {
        get => _xmlPreview;
        internal set
        {
            if (SetProperty(ref _xmlPreview, value)) OnPropertyChanged(nameof(XmlText));
        }
    }

    public string XmlText => XmlPreview?.Text ?? string.Empty;

    private string _xmlStatusText = "XML output will appear here.";

    public string XmlStatusText
    {
        get => _xmlStatusText;
        set => SetProperty(ref _xmlStatusText, value);
    }

    private string _resultSummaryText = "Results will appear here.";

    public string ResultSummaryText
    {
        get => _resultSummaryText;
        set
        {
            if (SetProperty(ref _resultSummaryText, value)) OnPropertyChanged(nameof(GroupedResultSummaryText));
        }
    }

    public string GroupedResultSummaryText => IsGroupedResultsUpdating ? "Arranging captured rows..." : ResultSummaryText;

    private int _resultSummaryLineLimit = 1;

    public int ResultSummaryLineLimit
    {
        get => _resultSummaryLineLimit;
        internal set => SetProperty(ref _resultSummaryLineLimit, value);
    }

    private string _selectedResultSummaryText = "Select a result row to inspect it.";

    public string SelectedResultSummaryText
    {
        get => _selectedResultSummaryText;
        set => SetProperty(ref _selectedResultSummaryText, value);
    }

    private string _consoleTranscript = string.Empty;

    public string ConsoleTranscript
    {
        get => _consoleTranscript;
        set => SetProperty(ref _consoleTranscript, value);
    }

    private bool _isConsoleScrollPaused;

    public bool IsConsoleScrollPaused
    {
        get => _isConsoleScrollPaused;
        set
        {
            if (SetProperty(ref _isConsoleScrollPaused, value))
                OnPropertyChanged(nameof(ConsoleScrollMenuLabel));
        }
    }

    public string ConsoleScrollMenuLabel => IsConsoleScrollPaused ? "Resume Console Scrolling" : "Pause Console Scrolling";

    internal Avalonia.Vector ConsoleScrollbackOffset { get; set; }

    private string _currentPromptText = "PS> ";

    public string CurrentPromptText
    {
        get => _currentPromptText;
        set => SetProperty(ref _currentPromptText, value);
    }

    private string _detailsText = "Select output or break in the debugger to inspect state.";

    public string DetailsText
    {
        get => _detailsText;
        set => SetProperty(ref _detailsText, value);
    }

    private readonly ProgressActivityTracker _activeProgress = new();
    private ProgressUpdate? _currentProgress;
    internal event EventHandler? ProgressActivitiesChanged;

    public ProgressUpdate? CurrentProgress
    {
        get => _currentProgress;
        private set
        {
            if (SetProperty(ref _currentProgress, value))
            {
                OnPropertyChanged(nameof(HasProgress));
                OnPropertyChanged(nameof(ProgressText));
                OnPropertyChanged(nameof(ProgressPercent));
                OnPropertyChanged(nameof(IsProgressIndeterminate));
            }
        }
    }

    public bool HasProgress => CurrentProgress is not null;
    public int ProgressActivityCount => _activeProgress.Count;
    public bool IsProgressIndeterminate => CurrentProgress is { PercentComplete: < 0 };
    public double ProgressPercent => Math.Clamp(CurrentProgress?.PercentComplete ?? 0, 0, 100);
    public string ProgressText => CurrentProgress is not { } progress
        ? string.Empty
        : progress.PercentComplete < 0
            ? $"{progress.Activity}: {progress.StatusDescription}"
            : $"{progress.Activity}: {progress.StatusDescription} ({progress.PercentComplete}%)";

    internal void ApplyProgress(ProgressUpdate progress)
    {
        var count = ProgressActivityCount;
        if (!_activeProgress.Apply(progress)) return;
        CurrentProgress = _activeProgress.Current;
        if (count != ProgressActivityCount) OnPropertyChanged(nameof(ProgressActivityCount));
        ProgressActivitiesChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void ClearProgress()
    {
        var count = ProgressActivityCount;
        _activeProgress.Clear();
        CurrentProgress = null;
        if (count == 0) return;
        OnPropertyChanged(nameof(ProgressActivityCount));
        ProgressActivitiesChanged?.Invoke(this, EventArgs.Empty);
    }

    internal ProgressActivitySnapshot CaptureProgressActivities() => _activeProgress.Capture();

    private string _providerSummaryText = "Select a provider item to inspect it.";

    public string ProviderSummaryText
    {
        get => _providerSummaryText;
        set => SetProperty(ref _providerSummaryText, value);
    }

    private string _providerDescriptionText = string.Empty;

    public string ProviderDescriptionText
    {
        get => _providerDescriptionText;
        set => SetProperty(ref _providerDescriptionText, value);
    }

    private string _providerChildrenStatusText = "Expand a provider item to load its children.";

    public string ProviderChildrenStatusText
    {
        get => _providerChildrenStatusText;
        set => SetProperty(ref _providerChildrenStatusText, value);
    }

    private string _providerRootText = string.Empty;

    public string ProviderRootText
    {
        get => _providerRootText;
        set => SetProperty(ref _providerRootText, value);
    }

    private string _providerSelectionDetailText = "Select a provider item to inspect it.";

    public string ProviderSelectionDetailText
    {
        get => _providerSelectionDetailText;
        set => SetProperty(ref _providerSelectionDetailText, value);
    }

    private string _providerActionSummaryText = string.Empty;

    public string ProviderActionSummaryText
    {
        get => _providerActionSummaryText;
        set => SetProperty(ref _providerActionSummaryText, value);
    }

    private string _debugLocation = "Debugger idle.";

    public string DebugLocation
    {
        get => _debugLocation;
        set
        {
            if (SetProperty(ref _debugLocation, value))
            {
                OnPropertyChanged(nameof(DebuggerFooterStatus));
            }
        }
    }

    public string DebuggerFooterStatus => IsDebuggerStopped ? DebugLocation : IsDebuggerPausePending ? "Pause pending"
        : IsBusy ? "Running" : WorkspaceBreakpointsMuted ? "Breakpoints muted" : "Debugger idle.";

    private string _watchExpressionInput = string.Empty;

    public string WatchExpressionInput
    {
        get => _watchExpressionInput;
        set => SetProperty(ref _watchExpressionInput, value ?? string.Empty);
    }

    public string CommandInputWatermark =>
        IsDebuggerStopped
            ? "Type a debugger command or watch expression and press the button"
            : "Enter runs the command. Shift+Enter adds a line without running it.";

    public string CommandInputModeLabel => IsDebuggerStopped ? "Debug Console" : "Command";

    public string CommandRunButtonText => IsDebuggerStopped ? "Eval" : "Run";
    public string CommandDebugButtonText => IsDebuggerStopped ? "Continue" : "Debug";

    public string DebuggerStateSummary =>
        IsDebuggerStopped
            ? $"Stopped with {VisibleCallStackFrames.Count} frame{(VisibleCallStackFrames.Count == 1 ? string.Empty : "s")} • {PinnedWatchEntries.Count} pinned."
            : IsDebuggerPausePending ? "Pause requested. Waiting for a PowerShell statement."
            : IsBusy ? "Running." : WorkspaceBreakpointsMuted ? "Workspace breakpoints muted." : "Debugger idle.";

    public bool WorkspaceBreakpointsMuted => Session.WorkspaceBreakpointsMuted;

    internal void NotifyWorkspaceBreakpointMuteChanged()
    {
        OnPropertyChanged(nameof(WorkspaceBreakpointsMuted));
        OnPropertyChanged(nameof(DebuggerStateSummary));
        OnPropertyChanged(nameof(DebuggerFooterStatus));
    }

    public string DebuggerFrameSummary =>
        SelectedCallStackFrame is null
            ? "No frame selected."
            : $"Frame {SelectedCallStackFrame.Index}: {SelectedCallStackFrame.Summary}";

    public string DebuggerWatchSummary
    {
        get
        {
            if (_filteredWatchRows is { } matches)
            {
                return $"{matches.Length} of {WatchEntries.Count}";
            }
            var count = $"{WatchEntries.Count} expression{(WatchEntries.Count == 1 ? string.Empty : "s")}";
            return PinnedWatchEntries.Count > 0 ? $"{count} • {PinnedWatchEntries.Count} pinned" : count;
        }
    }

    public string DebuggerPinnedWatchSummary =>
        $"{PinnedWatchEntries.Count} pinned";

    public string WatchActionText => EditingWatchEntry is null ? "Add Watch" : "Update Watch";

    public string WatchNowActionText => "Evaluate Now";

    public string WatchInteractionHint =>
        IsDebuggerStopped
            ? "Automatic refresh reads stored values without running getters. Use Refresh to evaluate a manual watch."
            : "Add watches now and evaluate them live or wait for the next debugger stop.";

    private string _helpQuery = "Get-Process";
    internal CancellationTokenSource? HelpRequest { get; set; }
    public HelpBrowserViewModel HelpBrowser { get; } = new();

    public string HelpQuery
    {
        get => _helpQuery;
        set => SetProperty(ref _helpQuery, value);
    }

    private HelpContent? _helpContent;

    public HelpContent? HelpContent
    {
        get => _helpContent;
        set
        {
            if (SetProperty(ref _helpContent, value))
            {
                OnPropertyChanged(nameof(HasHelpTopic));
                OnPropertyChanged(nameof(ShowHelpPlaceholder));
                OnPropertyChanged(nameof(HasHelpSynopsis));
                OnPropertyChanged(nameof(HasHelpSyntax));
                OnPropertyChanged(nameof(HasHelpDescription));
                OnPropertyChanged(nameof(HasConceptSections));
                OnPropertyChanged(nameof(HasLocalConceptText));
                OnPropertyChanged(nameof(HasHelpParameters));
                OnPropertyChanged(nameof(HasHelpExamples));
                OnPropertyChanged(nameof(HasHelpInputs));
                OnPropertyChanged(nameof(HasHelpOutputs));
                OnPropertyChanged(nameof(HasHelpNotes));
                OnPropertyChanged(nameof(HasHelpRelatedLinks));
                OnPropertyChanged(nameof(HasHelpRawText));
                OnPropertyChanged(nameof(HasHelpOnlineLink));
                OnPropertyChanged(nameof(HasHelpEnrichmentNote));
                OnPropertyChanged(nameof(HelpEnrichmentNoteText));
                OnPropertyChanged(nameof(HasHelpHeaderDetail));
                OnPropertyChanged(nameof(HasHelpAlias));
                OnPropertyChanged(nameof(HelpHeaderText));
                OnPropertyChanged(nameof(HelpHeaderDetailText));
                OnPropertyChanged(nameof(HelpScriptPath));
                OnPropertyChanged(nameof(HelpAliasText));
            }
        }
    }

    public bool HasHelpTopic => HelpContent is not null;

    public bool ShowHelpPlaceholder => HelpContent is null;

    public bool HasHelpSynopsis => !HasLocalConceptText && !string.IsNullOrWhiteSpace(HelpContent?.Synopsis);

    public bool HasHelpSyntax => HelpContent?.SyntaxItems.Count > 0;

    public bool HasHelpDescription => HelpContent?.DescriptionParagraphs.Count > 0;

    public bool HasConceptSections => HelpContent?.ConceptSections.Count > 0;

    public bool HasLocalConceptText => HelpContent is { CommandType: "Concept", HasOnlineEnrichment: false } article &&
        !string.IsNullOrWhiteSpace(article.RawText);

    public bool HasHelpParameters => HelpContent?.Parameters.Count > 0;

    public bool HasHelpExamples => HelpContent?.Examples.Any(static example => example.HasRenderableContent) == true;

    public bool HasHelpInputs => HelpContent?.InputTypes.Count > 0;

    public bool HasHelpOutputs => HelpContent?.OutputTypes.Count > 0;

    public bool HasHelpNotes => HelpContent?.Notes.Count > 0;

    public bool HasHelpRelatedLinks => HelpContent?.RelatedLinks.Count > 0;

    public bool HasHelpRawText => !HasLocalConceptText && !string.IsNullOrWhiteSpace(HelpContent?.RawText);

    public bool HasHelpOnlineLink => !string.IsNullOrWhiteSpace(HelpContent?.OnlineHelpUri);

    public bool HasHelpEnrichmentNote =>
        HelpContent?.HasOnlineEnrichment == true
        || HelpContent is { IsPartialLocalHelp: true, CommandType: not "Concept" };

    public string HelpEnrichmentNoteText
    {
        get
        {
            if (HelpContent?.HasOnlineEnrichment == true)
            {
                return HelpContent.CommandType == "Provider" ? "Provider reference from Microsoft Learn. Drive names reflect this runspace."
                    : HasConceptSections ? "Online concept reference from Microsoft Learn." : "Examples and prose were enriched from online docs.";
            }

            if (HelpContent?.IsPartialLocalHelp == true)
            {
                return "Local help is partial for this topic. Open Web Help for the full reference.";
            }

            return string.Empty;
        }
    }

    public bool HasHelpHeaderDetail => !string.IsNullOrWhiteSpace(HelpHeaderDetailText);

    public bool HasHelpAlias => !string.IsNullOrWhiteSpace(HelpAliasText);

    public string? HelpScriptPath => HelpContent is { CommandType: "ExternalScript" } script ? script.CommandName : null;

    public string HelpHeaderText
    {
        get
        {
            if (HelpContent is null)
            {
                return "PowerShell Help";
            }

            if (HelpScriptPath is { } path && Path.GetFileName(path) is { Length: > 0 } name)
                return name;

            return string.Equals(HelpContent.CommandName, HelpContent.ResolvedCommandName, StringComparison.OrdinalIgnoreCase)
                ? HelpContent.CommandName
                : $"{HelpContent.CommandName} ({HelpContent.ResolvedCommandName})";
        }
    }

    public string HelpHeaderDetailText
    {
        get
        {
            if (HelpContent is null)
            {
                return string.Empty;
            }

            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(HelpContent.CommandType))
            {
                parts.Add(HelpScriptPath is null ? HelpContent.CommandType : "Script");
            }

            if (!string.IsNullOrWhiteSpace(HelpContent.ModuleName))
            {
                parts.Add(HelpContent.ModuleName!);
            }

            if (HelpContent.SourceHelpFile is { } source)
            {
                parts.Add(source);
            }

            return string.Join(" • ", parts);
        }
    }

    public string HelpAliasText
    {
        get
        {
            if (HelpContent is null || string.IsNullOrWhiteSpace(HelpContent.AliasTarget))
            {
                return string.Empty;
            }

            return $"Alias target: {HelpContent.AliasTarget}";
        }
    }

    private string _helpStatusText = "Load help for a command or press F1 on a cmdlet to populate this surface.";

    public string HelpStatusText
    {
        get => _helpStatusText;
        set => SetProperty(ref _helpStatusText, value);
    }

    internal const string EmptyHtmlDocument = "<html><body><p>HTML output will appear here.</p></body></html>";
    private string _htmlDocumentContent = EmptyHtmlDocument;
    private bool _hasPipelineHtmlCapture;

    public string HtmlDocumentContent => ActiveResultsHtml?.Document ?? _htmlDocumentContent;
    public bool HasHtmlCapture => HasResultsHtml || _hasPipelineHtmlCapture;

    private int _htmlSurfaceVersion;

    public int HtmlSurfaceVersion
    {
        get => _htmlSurfaceVersion;
        set => SetProperty(ref _htmlSurfaceVersion, value);
    }

    internal void PublishHtmlPreview(string document, IReadOnlyList<HtmlBlockViewModel> blocks, bool isCapture = true)
    {
        _htmlDocumentContent = document;
        _htmlBlocks = blocks;
        _hasPipelineHtmlCapture = isCapture;
        if (!HasResultsHtml) NotifyHtmlDocument();
    }

    private void NotifyHtmlDocument()
    {
        OnPropertyChanged(nameof(HtmlDocumentContent));
        OnPropertyChanged(nameof(HtmlBlocks));
        OnPropertyChanged(nameof(HasHtmlCapture));
        HtmlSurfaceVersion++;
    }

    private bool _preferEmbeddedHtml = true;

    public bool PreferEmbeddedHtml
    {
        get => _preferEmbeddedHtml;
        set
        {
            if (SetProperty(ref _preferEmbeddedHtml, value))
            {
                OnPropertyChanged(nameof(ShowEmbeddedHtml));
                OnPropertyChanged(nameof(ShowInlineHtmlFallback));
            }
        }
    }

    public bool ShowEmbeddedHtml => PreferEmbeddedHtml;

    public bool ShowInlineHtmlFallback => !PreferEmbeddedHtml;

    private string _chartTitle = "Result Chart";

    private int _chartViewIndex;

    public int ChartViewIndex
    {
        get => _chartViewIndex;
        set
        {
            if (value is 0 or 1) SetProperty(ref _chartViewIndex, value);
        }
    }

    public string ChartTitle
    {
        get => _chartTitle;
        set => SetProperty(ref _chartTitle, value);
    }

    private string _chartSummaryText = ChartEmptySummary;

    public string ChartSummaryText
    {
        get => _chartSummaryText;
        set => SetProperty(ref _chartSummaryText, value);
    }

    private int _chartPointCount;

    public int ChartPointCount
    {
        get => _chartPointCount;
        set => SetProperty(ref _chartPointCount, value);
    }

    private double _chartTotal;

    public double ChartTotal
    {
        get => _chartTotal;
        set => SetProperty(ref _chartTotal, value);
    }

    private double _chartAverage;

    public double ChartAverage
    {
        get => _chartAverage;
        set => SetProperty(ref _chartAverage, value);
    }

    private double _chartMinimum;

    public double ChartMinimum
    {
        get => _chartMinimum;
        set => SetProperty(ref _chartMinimum, value);
    }

    private string _chartExportStatus = "Export chart data to CSV.";

    public string ChartExportStatus
    {
        get => _chartExportStatus;
        set => SetProperty(ref _chartExportStatus, value);
    }

    private double _chartMaximum = 1;

    public double ChartMaximum
    {
        get => _chartMaximum;
        set => SetProperty(ref _chartMaximum, value);
    }

    private bool _showChartLegend = true;

    public bool ShowChartLegend
    {
        get => _showChartLegend;
        set
        {
            if (!SetProperty(ref _showChartLegend, value)) return;
            OnPropertyChanged(nameof(CartesianChartLegendPosition));
            OnPropertyChanged(nameof(PieChartLegendPosition));
            OnPropertyChanged(nameof(ShowHeatScale));
        }
    }

    public LegendPosition CartesianChartLegendPosition => ShowChartLegend && !IsHeatMap ? LegendPosition.Top : LegendPosition.Hidden;
    public LegendPosition PieChartLegendPosition => ShowChartLegend ? LegendPosition.Right : LegendPosition.Hidden;
    private bool IsHeatMap => SelectedChartType == nameof(ChartDisplayKind.HeatMap);
    public bool ShowHeatScale => HasChartData && IsHeatMap && ShowChartLegend;
    public bool ShowChartMetrics => HasChartData && !IsHeatMap && SelectedChartType != nameof(ChartDisplayKind.Bubble);
    public double HeatScaleMinimum => CurrentChartProjection?.Minimum ?? 0;
    public double HeatScaleMaximum => CurrentChartProjection?.Maximum ?? 0;
    public bool HasConstantHeatScale => HeatScaleMinimum == HeatScaleMaximum;

    private IReadOnlyList<string> _chartTypeOptions = [];

    public IReadOnlyList<string> ChartTypeOptions => _chartTypeOptions;

    public void UpdateChartTypeOptions(IReadOnlyList<string> options)
    {
        if (options.Count == 0 || _chartTypeOptions.SequenceEqual(options)) return;

        var selected = SelectedChartType;
        _chartTypeOptions = options;
        OnPropertyChanged(nameof(ChartTypeOptions));
        SelectedChartType = options.Contains(selected, StringComparer.Ordinal) ? selected : options[0];
        OnPropertyChanged(nameof(SelectedChartType));
    }

    private string _selectedChartType = nameof(ChartDisplayKind.Column);

    public string SelectedChartType
    {
        get => _selectedChartType;
        set
        {
            if (_chartTypeOptions.Contains(value, StringComparer.Ordinal) && SetProperty(ref _selectedChartType, value))
            {
                OnPropertyChanged(nameof(IsPieChartSelected));
                OnPropertyChanged(nameof(IsCartesianChartSelected));
                OnPropertyChanged(nameof(IsVerticalChartSelected));
                OnPropertyChanged(nameof(IsHorizontalChartSelected));
                OnPropertyChanged(nameof(CartesianChartLegendPosition));
                OnPropertyChanged(nameof(ShowHeatScale));
                OnPropertyChanged(nameof(ShowChartMetrics));
                ChartTypeChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private IEnumerable<ISeries> _chartSeries = Array.Empty<ISeries>();

    public IEnumerable<ISeries> ChartSeries
    {
        get => _chartSeries;
        set => SetProperty(ref _chartSeries, value);
    }

    private IEnumerable<ISeries> _chartCartesianSeries = Array.Empty<ISeries>();

    public IEnumerable<ISeries> ChartCartesianSeries
    {
        get => _chartCartesianSeries;
        set => SetProperty(ref _chartCartesianSeries, value);
    }

    private IEnumerable<ISeries> _chartHorizontalSeries = Array.Empty<ISeries>();

    public IEnumerable<ISeries> ChartHorizontalSeries
    {
        get => _chartHorizontalSeries;
        set => SetProperty(ref _chartHorizontalSeries, value);
    }

    private IEnumerable<ISeries> _chartPieSeries = Array.Empty<ISeries>();

    public IEnumerable<ISeries> ChartPieSeries
    {
        get => _chartPieSeries;
        set => SetProperty(ref _chartPieSeries, value);
    }

    private IEnumerable<ICartesianAxis> _chartXAxes = Array.Empty<ICartesianAxis>();

    public IEnumerable<ICartesianAxis> ChartXAxes
    {
        get => _chartXAxes;
        set => SetProperty(ref _chartXAxes, value);
    }

    private IEnumerable<ICartesianAxis> _chartYAxes = Array.Empty<ICartesianAxis>();

    public IEnumerable<ICartesianAxis> ChartYAxes
    {
        get => _chartYAxes;
        set => SetProperty(ref _chartYAxes, value);
    }

    private IEnumerable<ICartesianAxis> _chartHorizontalXAxes = [];
    private IEnumerable<ICartesianAxis> _chartHorizontalYAxes = [];

    public IEnumerable<ICartesianAxis> ChartHorizontalXAxes
    {
        get => _chartHorizontalXAxes;
        set => SetProperty(ref _chartHorizontalXAxes, value);
    }

    public IEnumerable<ICartesianAxis> ChartHorizontalYAxes
    {
        get => _chartHorizontalYAxes;
        set => SetProperty(ref _chartHorizontalYAxes, value);
    }

    public bool IsPieChartSelected =>
        string.Equals(SelectedChartType, nameof(ChartDisplayKind.Pie), StringComparison.Ordinal)
        || string.Equals(SelectedChartType, nameof(ChartDisplayKind.Donut), StringComparison.Ordinal);

    public bool IsCartesianChartSelected => !IsPieChartSelected;

    public bool IsHorizontalChartSelected => SelectedChartType is nameof(ChartDisplayKind.Bar) or nameof(ChartDisplayKind.StackedBar);

    public bool IsVerticalChartSelected => IsCartesianChartSelected && !IsHorizontalChartSelected;

    internal ChartProjection? CurrentChartProjection { get; set; }

    internal string LastExecutionScriptText { get; set; } = string.Empty;

    public event EventHandler? ChartTypeChanged;

    public bool HasChartData => ChartDataRows.Count > 0;

    private bool _isBusy;
    internal long ExecutionRevision { get; private set; }

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (value && !_isBusy)
                ExecutionRevision++;
            if (SetProperty(ref _isBusy, value))
            {
                if (value)
                {
                    CancelProviderAddress();
                    ClearInspectorDrill();
                }
                NotifyProviderNavigation();
                OnPropertyChanged(nameof(CanManageBreakpoints));
                OnPropertyChanged(nameof(CanEditBreakpointActions));
                OnPropertyChanged(nameof(IsDebuggerRunning));
                OnPropertyChanged(nameof(CanBrowseDebuggerStopHistory));
                OnPropertyChanged(nameof(DebuggerStateSummary));
                OnPropertyChanged(nameof(DebuggerFooterStatus));
            }
        }
    }

    public bool CanManageBreakpoints => !IsBusy || IsDebuggerStopped;

    public bool CanEditBreakpointActions => !IsWatchResumePending && (IsDebuggerStopped
        ? CurrentDebuggerStop is { StopId: > 0, IsAttachedRunspace: false }
        : !IsBusy && CurrentDebuggerStop is null);

    public bool IsDebuggerRunning => IsBusy && !IsDebuggerStopped;

    private bool _isDebuggerPausePending;

    public bool IsDebuggerPausePending
    {
        get => _isDebuggerPausePending;
        internal set
        {
            if (SetProperty(ref _isDebuggerPausePending, value))
            {
                OnPropertyChanged(nameof(DebuggerStateSummary));
                OnPropertyChanged(nameof(DebuggerFooterStatus));
            }
        }
    }

    private bool _isDebuggerStopped;

    public bool IsDebuggerStopped
    {
        get => _isDebuggerStopped;
        set
        {
            if (value)
            {
                SetInspectorSelectionLock(false);
            }
            if (SetProperty(ref _isDebuggerStopped, value))
            {
                if (value) CancelProviderAddress();
                NotifyProviderNavigation();
                OnPropertyChanged(nameof(CanManageBreakpoints));
                OnPropertyChanged(nameof(CanEditBreakpointActions));
                OnPropertyChanged(nameof(IsDebuggerRunning));
                OnPropertyChanged(nameof(CanBrowseDebuggerStopHistory));
                OnPropertyChanged(nameof(CommandInputWatermark));
                OnPropertyChanged(nameof(CommandInputModeLabel));
                OnPropertyChanged(nameof(ConsoleInputMaximumHeight));
                OnPropertyChanged(nameof(CommandRunButtonText));
                OnPropertyChanged(nameof(CommandDebugButtonText));
                OnPropertyChanged(nameof(DebuggerStateSummary));
                OnPropertyChanged(nameof(DebuggerFooterStatus));
                OnPropertyChanged(nameof(WatchInteractionHint));
                NotifyInspectorSelectionLockAvailability();
                NotifyDebuggerLocalRowsChanged();
            }
        }
    }

    private OutputEntryViewModel? _selectedOutput;

    public OutputEntryViewModel? SelectedOutput
    {
        get => _selectedOutput;
        set => SetProperty(ref _selectedOutput, value);
    }

    private DebuggerVariableViewModel? _selectedDebuggerLocal;

    public DebuggerVariableViewModel? SelectedDebuggerLocal
    {
        get => _selectedDebuggerLocal;
        set => SetProperty(ref _selectedDebuggerLocal, value);
    }

    private DebuggerWatchEntryViewModel? _selectedWatchEntry;

    public DebuggerWatchEntryViewModel? SelectedWatchEntry
    {
        get => _selectedWatchEntry;
        set
        {
            if (SetProperty(ref _selectedWatchEntry, value))
            {
                OnPropertyChanged(nameof(SelectedVisibleWatchEntry));
                OnPropertyChanged(nameof(DebuggerWatchSummary));
            }
        }
    }

    internal void NotifyDebuggerWatchStateChanged()
    {
        OnPropertyChanged(nameof(DebuggerWatchSummary));
        OnPropertyChanged(nameof(DebuggerPinnedWatchSummary));
        OnPropertyChanged(nameof(DebuggerStateSummary));
    }

    private DebuggerWatchEntryViewModel? _editingWatchEntry;

    public DebuggerWatchEntryViewModel? EditingWatchEntry
    {
        get => _editingWatchEntry;
        set
        {
            if (SetProperty(ref _editingWatchEntry, value))
            {
                OnPropertyChanged(nameof(WatchActionText));
            }
        }
    }

    private DebuggerCallStackFrameViewModel? _selectedCallStackFrame;

    public DebuggerCallStackFrameViewModel? SelectedCallStackFrame
    {
        get => _selectedCallStackFrame;
        set
        {
            if (ReferenceEquals(_selectedCallStackFrame, value))
            {
                return;
            }

            if (_selectedCallStackFrame is not null)
            {
                _selectedCallStackFrame.IsSelected = false;
            }

            if (SetProperty(ref _selectedCallStackFrame, value))
            {
                if (_selectedCallStackFrame is not null)
                {
                    _selectedCallStackFrame.IsSelected = true;
                }

                OnPropertyChanged(nameof(DebuggerFrameSummary));
                OnPropertyChanged(nameof(DebuggerStateSummary));
            }
        }
    }

    private ProviderItemViewModel? _selectedProvider;

    public ProviderItemViewModel? SelectedProvider
    {
        get => _selectedProvider;
        set
        {
            if (SetProperty(ref _selectedProvider, value)) OnPropertyChanged(nameof(CanGoUpProviderAddress));
        }
    }

    private ProviderItemViewModel? _selectedProviderChild;

    public ProviderItemViewModel? SelectedProviderChild
    {
        get => _selectedProviderChild;
        set => SetProperty(ref _selectedProviderChild, value is not null && HasVisibleProviderChild(value) ? value : null);
    }

    private CompletionSuggestionViewModel? _selectedCommandSuggestion;

    public CompletionSuggestionViewModel? SelectedCommandSuggestion
    {
        get => _selectedCommandSuggestion;
        set => SetProperty(ref _selectedCommandSuggestion, value);
    }

    private InspectorTargetViewModel? _selectedInspectorTarget;

    public InspectorTargetViewModel? SelectedInspectorTarget
    {
        get => _selectedInspectorTarget;
        set
        {
            if (!ReferenceEquals(_selectedInspectorTarget, value))
            {
                SetInspectorSelectionLock(false);
                SetProperty(ref _selectedInspectorTarget, value);
                OnInspectorDrillTargetChanged();
                NotifyInspectorSelectionLockAvailability();
            }
        }
    }

    private ResultGroupViewModel? _selectedResultGroup;

    public ResultGroupViewModel? SelectedResultGroup
    {
        get => _selectedResultGroup;
        set => SetProperty(ref _selectedResultGroup, value);
    }

    private HierarchicalResultNodeViewModel? _selectedHierarchicalResultNode;

    public HierarchicalResultNodeViewModel? SelectedHierarchicalResultNode
    {
        get => _selectedHierarchicalResultNode;
        set => SetProperty(ref _selectedHierarchicalResultNode, value);
    }

    private ResultTableRow? _selectedResultRow;

    public ResultTableRow? SelectedResultRow
    {
        get => _selectedResultRow;
        set => SetProperty(ref _selectedResultRow, value);
    }

    private ResultExplorerMode _selectedResultExplorerMode = ResultExplorerMode.Grouped;

    public ResultExplorerMode SelectedResultExplorerMode
    {
        get => _selectedResultExplorerMode;
        set
        {
            if (SetProperty(ref _selectedResultExplorerMode, value))
            {
                OnPropertyChanged(nameof(IsGroupedResultsMode));
                OnPropertyChanged(nameof(IsHierarchicalResultsMode));
                OnPropertyChanged(nameof(ShowGroupedResults));
                OnPropertyChanged(nameof(ShowHierarchicalResults));
                OnPropertyChanged(nameof(SelectedResultExplorerModeIndex));
            }
        }
    }

    public bool IsGroupedResultsMode => SelectedResultExplorerMode == ResultExplorerMode.Grouped;

    public bool IsHierarchicalResultsMode
    {
        get => SelectedResultExplorerMode == ResultExplorerMode.Hierarchical;
        set => SelectedResultExplorerMode = value ? ResultExplorerMode.Hierarchical : ResultExplorerMode.Grouped;
    }

    public int SelectedResultExplorerModeIndex
    {
        get => (int)SelectedResultExplorerMode;
        set
        {
            var mode = Enum.IsDefined(typeof(ResultExplorerMode), value)
                ? (ResultExplorerMode)value
                : ResultExplorerMode.Grouped;
            SelectedResultExplorerMode = mode;
        }
    }

    private string _inspectorSearchText = string.Empty;

    public string InspectorSearchText
    {
        get => _inspectorSearchText;
        set => SetProperty(ref _inspectorSearchText, value ?? string.Empty);
    }

    private InspectorNameOrder _inspectorNameOrder;

    public InspectorNameOrder InspectorNameOrder
    {
        get => _inspectorNameOrder;
        private set
        {
            if (SetProperty(ref _inspectorNameOrder, value))
            {
                OnPropertyChanged(nameof(InspectorNameOrderInstruction));
            }
        }
    }

    public string InspectorNameOrderInstruction => InspectorNameOrder switch
    {
        InspectorNameOrder.Ascending => "Properties are sorted A to Z. Sort Z to A.",
        InspectorNameOrder.Descending => "Properties are sorted Z to A. Restore capture order.",
        _ => "Properties are in capture order. Sort A to Z."
    };

    internal void CycleInspectorNameOrder() => InspectorNameOrder = InspectorNameOrder switch
    {
        InspectorNameOrder.Ascending => InspectorNameOrder.Descending,
        InspectorNameOrder.Descending => InspectorNameOrder.Captured,
        _ => InspectorNameOrder.Ascending
    };

    internal IReadOnlyList<PropertyEntryViewModel> CapturedInspectorEntries { get; set; } = [];
    internal bool IsUpdatingInspectorSelection { get; set; }

    public string InspectorFilterCount
    {
        get
        {
            var filter = InspectorSearchText.Trim();
            if (filter.Length == 0 || CurrentInspectorSnapshot is null) return string.Empty;
            var nested = InspectorSheetItems.OfType<InspectorInlineRowViewModel>().Count(row => row.IsFilterMatch);
            if (nested == 0) return $"{InspectorEntries.Count}/{CapturedInspectorEntries.Count}";
            var count = nested + InspectorEntries.Count(entry => MatchesInspectorFilter(filter, entry.Name, entry.TypeName, entry.DisplayValue));
            return count == 1 ? "1 match" : $"{count} matches";
        }
    }

    public bool HasNoMatchingInspectorEntries =>
        CurrentInspectorSnapshot is not null && !string.IsNullOrWhiteSpace(InspectorSearchText) && InspectorEntries.Count == 0 &&
        !InspectorSheetItems.OfType<InspectorInlineRowViewModel>().Any(row => row.IsFilterMatch);

    internal void NotifyInspectorFilterProjection()
    {
        OnPropertyChanged(nameof(InspectorFilterCount));
        OnPropertyChanged(nameof(HasNoMatchingInspectorEntries));
        OnPropertyChanged(nameof(HasNoMatchingInspectorTreeNodes));
        OnPropertyChanged(nameof(HasInspectorTreeSearchMatches));
    }

    private string _inspectorSourceLabel = "No object selected.";

    public string InspectorSourceLabel
    {
        get => _inspectorSourceLabel;
        set => SetProperty(ref _inspectorSourceLabel, value);
    }

    private string _inspectorSourceDetailText = string.Empty;

    public string InspectorSourceDetailText
    {
        get => _inspectorSourceDetailText;
        set => SetProperty(ref _inspectorSourceDetailText, value);
    }

    private string _inspectorTypeName = string.Empty;

    public string InspectorTypeName
    {
        get => _inspectorTypeName;
        set => SetProperty(ref _inspectorTypeName, value);
    }

    private string _inspectorPreviewText = string.Empty;

    public string InspectorPreviewText
    {
        get => _inspectorPreviewText;
        set => SetProperty(ref _inspectorPreviewText, value);
    }

    private string _inspectorStatsText = string.Empty;

    public string InspectorStatsText
    {
        get => _inspectorStatsText;
        set => SetProperty(ref _inspectorStatsText, value);
    }

    private string _inspectorRawText = string.Empty;

    public string InspectorRawText
    {
        get => _inspectorRawText;
        set => SetProperty(ref _inspectorRawText, value);
    }

    private PropertyEntryViewModel? _selectedInspectorEntry;

    public PropertyEntryViewModel? SelectedInspectorEntry
    {
        get => _selectedInspectorEntry;
        set
        {
            if (SetProperty(ref _selectedInspectorEntry, value))
            {
                OnPropertyChanged(nameof(ActiveInspectorEntry));
                NotifyInlineSheetSelection();
            }
        }
    }

    public PropertyEntryViewModel? ActiveInspectorEntry =>
        InspectorSelectionSource == InspectorSelectionOrigin.Sheet ? SelectedInspectorEntry : null;

    private InspectorSelectionOrigin _inspectorSelectionSource;

    internal InspectorSelectionOrigin InspectorSelectionSource
    {
        get => _inspectorSelectionSource;
        set
        {
            if (SetProperty(ref _inspectorSelectionSource, value))
            {
                OnPropertyChanged(nameof(ActiveInspectorEntry));
            }
        }
    }

    private PropertyNodeViewModel? _selectedPropertyNode;

    public PropertyNodeViewModel? SelectedPropertyNode
    {
        get => _selectedPropertyNode;
        set => SetProperty(ref _selectedPropertyNode, value);
    }

    private string _selectedPropertyName = "Select a property node to inspect it.";

    public string SelectedPropertyName
    {
        get => _selectedPropertyName;
        set => SetProperty(ref _selectedPropertyName, value);
    }

    private string _selectedPropertyTypeName = string.Empty;

    public string SelectedPropertyTypeName
    {
        get => _selectedPropertyTypeName;
        set => SetProperty(ref _selectedPropertyTypeName, value);
    }

    private string _selectedPropertyValue = string.Empty;

    public string SelectedPropertyValue
    {
        get => _selectedPropertyValue;
        set => SetProperty(ref _selectedPropertyValue, value);
    }

    private string? _selectedPropertyPath;

    public string? SelectedPropertyPath
    {
        get => _selectedPropertyPath;
        internal set => SetProperty(ref _selectedPropertyPath, value);
    }

    private ObjectInspectionSnapshot? _currentInspectorSnapshot;
    internal CancellationTokenSource? InspectionRequest { get; set; }
    internal bool IsReadingInspectorProperty { get; set; }
    internal InspectorTargetViewModel? InspectedTarget { get; set; }
    internal bool InspectorEvaluatesDeferred { get; set; }

    private string _inspectionStatus = string.Empty;

    internal const string DeferredInspectionStatus = "Some reads can run code.";

    public string InspectionStatus
    {
        get => _inspectionStatus;
        set
        {
            if (SetProperty(ref _inspectionStatus, value))
            {
                OnPropertyChanged(nameof(HasInspectionStatus));
                OnPropertyChanged(nameof(HasDeferredInspectionNotice));
            }
        }
    }

    public bool HasInspectionStatus => !string.IsNullOrEmpty(InspectionStatus);
    public bool HasDeferredInspectionNotice => InspectionStatus == DeferredInspectionStatus;
    public bool HasDeferredInspectorReads => CurrentInspectorSnapshot?.HasDeferredReads == true;
    internal ObjectInspectionSnapshot? InspectorSessionSnapshot { get; set; }
    internal (InspectorTargetViewModel Target, InspectorStoredEdit Edit)? InspectorStoredUndo { get; set; }

    public ObjectInspectionSnapshot? CurrentInspectorSnapshot
    {
        get => _currentInspectorSnapshot;
        set
        {
            if (value is null)
            {
                InspectorSessionSnapshot = null;
            }
            if (SetProperty(ref _currentInspectorSnapshot, value))
            {
                OnPropertyChanged(nameof(HasDeferredInspectorReads));
                OnPropertyChanged(nameof(CanCompareInspectorBaseline));
                NotifyInspectorSelectionLockAvailability();
            }
        }
    }

    private object? _currentInspectorRawValue;

    public object? CurrentInspectorRawValue
    {
        get => _currentInspectorRawValue;
        set => SetProperty(ref _currentInspectorRawValue, value);
    }

    private HierarchicalTreeDataGridSource<ResultTreeNodeViewModel>? _groupedResultsTreeSource;

    public HierarchicalTreeDataGridSource<ResultTreeNodeViewModel>? GroupedResultsTreeSource
    {
        get => _groupedResultsTreeSource;
        set => SetProperty(ref _groupedResultsTreeSource, value);
    }

    private HierarchicalTreeDataGridSource<HierarchicalResultNodeViewModel>? _hierarchicalResultsTreeSource;

    public HierarchicalTreeDataGridSource<HierarchicalResultNodeViewModel>? HierarchicalResultsTreeSource
    {
        get => _hierarchicalResultsTreeSource;
        set => SetProperty(ref _hierarchicalResultsTreeSource, value);
    }

    private HierarchicalTreeDataGridSource<ProviderItemViewModel>? _providerTreeSource;

    public HierarchicalTreeDataGridSource<ProviderItemViewModel>? ProviderTreeSource
    {
        get => _providerTreeSource;
        set => SetProperty(ref _providerTreeSource, value);
    }

    private ConsoleTranscriptBlockViewModel? _selectedTranscriptBlock;

    public ConsoleTranscriptBlockViewModel? SelectedTranscriptBlock
    {
        get => _selectedTranscriptBlock;
        set
        {
            if (ReferenceEquals(_selectedTranscriptBlock, value))
            {
                return;
            }

            if (_selectedTranscriptBlock is not null)
            {
                _selectedTranscriptBlock.IsSelected = false;
            }

            if (SetProperty(ref _selectedTranscriptBlock, value) && _selectedTranscriptBlock is not null)
            {
                _selectedTranscriptBlock.IsSelected = true;
            }
        }
    }

    public void ClearChart()
    {
        IsCapturedResultsChart = false;
        SelectedChartDataRow = null;
        ChartDataHistory = null;
        ChartDataRows = [];
        CurrentChartProjection = null;
        ChartSeries = Array.Empty<ISeries>();
        ChartCartesianSeries = Array.Empty<ISeries>();
        ChartHorizontalSeries = Array.Empty<ISeries>();
        ChartPieSeries = Array.Empty<ISeries>();
        ChartXAxes = Array.Empty<ICartesianAxis>();
        ChartYAxes = Array.Empty<ICartesianAxis>();
        ChartHorizontalXAxes = [];
        ChartHorizontalYAxes = [];
        ChartTitle = "Result Chart";
        ChartMaximum = 1;
        ChartPointCount = 0;
        ChartTotal = 0;
        ChartAverage = 0;
        ChartMinimum = 0;
        ChartSummaryText = ChartEmptySummary;
        ChartExportStatus = "Chart export is available when there is data.";
    }

    public void SelectTranscriptBlock(ConsoleTranscriptBlockViewModel? block)
    {
        SelectedTranscriptBlock = block;
    }

    public void SelectLatestTranscriptBlock()
    {
        SelectedTranscriptBlock = TranscriptBlocks.LastOrDefault();
    }

    public void SelectOldestTranscriptBlock()
    {
        SelectedTranscriptBlock = TranscriptBlocks.FirstOrDefault();
    }

    public bool TryMoveTranscriptSelection(int direction)
    {
        if (TranscriptBlocks.Count == 0)
        {
            return false;
        }

        var currentIndex = SelectedTranscriptBlock is null
            ? TranscriptBlocks.Count - 1
            : TranscriptBlocks.IndexOf(SelectedTranscriptBlock);

        if (currentIndex < 0)
        {
            currentIndex = TranscriptBlocks.Count - 1;
        }

        var nextIndex = Math.Clamp(currentIndex + direction, 0, TranscriptBlocks.Count - 1);
        SelectedTranscriptBlock = TranscriptBlocks[nextIndex];
        return true;
    }

    public bool ExpandSelectedTranscriptBlock()
    {
        if (SelectedTranscriptBlock is null)
        {
            return false;
        }

        SelectedTranscriptBlock.IsExpanded = true;
        return true;
    }

    public bool CollapseSelectedTranscriptBlock()
    {
        if (SelectedTranscriptBlock is null)
        {
            return false;
        }

        SelectedTranscriptBlock.IsExpanded = false;
        return true;
    }

    public bool ToggleSelectedTranscriptBlock()
    {
        if (SelectedTranscriptBlock is null)
        {
            return false;
        }

        SelectedTranscriptBlock.IsExpanded = !SelectedTranscriptBlock.IsExpanded;
        return true;
    }
}
