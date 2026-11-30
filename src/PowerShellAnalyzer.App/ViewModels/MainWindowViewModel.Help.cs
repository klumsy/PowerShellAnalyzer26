using Avalonia.Threading;
using PowerShellAnalyzer.App.Editor;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private Task LoadHelpAsync() =>
        LoadHelpForQueryAsync(SelectedRunspace?.HelpQuery ?? string.Empty, activateHelpTab: false);

    public Task LoadHelpForQueryAsync(string query, bool activateHelpTab = true) =>
        string.IsNullOrWhiteSpace(query) ? Task.CompletedTask
            : LoadHelpRequestAsync(_ => Task.FromResult<string?>(query.Trim()), activateHelpTab);

    internal Task LoadHelpAtCaretAsync(ContextHelpSource source) =>
        LoadHelpRequestAsync(token => Task.Run(source.Resolve, token), activateHelpTab: true);

    private async Task LoadHelpRequestAsync(
        Func<CancellationToken, Task<string?>> resolveQuery, bool activateHelpTab)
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
        string? query = null;
        bool IsCurrent() => !_isDisposing && ReferenceEquals(runspace.HelpRequest, request);

        try
        {
            query = await resolveQuery(request.Token).ConfigureAwait(false);
            var shouldLoad = await Dispatcher.UIThread.InvokeAsync(() =>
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

            // Local aliases, functions, and module help can change inside a runspace.
            var local = await runspace.Session.GetHelpAsync(query, request.Token).ConfigureAwait(false);
            var help = await _onlineHelpEnrichmentService.EnrichAsync(local, request.Token).ConfigureAwait(false);
            await ApplyResultAsync(help, help.HasOnlineEnrichment
                ? $"Loaded help for {help.CommandName} with online examples and prose."
                : help.IsPartialLocalHelp
                    ? $"Loaded partial local help for {help.CommandName}. Open Web Help for the full reference."
                    : $"Loaded help for {help.CommandName}.");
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
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (ReferenceEquals(runspace.HelpRequest, request))
                {
                    runspace.HelpRequest = null;
                }
            });
        }

        Task ApplyResultAsync(HelpContent? help, string status) => Dispatcher.UIThread.InvokeAsync(() =>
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

            runspace.HelpContent = help;
            SetHelpStatus(runspace, status);
        }).GetTask();
    }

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
