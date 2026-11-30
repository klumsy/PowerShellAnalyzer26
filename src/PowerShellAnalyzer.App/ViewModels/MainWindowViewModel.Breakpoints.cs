using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    public IAsyncRelayCommand<LineBreakpointViewModel?> ToggleBreakpointEnabledCommand { get; }

    public IAsyncRelayCommand<LineBreakpointViewModel?> RemoveBreakpointCommand { get; }

    private bool CanToggleLineBreakpoint() =>
        SelectedDocument is not null && SelectedRunspace is { CanManageLineBreakpoints: true };

    private bool CanChangeBreakpoint(LineBreakpointViewModel? breakpoint) =>
        breakpoint is not null && SelectedRunspace is { CanManageLineBreakpoints: true } runspace &&
        runspace.LineBreakpoints.Contains(breakpoint);

    internal async Task<string?> ApplyBreakpointConditionAsync(
        RunspaceTabViewModel runspace, LineBreakpointViewModel breakpoint, string condition)
    {
        if (!Runspaces.Contains(runspace) || !runspace.LineBreakpoints.Contains(breakpoint))
        {
            return "That breakpoint no longer exists.";
        }

        if (!runspace.CanManageLineBreakpoints)
        {
            return "Pause or finish the script before changing breakpoints.";
        }

        try
        {
            if (!await runspace.Session.SetLineBreakpointConditionAsync(breakpoint.Id, condition).ConfigureAwait(false))
            {
                return "That breakpoint no longer exists.";
            }

            var action = string.IsNullOrWhiteSpace(condition) ? "cleared" : "updated";
            await PublishBreakpointChangeAsync(runspace, $"Breakpoint condition {action} at line {breakpoint.Line}.").ConfigureAwait(false);
            return null;
        }
        catch (InvalidOperationException exception)
        {
            return exception.Message;
        }
    }

    internal async Task<bool> GoToBreakpointAsync(LineBreakpointViewModel breakpoint)
    {
        try
        {
            if (FindDocumentForPath(breakpoint.Path) is null)
            {
                await OpenDocumentFromPathAsync(breakpoint.Path).ConfigureAwait(false);
            }

            return await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (FindDocumentForPath(breakpoint.Path) is not { } document)
                {
                    return false;
                }

                MoveCaretToLine(document, breakpoint.Line, breakpoint.Column);
                SelectedDocument = document;
                return true;
            });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            await Dispatcher.UIThread.InvokeAsync(() => StatusText = $"Cannot open breakpoint source: {exception.Message}");
            return false;
        }
    }

    private async Task ChangeBreakpointAsync(LineBreakpointViewModel? breakpoint, bool remove)
    {
        if (breakpoint is null || SelectedRunspace is not { } runspace || !CanChangeBreakpoint(breakpoint))
        {
            return;
        }

        var enable = !breakpoint.Enabled;
        try
        {
            var changed = remove
                ? await runspace.Session.RemoveBreakpointAsync(breakpoint.Id).ConfigureAwait(false)
                : await runspace.Session.SetBreakpointEnabledAsync(breakpoint.Id, enable).ConfigureAwait(false);
            var action = remove ? "removed" : enable ? "enabled" : "disabled";
            await PublishBreakpointChangeAsync(runspace, changed
                ? $"Breakpoint {action} at line {breakpoint.Line}."
                : "That breakpoint no longer exists.").ConfigureAwait(false);
        }
        catch (InvalidOperationException exception)
        {
            await PublishBreakpointChangeAsync(runspace, exception.Message).ConfigureAwait(false);
        }
    }

    private async Task PublishBreakpointChangeAsync(RunspaceTabViewModel runspace, string message)
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            RefreshBreakpointDisplay(runspace);
            runspace.StatusText = message;
            if (ReferenceEquals(SelectedRunspace, runspace))
            {
                StatusText = message;
            }
        });
    }

    private void RefreshBreakpointDisplay(RunspaceTabViewModel runspace)
    {
        var breakpoints = runspace.Session.GetBreakpointSnapshot()
            .Where(static breakpoint => breakpoint.Line > 0)
            .OrderBy(static breakpoint => breakpoint.Path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static breakpoint => breakpoint.Line)
            .ThenBy(static breakpoint => breakpoint.Column)
            .ThenBy(static breakpoint => breakpoint.Id)
            .ToArray();

        var ids = breakpoints.Select(static breakpoint => breakpoint.Id).ToHashSet();
        var rows = runspace.LineBreakpoints;
        for (var i = rows.Count - 1; i >= 0; i--)
        {
            if (!ids.Contains(rows[i].Id))
            {
                rows.RemoveAt(i);
            }
        }

        for (var i = 0; i < breakpoints.Length; i++)
        {
            var breakpoint = breakpoints[i];
            if (i < rows.Count && rows[i].Id == breakpoint.Id)
            {
                rows[i].Update(breakpoint);
            }
            else
            {
                rows.Insert(i, new LineBreakpointViewModel(breakpoint));
            }
        }

        var labels = breakpoints.Select(static breakpoint =>
            $"{Path.GetFileName(breakpoint.Path)}:{breakpoint.Line}{(breakpoint.Enabled ? "" : " (disabled)")}");
        if (!runspace.ActiveBreakpoints.SequenceEqual(labels))
        {
            runspace.ActiveBreakpoints.Clear();
            foreach (var label in labels)
            {
                runspace.ActiveBreakpoints.Add(label);
            }
        }

        if (ReferenceEquals(SelectedRunspace, runspace))
        {
            ApplyBreakpointLinesToDocuments(breakpoints);
        }
    }

    private void ApplyBreakpointLinesToDocuments(IReadOnlyList<BreakpointInfo> breakpoints)
    {
        foreach (var document in Documents)
        {
            var lines = breakpoints.Where(breakpoint => IsBreakpointForDocument(document, breakpoint.Path))
                .GroupBy(static breakpoint => breakpoint.Line)
                .OrderBy(static group => group.Key)
                .ToArray();

            var disabled = lines.Where(static group => group.All(static breakpoint => !breakpoint.Enabled))
                .Select(static group => group.Key).ToArray();
            if (!document.DisabledBreakpointLines.SequenceEqual(disabled))
            {
                document.DisabledBreakpointLines = disabled;
            }

            if (!document.BreakpointLines.SequenceEqual(lines.Select(static group => group.Key)))
            {
                document.BreakpointLines.Clear();
                foreach (var line in lines)
                {
                    document.BreakpointLines.Add(line.Key);
                }
            }
        }
    }
}
