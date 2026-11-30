using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Controls.Selection;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.VisualTree;
using AvaloniaEdit;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.App.ViewModels;

namespace PowerShellAnalyzer.App.Views;

public partial class RunspaceWorkspaceView : UserControl
{
    private MainWindowViewModel? _viewModel;
    private RunspaceTabViewModel? _trackedRunspace;
    private HierarchicalTreeDataGridSource<ResultTreeNodeViewModel>? _trackedGroupedResultsSource;
    private HierarchicalTreeDataGridSource<HierarchicalResultNodeViewModel>? _trackedHierarchicalResultsSource;
    private HierarchicalTreeDataGridSource<ProviderItemViewModel>? _trackedProviderSource;
    private NativeWebView? _htmlWebView;
    private bool _htmlWebViewUnavailable;

    public RunspaceWorkspaceView()
    {
        InitializeComponent();
        ConfigureXmlViewer();
        HtmlPaneHost.AttachedToVisualTree += (_, _) => SyncHtmlSurface();
        CommandBox.KeyDown += OnCommandBoxKeyDown;
        CommandBox.GetObservable(TextBox.CaretIndexProperty).Subscribe(OnCommandBoxCaretIndexChanged);
        TranscriptHistoryList.SelectionChanged += OnTranscriptHistorySelectionChanged;
        TranscriptHistoryList.AddHandler(KeyDownEvent, OnTranscriptHistoryKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        SuggestionList.DoubleTapped += OnSuggestionListDoubleTapped;
        SuggestionList.KeyDown += OnSuggestionListKeyDown;
        DataContextChanged += OnDataContextChanged;
    }

    private void ConfigureXmlViewer()
    {
        XmlEditor.IsReadOnly = true;
        XmlEditor.ShowLineNumbers = true;
        XmlEditor.SyntaxHighlighting = XmlSyntaxHighlighting.GetDefinition();
        XmlEditor.Options.HighlightCurrentLine = true;
    }

    private void SyncXmlSurface()
    {
        var text = _trackedRunspace?.XmlText ?? string.Empty;
        if (!string.Equals(XmlEditor.Text, text, StringComparison.Ordinal))
        {
            XmlEditor.Text = text;
        }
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
            _trackedRunspace.TranscriptBlocks.CollectionChanged -= OnTranscriptBlocksChanged;
            foreach (var block in _trackedRunspace.TranscriptBlocks)
            {
                DetachTranscriptBlock(block);
            }
        }

        AttachGroupedResultsSource(null);
        AttachHierarchicalResultsSource(null);
        AttachProviderSource(null);
        _trackedRunspace = runspace;

        if (_trackedRunspace is not null)
        {
            _trackedRunspace.PropertyChanged += OnTrackedRunspacePropertyChanged;
            _trackedRunspace.TranscriptBlocks.CollectionChanged += OnTranscriptBlocksChanged;
            foreach (var block in _trackedRunspace.TranscriptBlocks)
            {
                AttachTranscriptBlock(block);
            }

            AttachGroupedResultsSource(_trackedRunspace.GroupedResultsTreeSource);
            AttachHierarchicalResultsSource(_trackedRunspace.HierarchicalResultsTreeSource);
            AttachProviderSource(_trackedRunspace.ProviderTreeSource);
        }

        SyncXmlSurface();
        SyncHtmlSurface();
        FollowConsoleOutputToBottom();
    }

    private void OnTrackedRunspacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RunspaceTabViewModel.ConsoleTranscript)
            or nameof(RunspaceTabViewModel.IsBusy)
            or nameof(RunspaceTabViewModel.SelectedTranscriptBlock))
        {
            ScheduleConsoleFollow();
            return;
        }

        if (e.PropertyName == nameof(RunspaceTabViewModel.XmlText))
        {
            SyncXmlSurface();
            return;
        }

        if (e.PropertyName == nameof(RunspaceTabViewModel.HtmlSurfaceVersion))
        {
            SyncHtmlSurface();
            return;
        }

        if (e.PropertyName == nameof(RunspaceTabViewModel.GroupedResultsTreeSource))
        {
            AttachGroupedResultsSource(_trackedRunspace?.GroupedResultsTreeSource);
            return;
        }

        if (e.PropertyName == nameof(RunspaceTabViewModel.HierarchicalResultsTreeSource))
        {
            AttachHierarchicalResultsSource(_trackedRunspace?.HierarchicalResultsTreeSource);
            return;
        }

        if (e.PropertyName == nameof(RunspaceTabViewModel.ProviderTreeSource))
        {
            AttachProviderSource(_trackedRunspace?.ProviderTreeSource);
        }
    }

    private void AttachGroupedResultsSource(HierarchicalTreeDataGridSource<ResultTreeNodeViewModel>? source)
    {
        if (ReferenceEquals(_trackedGroupedResultsSource, source))
        {
            return;
        }

        if (_trackedGroupedResultsSource?.RowSelection is not null)
        {
            _trackedGroupedResultsSource.RowSelection.SelectionChanged -= OnGroupedResultsSelectionChanged;
        }

        _trackedGroupedResultsSource = source;

        if (_trackedGroupedResultsSource?.RowSelection is not null)
        {
            _trackedGroupedResultsSource.RowSelection.SelectionChanged += OnGroupedResultsSelectionChanged;
        }
    }

    private void AttachHierarchicalResultsSource(HierarchicalTreeDataGridSource<HierarchicalResultNodeViewModel>? source)
    {
        if (ReferenceEquals(_trackedHierarchicalResultsSource, source))
        {
            return;
        }

        if (_trackedHierarchicalResultsSource?.RowSelection is not null)
        {
            _trackedHierarchicalResultsSource.RowSelection.SelectionChanged -= OnHierarchicalResultsSelectionChanged;
        }

        _trackedHierarchicalResultsSource = source;

        if (_trackedHierarchicalResultsSource?.RowSelection is not null)
        {
            _trackedHierarchicalResultsSource.RowSelection.SelectionChanged += OnHierarchicalResultsSelectionChanged;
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

        if (_trackedProviderSource is not null)
        {
            _trackedProviderSource.RowExpanded -= OnProviderRowExpanded;
            _trackedProviderSource.RowCollapsed -= OnProviderRowCollapsed;
        }

        _trackedProviderSource = source;

        if (_trackedProviderSource?.RowSelection is not null)
        {
            _trackedProviderSource.RowSelection.SelectionChanged += OnProviderSelectionChanged;
        }

        if (_trackedProviderSource is not null)
        {
            _trackedProviderSource.RowExpanded += OnProviderRowExpanded;
            _trackedProviderSource.RowCollapsed += OnProviderRowCollapsed;
        }
    }

    private void OnGroupedResultsSelectionChanged(object? sender, TreeSelectionModelSelectionChangedEventArgs<ResultTreeNodeViewModel> e)
    {
        if (_trackedRunspace is null || _trackedGroupedResultsSource?.RowSelection?.SelectedItem is not ResultTreeNodeViewModel node)
        {
            return;
        }

        _trackedRunspace.SelectedHierarchicalResultNode = null;

        if (node.IsGroup)
        {
            _trackedRunspace.SelectedResultGroup = _trackedRunspace.ResultGroups.FirstOrDefault(
                group => string.Equals(group.Name, node.GroupKey, StringComparison.Ordinal));
            _trackedRunspace.SelectedResultRow = null;
            return;
        }

        _trackedRunspace.SelectedResultGroup = _trackedRunspace.ResultGroups.FirstOrDefault(
            group => group.Items.Any(item => ReferenceEquals(item, node.Row?.Source)));
        _trackedRunspace.SelectedResultRow = node.Row;
    }

    private void OnHierarchicalResultsSelectionChanged(object? sender, TreeSelectionModelSelectionChangedEventArgs<HierarchicalResultNodeViewModel> e)
    {
        if (_trackedRunspace is null || _trackedHierarchicalResultsSource?.RowSelection?.SelectedItem is not HierarchicalResultNodeViewModel node)
        {
            return;
        }

        _trackedRunspace.SelectedResultGroup = null;
        _trackedRunspace.SelectedResultRow = null;
        _trackedRunspace.SelectedHierarchicalResultNode = node;
    }

    private void OnProviderSelectionChanged(object? sender, TreeSelectionModelSelectionChangedEventArgs<ProviderItemViewModel> e)
    {
        if (_trackedRunspace is null || _trackedProviderSource?.RowSelection?.SelectedItem is not ProviderItemViewModel item || item.IsPlaceholder)
        {
            return;
        }

        _trackedRunspace.SelectedProvider = item;
    }

    private void OnProviderRowExpanded(object? sender, RowEventArgs<HierarchicalRow<ProviderItemViewModel>> e)
    {
        if (_trackedRunspace is null)
        {
            return;
        }

        var item = e.Row.Model;
        if (item.IsPlaceholder)
        {
            return;
        }

        item.IsExpanded = true;
        _trackedRunspace.SelectedProvider = item;
    }

    private static void OnProviderRowCollapsed(object? sender, RowEventArgs<HierarchicalRow<ProviderItemViewModel>> e)
    {
        if (!e.Row.Model.IsPlaceholder)
        {
            e.Row.Model.IsExpanded = false;
        }
    }

    private void OnTranscriptBlocksChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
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

    public bool FocusCommandEntry()
    {
        CommandBox.Focus();
        return CommandBox.IsFocused;
    }

    public bool CommandEntryHasFocus => CommandBox.IsFocused || CommandBox.IsKeyboardFocusWithin;

    public string? GetCommandEntryHelpQuery()
    {
        var selectedText = CommandBox.SelectedText?.Trim();
        if (!string.IsNullOrWhiteSpace(selectedText))
        {
            return selectedText;
        }

        return ExtractHelpToken(CommandBox.Text ?? string.Empty, CommandBox.CaretIndex);
    }

    public bool FocusTranscriptHistory(bool latest = false)
    {
        if (_trackedRunspace is null)
        {
            return false;
        }

        if (latest)
        {
            _trackedRunspace.SelectLatestTranscriptBlock();
        }

        TranscriptHistoryList.Focus();
        BringSelectedTranscriptBlockIntoView();
        return TranscriptHistoryList.IsFocused;
    }

    private async void FollowConsoleOutputToBottom()
    {
        if (_trackedRunspace?.TranscriptBlocks.LastOrDefault() is { } latestBlock)
        {
            TranscriptHistoryList.ScrollIntoView(latestBlock);
        }

        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Render);
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);

        ApplyTranscriptScrollToBottom();

        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Render);
        ApplyTranscriptScrollToBottom();
    }

    private void ApplyTranscriptScrollToBottom()
    {
        var scrollViewer = FindTranscriptScrollViewer();
        if (scrollViewer is null)
        {
            return;
        }

        var scrollY = Math.Max(scrollViewer.Extent.Height - scrollViewer.Viewport.Height, 0);
        scrollViewer.Offset = new Vector(scrollViewer.Offset.X, scrollY);
    }

    private ScrollViewer? FindTranscriptScrollViewer()
    {
        return TranscriptHistoryList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
    }

    private void AttachTranscriptBlock(ConsoleTranscriptBlockViewModel block)
    {
        block.PropertyChanged += OnTranscriptBlockPropertyChanged;
        block.Entries.CollectionChanged += OnTranscriptEntriesChanged;
    }

    private void DetachTranscriptBlock(ConsoleTranscriptBlockViewModel block)
    {
        block.PropertyChanged -= OnTranscriptBlockPropertyChanged;
        block.Entries.CollectionChanged -= OnTranscriptEntriesChanged;
    }

    private void OnTranscriptBlockPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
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
        ScheduleConsoleFollow();
    }

    private void ScheduleConsoleFollow()
    {
        _ = Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_trackedRunspace?.SelectedTranscriptBlock is null ||
                ReferenceEquals(_trackedRunspace.SelectedTranscriptBlock, _trackedRunspace.TranscriptBlocks.LastOrDefault()))
            {
                FollowConsoleOutputToBottom();
            }
            else
            {
                BringSelectedTranscriptBlockIntoView();
            }
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    private async void OnCommandBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        if (sender is not TextBox commandBox)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (viewModel.RunCommandCommand.CanExecute(null))
            {
                await viewModel.RunCommandCommand.ExecuteAsync(null);
            }

            return;
        }

        if (e.Key == Key.Space && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            await viewModel.ForceRefreshCommandSuggestionsAsync().ConfigureAwait(true);
            return;
        }

        if (e.Key == Key.Tab)
        {
            var result = viewModel.ApplySelectedCommandSuggestion(commandBox.CaretIndex);
            if (result is not null)
            {
                commandBox.CaretIndex = result.CaretIndex;
                e.Handled = true;
            }

            return;
        }

        if (e.Key == Key.Up)
        {
            e.Handled = viewModel.TryMoveCommandHistory(-1);
        }
        else if (e.Key == Key.Down)
        {
            e.Handled = viewModel.TryMoveCommandHistory(1);
        }
    }

    private void OnSuggestionListDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            var result = viewModel.ApplySelectedCommandSuggestion(CommandBox.CaretIndex);
            if (result is not null)
            {
                CommandBox.CaretIndex = result.CaretIndex;
            }
        }
    }

    private void OnSuggestionListKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        if (e.Key is Key.Enter or Key.Tab)
        {
            var result = viewModel.ApplySelectedCommandSuggestion(CommandBox.CaretIndex);
            if (result is not null)
            {
                CommandBox.CaretIndex = result.CaretIndex;
                e.Handled = true;
            }
        }
    }

    private void OnCommandBoxCaretIndexChanged(int caretIndex)
    {
        if (_trackedRunspace is not null)
        {
            _trackedRunspace.CommandCaretIndex = caretIndex;
        }
    }

    private static string? ExtractHelpToken(string text, int caretIndex)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var offset = Math.Clamp(caretIndex, 0, text.Length);
        if (offset == text.Length && offset > 0)
        {
            offset--;
        }

        if (offset < text.Length && !IsHelpTokenCharacter(text[offset]) && offset > 0 && IsHelpTokenCharacter(text[offset - 1]))
        {
            offset--;
        }

        if (offset < 0 || offset >= text.Length || !IsHelpTokenCharacter(text[offset]))
        {
            return null;
        }

        var start = offset;
        while (start > 0 && IsHelpTokenCharacter(text[start - 1]))
        {
            start--;
        }

        var end = offset;
        while (end + 1 < text.Length && IsHelpTokenCharacter(text[end + 1]))
        {
            end++;
        }

        var token = text[start..(end + 1)].Trim();
        if (string.IsNullOrWhiteSpace(token) ||
            token.StartsWith('$') ||
            token.Contains('.') ||
            token.Contains("::", StringComparison.Ordinal))
        {
            return null;
        }

        return token.Trim('(', ')', '[', ']', '{', '}', ',', ';', '|', '"', '\'');
    }

    private static bool IsHelpTokenCharacter(char value)
    {
        return char.IsLetterOrDigit(value) || value is '-' or '_' or '\\' or '.';
    }

    private void OnTranscriptHistorySelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_trackedRunspace is not null)
        {
            _trackedRunspace.SelectTranscriptBlock(TranscriptHistoryList.SelectedItem as ConsoleTranscriptBlockViewModel);
        }

        BringSelectedTranscriptBlockIntoView();
    }

    private void BringSelectedTranscriptBlockIntoView()
    {
        if (_trackedRunspace?.SelectedTranscriptBlock is null)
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

    private async void OnHelpRelatedLinkClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel || sender is not Control control)
        {
            return;
        }

        if (control.Tag is string uri && !string.IsNullOrWhiteSpace(uri))
        {
            await viewModel.OpenHelpLinkCommand.ExecuteAsync(uri).ConfigureAwait(true);
        }
    }

    private void OnTranscriptHistoryKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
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
