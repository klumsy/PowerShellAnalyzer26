using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private async Task ShowHelpTopicsAsync(string? action)
    {
        if (SelectedRunspace is not { } runspace || _isDisposing) return;
        var browser = runspace.HelpBrowser;
        if (action == "toggle" && runspace.SelectedWorkspaceTab == RunspaceWorkspaceTab.Help && browser.IsOpen)
        {
            browser.IsOpen = false;
            browser.Request?.Cancel();
            return;
        }
        runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Help;
        browser.IsOpen = true;
        if (!browser.HasCatalog && (!browser.IsLoading || browser.Request?.IsCancellationRequested == true))
            await LoadHelpTopicsAsync(runspace);
    }

    private Task RefreshHelpTopicsAsync() => SelectedRunspace is { HelpBrowser.IsOpen: true } runspace
        ? LoadHelpTopicsAsync(runspace) : Task.CompletedTask;

    private Task OpenHelpTopicAsync(HelpTopic? topic) => topic is not null && SelectedRunspace?.HelpBrowser.Owns(topic) == true
        ? LoadHelpForQueryAsync(topic.LookupName) : Task.CompletedTask;

    private async Task LoadHelpTopicsAsync(RunspaceTabViewModel runspace)
    {
        var browser = runspace.HelpBrowser;
        if (_isDisposing || runspace.IsBusy || runspace.IsDebuggerStopped)
        {
            browser.Status = "Wait for the runspace to be idle, then refresh the topic list.";
            return;
        }
        using var request = new CancellationTokenSource();
        var previous = browser.Request;
        browser.Request = request;
        previous?.Cancel();
        browser.IsLoading = true;
        browser.Status = "Reading available topics...";
        try
        {
            var topics = await runspace.Session.ListHelpTopicsAsync(request.Token).ConfigureAwait(false);
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (IsCurrent() && browser.IsOpen) browser.ReplaceCatalog(topics);
            });
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (IsCurrent()) browser.Status = $"Could not list topics. {error.Message}";
            });
        }
        finally
        {
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (!ReferenceEquals(browser.Request, request)) return;
                browser.Request = null;
                browser.IsLoading = false;
                if (browser.Status == "Reading available topics...") browser.UpdateSummary();
            });
        }

        bool IsCurrent() => !_isDisposing && !request.IsCancellationRequested && ReferenceEquals(browser.Request, request);
    }

    private void NavigateHelp(int direction)
    {
        if (SelectedRunspace is not { } runspace || runspace.HelpBrowser.Navigate(direction) is not { } article) return;
        runspace.HelpRequest?.Cancel();
        runspace.HelpRequest = null;
        runspace.HelpBrowser.IsOpen = false;
        runspace.HelpQuery = article.Query;
        runspace.HelpContent = article;
        SetHelpStatus(runspace, DescribeLoadedHelp(article));
    }

    private Task LoadHelpAsync() =>
        LoadHelpForQueryAsync(SelectedRunspace?.HelpQuery ?? string.Empty, activateHelpTab: false);

    public Task LoadHelpForQueryAsync(string query, bool activateHelpTab = true) =>
        string.IsNullOrWhiteSpace(query) ? Task.CompletedTask
            : LoadHelpRequestAsync(_ => Task.FromResult<ContextHelpTarget?>(new(query.Trim())), activateHelpTab);

    internal Task LoadHelpAtCaretAsync(ContextHelpSource source, bool fromEditor = false)
    {
        if (!fromEditor || SelectedDocument is not { } document || document.Text != source.Text || SelectedRunspace is not { } runspace)
            return LoadHelpRequestAsync(token => Task.Run(source.ResolveTarget, token), activateHelpTab: true);

        var revision = document.TextRevision;
        var executionRevision = runspace.ExecutionRevision;
        var sourcePath = document.SourcePath;
        var label = document.Title;
        var root = WorkspaceFolderPath;
        var workspaceRevision = DefinitionWorkspaceRevision;
        var workspace = Path.IsPathFullyQualified(root) && sourcePath is not null && Path.IsPathFullyQualified(sourcePath);
        var snapshots = workspace ? Documents.Where(entry => !ReferenceEquals(entry, document) && entry.SourcePath is not null)
            .Select(entry => (Document: entry, Snapshot: new WorkspaceScriptSnapshot(entry.SourcePath!, entry.Text, entry.TextRevision))).ToArray() : [];
        return LoadHelpRequestAsync(token => Task.Run(source.ResolveTarget, token), activateHelpTab: true,
            readSource: (target, token) => target.CommandOffset is not { } offset ? Task.FromResult<HelpContent?>(null) :
                runspace.Session.GetSourceHelpAsync(new(source.Text, label, target.Query, offset, workspace
                    ? new(root, new(sourcePath!, source.Text, revision), offset, snapshots.Select(item => item.Snapshot).ToArray())
                    : null), token),
            sourceIsCurrent: () => ReferenceEquals(SelectedDocument, document) && document.TextRevision == revision &&
                document.SourcePath == sourcePath && runspace.ExecutionRevision == executionRevision && !runspace.IsBusy && !runspace.IsDebuggerStopped &&
                (!workspace || (DefinitionWorkspaceRevision == workspaceRevision && WorkspaceFolderPath == root &&
                    snapshots.All(entry => Documents.Contains(entry.Document) && entry.Document.TextRevision == entry.Snapshot.Revision &&
                        entry.Document.SourcePath == entry.Snapshot.SourcePath))));
    }

    private async Task LoadHelpRequestAsync(
        Func<CancellationToken, Task<ContextHelpTarget?>> resolveTarget, bool activateHelpTab,
        Func<ContextHelpTarget, CancellationToken, Task<HelpContent?>>? readSource = null, Func<bool>? sourceIsCurrent = null)
    {
        if (SelectedRunspace is not { } runspace || _isDisposing)
        {
            return;
        }

        using var request = new CancellationTokenSource();
        var previous = runspace.HelpRequest;
        runspace.HelpRequest = request;
        previous?.Cancel();
        var originalQuery = runspace.HelpQuery;
        var originalTab = runspace.SelectedWorkspaceTab;
        ContextHelpTarget? target = null;
        string? query = null;
        bool IsCurrent() => !_isDisposing && ReferenceEquals(runspace.HelpRequest, request);

        try
        {
            target = await resolveTarget(request.Token).ConfigureAwait(false);
            query = target?.Query;
            var shouldLoad = await _uiDispatcher.InvokeAsync(() =>
            {
                if (!IsCurrent() || runspace.HelpQuery != originalQuery)
                {
                    return false;
                }

                if (query is null)
                {
                    SetHelpStatus(runspace, "No PowerShell help topic found at the current caret.");
                    return false;
                }

                if (runspace.IsBusy || runspace.IsDebuggerStopped)
                {
                    SetHelpStatus(runspace, runspace.IsDebuggerStopped
                        ? "Resume or stop debugging before loading PowerShell help."
                        : "Wait for the current command to finish before loading PowerShell help.");
                    return false;
                }

                if (sourceIsCurrent?.Invoke() == false) return false;

                runspace.HelpBrowser.IsOpen = false;
                runspace.HelpBrowser.Request?.Cancel();
                runspace.HelpQuery = query;
                runspace.HelpContent = null;
                if (activateHelpTab && ReferenceEquals(SelectedRunspace, runspace) &&
                    runspace.SelectedWorkspaceTab == originalTab)
                {
                    runspace.SelectedWorkspaceTab = RunspaceWorkspaceTab.Help;
                }

                SetHelpStatus(runspace, $"Loading help for {query}...");
                return true;
            });

            if (!shouldLoad || query is null)
            {
                return;
            }

            if (target is not null && readSource is not null &&
                await readSource(target, request.Token).ConfigureAwait(false) is { } source)
            {
                await ApplyResultAsync(source, DescribeLoadedHelp(source), visit: true);
                return;
            }

            if (sourceIsCurrent is not null && !await _uiDispatcher.InvokeAsync(sourceIsCurrent))
            {
                await ApplyResultAsync(null, "The source changed. Press F1 again.");
                return;
            }

            // Local aliases, functions, and module help can change inside a runspace.
            var local = await runspace.Session.GetHelpAsync(query, request.Token).ConfigureAwait(false);
            await ApplyResultAsync(local, DescribeLoadedHelp(local), visit: true);
            var help = await _onlineHelpEnrichmentService.EnrichAsync(local, request.Token).ConfigureAwait(false);
            if (!ReferenceEquals(help, local)) await ApplyResultAsync(help, DescribeLoadedHelp(help), before: local);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            await ApplyResultAsync(null, $"Could not load PowerShell help. {error.Message}");
        }
        finally
        {
            await _uiDispatcher.InvokeAsync(() =>
            {
                if (ReferenceEquals(runspace.HelpRequest, request))
                {
                    runspace.HelpRequest = null;
                }
            });
        }

        Task ApplyResultAsync(HelpContent? help, string status, bool visit = false, HelpContent? before = null) => _uiDispatcher.InvokeAsync(() =>
        {
            if (!IsCurrent())
            {
                return;
            }

            if (runspace.HelpQuery != (query ?? originalQuery))
            {
                SetHelpStatus(runspace, "Load help to search for the new topic.");
                return;
            }

            if (sourceIsCurrent?.Invoke() == false)
            {
                SetHelpStatus(runspace, "The source changed. Press F1 again.");
                return;
            }

            if (help is not null)
            {
                if (visit) runspace.HelpBrowser.Visit(help, target?.ParameterName);
                else if (before is not null) runspace.HelpBrowser.UpdateVisit(before, help);
            }
            if (help is not null || runspace.HelpContent is null) runspace.HelpContent = help;
            SetHelpStatus(runspace, status);
        }).GetTask();
    }

    private static string DescribeLoadedHelp(HelpContent help) => help.SourceHelpFile is { } file
        ? $"Loaded source help from {file}."
        : help.HasOnlineEnrichment
        ? $"Loaded online reference content for {help.CommandName}."
        : help.IsPartialLocalHelp
            ? $"Local help is incomplete for {help.CommandName}. Open Web Help for the full reference."
            : $"Loaded help for {help.CommandName}.";

    private void SetHelpStatus(RunspaceTabViewModel runspace, string status)
    {
        runspace.HelpStatusText = status;
        if (ReferenceEquals(SelectedRunspace, runspace))
        {
            if (!runspace.IsBusy)
            {
                runspace.StatusText = status;
            }
            StatusText = status;
            OpenHelpOnlineCommand.NotifyCanExecuteChanged();
        }
    }
}
