using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal const string BreakpointEditorContextChanged = "The breakpoint or its debugger context changed. Close and reopen this editor.";
    private const string BreakpointChangeContextChanged = "The breakpoint or its debugger context changed. Try again while idle or paused locally.";

    public IAsyncRelayCommand<BreakpointViewModel?> ToggleBreakpointEnabledCommand { get; }

    public IAsyncRelayCommand ToggleWorkspaceBreakpointMuteCommand { get; }

    public IAsyncRelayCommand<BreakpointViewModel?> RemoveBreakpointCommand { get; }

    private bool CanToggleLineBreakpoint() =>
        !_documentFileOperationInProgress && SelectedDocument is not null &&
        SelectedRunspace is { IsUpdatingReloadedBreakpoints: false, CanEditBreakpointActions: true };

    private bool CanToggleWorkspaceBreakpointMute() => !_isDisposing &&
        SelectedRunspace is { IsBusy: false, IsDebuggerStopped: false, IsUpdatingReloadedBreakpoints: false };

    private async Task ToggleWorkspaceBreakpointMuteAsync()
    {
        if (!CanToggleWorkspaceBreakpointMute() || SelectedRunspace is not { } runspace)
        {
            return;
        }

        var requestedMute = !runspace.WorkspaceBreakpointsMuted;
        string message;
        try
        {
            message = await runspace.Session.TrySetWorkspaceBreakpointsMutedAsync(requestedMute).ConfigureAwait(false)
                ? requestedMute ? "Workspace breakpoints muted." : "Workspace breakpoints active."
                : "Could not change breakpoint mute. Wait for this runspace to become idle.";
        }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException)
        {
            message = error.Message;
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!_isDisposing && Runspaces.Contains(runspace))
            {
                runspace.NotifyWorkspaceBreakpointMuteChanged();
                RefreshBreakpointDisplay(runspace);
                runspace.StatusText = message;
                if (ReferenceEquals(runspace, SelectedRunspace))
                {
                    StatusText = message;
                }
            }
        });
    }

    private bool CanChangeBreakpoint(BreakpointViewModel? breakpoint) =>
        !_isDisposing && breakpoint is not null && SelectedRunspace is { CanEditBreakpointActions: true } runspace &&
        runspace.Breakpoints.Contains(breakpoint);

    internal async Task AddEditorBreakpointAsync(BreakpointKind kind, string target)
    {
        if (SelectedRunspace is not { } runspace)
        {
            return;
        }

        var (_, error) = await AddNamedBreakpointAsync(runspace, kind, target, VariableBreakpointAccess.Write, sourcePath: null);
        if (error is not null)
        {
            await PublishBreakpointChangeAsync(runspace, error);
        }
    }

    internal async Task<(BreakpointViewModel? Row, string? Error)> AddNamedBreakpointAsync(
        RunspaceTabViewModel runspace, BreakpointKind kind, string target, VariableBreakpointAccess access, string? sourcePath)
    {
        if (!Runspaces.Contains(runspace))
        {
            return (null, "That runspace no longer exists.");
        }
        if (CaptureBreakpointEditContext(runspace) is not { } context)
        {
            return (null, BreakpointChangeContextChanged);
        }

        try
        {
            var breakpoint = await runspace.Session.TryAddNamedBreakpointAsync(kind, target, access, sourcePath, context).ConfigureAwait(false);
            if (breakpoint is null)
            {
                return (null, BreakpointChangeContextChanged);
            }
            return await Dispatcher.UIThread.InvokeAsync<(BreakpointViewModel?, string?)>(() =>
            {
                if (!Runspaces.Contains(runspace))
                {
                    return (null, "That runspace no longer exists.");
                }

                RefreshBreakpointDisplay(runspace);
                var row = runspace.Breakpoints.FirstOrDefault(item => item.Id == breakpoint.Id);
                if (row is null)
                {
                    return (null, "That breakpoint no longer exists.");
                }
                var message = $"Breakpoint set: {row.Trigger}.";
                runspace.StatusText = message;
                if (ReferenceEquals(SelectedRunspace, runspace))
                {
                    StatusText = message;
                }
                return (row, null);
            });
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return (null, exception.Message);
        }
    }

    internal Task<string?> ApplyBreakpointConditionAsync(
        RunspaceTabViewModel runspace, BreakpointViewModel breakpoint, string condition) =>
        ApplyBreakpointPolicyAsync(runspace, breakpoint, condition, breakpoint.HitFilter);

    internal BreakpointEditContext? CaptureBreakpointEditContext(RunspaceTabViewModel runspace) =>
        !_isDisposing && Runspaces.Contains(runspace) && !runspace.IsUpdatingReloadedBreakpoints && runspace.CanEditBreakpointActions
            ? runspace.Session.CaptureBreakpointEditContext(runspace.CurrentDebuggerStop?.StopId)
            : null;

    internal Task<string?> ApplyBreakpointPolicyAsync(
        RunspaceTabViewModel runspace, BreakpointViewModel breakpoint, string condition, BreakpointHitFilter? hitFilter) =>
        ApplyBreakpointPolicyAsync(runspace, breakpoint, condition, hitFilter, CaptureBreakpointEditContext(runspace));

    internal async Task<string?> ApplyBreakpointPolicyAsync(
        RunspaceTabViewModel runspace, BreakpointViewModel breakpoint, string condition, BreakpointHitFilter? hitFilter,
        BreakpointEditContext? context, BreakpointInfo? reviewedNamedBreakpoint = null)
    {
        if (!Runspaces.Contains(runspace) || !runspace.Breakpoints.Contains(breakpoint))
        {
            return "That breakpoint no longer exists.";
        }

        if (_isDisposing || runspace.IsUpdatingReloadedBreakpoints || !runspace.CanEditBreakpointActions || context is null)
        {
            return BreakpointEditorContextChanged;
        }

        if (breakpoint.IsTracepoint)
        {
            return "Remove the tracepoint before setting a condition or hit rule.";
        }

        try
        {
            var usesHitFilter = hitFilter is not null || breakpoint.HitFilter is not null;
            var applied = breakpoint.Kind == BreakpointKind.Line
                ? await runspace.Session.TrySetLineBreakpointPolicyAsync(breakpoint.Id, condition, hitFilter, context).ConfigureAwait(false)
                : ReferenceEquals(SelectedRunspace, runspace) && breakpoint.CanEditCondition &&
                    await runspace.Session.TrySetNamedBreakpointPolicyAsync(reviewedNamedBreakpoint ?? breakpoint.NativeDefinition,
                        condition, hitFilter, context).ConfigureAwait(false);
            if (!applied)
            {
                return BreakpointEditorContextChanged;
            }

            var action = string.IsNullOrWhiteSpace(condition) ? "cleared" : "updated";
            var target = breakpoint.Kind == BreakpointKind.Line ? $"at line {breakpoint.Line}" : $"for {breakpoint.Trigger}";
            var message = usesHitFilter ? $"Breakpoint stop rules updated {target}." : $"Breakpoint condition {action} {target}.";
            await PublishBreakpointChangeAsync(runspace, message).ConfigureAwait(false);
            return null;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return exception.Message;
        }
    }

    internal Task<string?> ApplyBreakpointTracepointAsync(
        RunspaceTabViewModel runspace, BreakpointViewModel breakpoint, TracepointInfo? tracepoint) =>
        ApplyBreakpointTracepointAsync(runspace, breakpoint, tracepoint, CaptureBreakpointEditContext(runspace));

    internal async Task<string?> ApplyBreakpointTracepointAsync(
        RunspaceTabViewModel runspace, BreakpointViewModel breakpoint, TracepointInfo? tracepoint, BreakpointEditContext? context)
    {
        if (!Runspaces.Contains(runspace) || !runspace.Breakpoints.Contains(breakpoint))
        {
            return "That breakpoint no longer exists.";
        }
        if (_isDisposing || runspace.IsUpdatingReloadedBreakpoints || !runspace.CanEditBreakpointActions || context is null)
        {
            return BreakpointEditorContextChanged;
        }
        if (!breakpoint.CanEditTracepoint)
        {
            return breakpoint.TracepointActionHelp;
        }

        try
        {
            if (!await runspace.Session.TrySetLineBreakpointTracepointAsync(breakpoint.Id, tracepoint, context).ConfigureAwait(false))
            {
                return BreakpointEditorContextChanged;
            }

            var message = tracepoint is null
                ? "Tracepoint removed."
                : "Tracepoint saved.";
            await PublishBreakpointChangeAsync(runspace, message).ConfigureAwait(false);
            return null;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return exception.Message;
        }
    }

    internal async Task<bool> GoToBreakpointAsync(BreakpointViewModel breakpoint, Func<bool>? isStillSelected = null)
    {
        if (_isDisposing || SelectedRunspace is not { IsWatchResumePending: false } runspace ||
            !breakpoint.CanNavigate || string.IsNullOrWhiteSpace(breakpoint.Path) ||
            !runspace.Breakpoints.Contains(breakpoint) || isStillSelected?.Invoke() == false)
        {
            return false;
        }

        var (path, line, column) = (breakpoint.Path, breakpoint.Line, breakpoint.Column);
        // Share the editor reveal order with stop, frame, and tab changes.
        var revision = ++_debuggerSourceRevision;
        try
        {
            var text = FindDocumentForPath(path) is null
                ? await Task.Run(() => _workspaceFileService.ReadAllTextAsync(path)).ConfigureAwait(false)
                : null;
            return await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!IsCurrent())
                {
                    return false;
                }

                var document = FindDocumentForPath(path);
                if (document is null)
                {
                    if (text is null)
                    {
                        return false;
                    }

                    document = CreateDocumentTab(Path.GetFileName(path), text, path);
                    Documents.Add(document);
                    StatusText = $"Opened {document.Title}";
                }

                var origin = CaptureSourceNavigationPoint();
                MoveCaretToLine(document, line, column);
                RecordSourceJump(origin, document, document.CaretOffset);
                SelectedDocument = document;
                return true;
            });
        }
        catch (Exception exception) when (IsWorkspaceFileError(exception))
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (IsCurrent())
                {
                    StatusText = $"Cannot open breakpoint source: {exception.Message}";
                }
            });
            return false;
        }

        bool IsCurrent() => !_isDisposing && revision == _debuggerSourceRevision && ReferenceEquals(SelectedRunspace, runspace) &&
            !runspace.IsWatchResumePending && runspace.Breakpoints.Contains(breakpoint) && breakpoint.CanNavigate &&
            breakpoint.Path == path && breakpoint.Line == line && breakpoint.Column == column && isStillSelected?.Invoke() != false;
    }

    internal async Task ChangeSelectedBreakpointsAsync(RunspaceTabViewModel runspace, BreakpointInfo[] expected,
        BreakpointBatchChange change, BreakpointEditContext context)
    {
        const string contextChanged = "The selected breakpoints or debugger context changed. No breakpoints were edited.";
        if (!ReferenceEquals(SelectedRunspace, runspace))
        {
            return;
        }
        if (CaptureBreakpointEditContext(runspace) is null)
        {
            runspace.StatusText = contextChanged;
            return;
        }

        try
        {
            var result = await runspace.Session.TryChangeBreakpointsAsync(expected, change, context).ConfigureAwait(false);
            var action = change switch
            {
                BreakpointBatchChange.Enable => "Enabled",
                BreakpointBatchChange.Disable => "Disabled",
                _ => "Removed"
            };
            var message = result is null ? contextChanged
                : $"{action} {result.Changed} of {expected.Length} selected breakpoints." +
                  (result.Unchanged > 0 ? $" {result.Unchanged} already in that state." : "") +
                  (result.Failed > 0 ? $" PowerShell did not change {result.Failed}." : "");
            await PublishBreakpointChangeAsync(runspace, message).ConfigureAwait(false);
        }
        catch (InvalidOperationException exception)
        {
            await PublishBreakpointChangeAsync(runspace, exception.Message).ConfigureAwait(false);
        }
    }

    private async Task ChangeBreakpointAsync(BreakpointViewModel? breakpoint, bool remove)
    {
        if (breakpoint is null || SelectedRunspace is not { } runspace || !CanChangeBreakpoint(breakpoint))
        {
            return;
        }

        if (CaptureBreakpointEditContext(runspace) is not { } context)
        {
            await PublishBreakpointChangeAsync(runspace, BreakpointChangeContextChanged).ConfigureAwait(false);
            return;
        }

        var enable = !breakpoint.Enabled;
        try
        {
            var changed = remove
                ? await runspace.Session.TryRemoveBreakpointAsync(breakpoint.Id, context).ConfigureAwait(false)
                : await runspace.Session.TrySetBreakpointEnabledAsync(breakpoint.Id, enable, context).ConfigureAwait(false);
            var action = remove ? "removed" : enable ? "enabled" : "disabled";
            await PublishBreakpointChangeAsync(runspace, changed
                ? $"Breakpoint {action}: {breakpoint.Trigger}."
                : BreakpointChangeContextChanged).ConfigureAwait(false);
        }
        catch (InvalidOperationException exception)
        {
            await PublishBreakpointChangeAsync(runspace, exception.Message).ConfigureAwait(false);
        }
    }

    private void TrackDocumentBreakpoints(DocumentTabViewModel document)
    {
        foreach (var runspace in Runspaces)
        {
            foreach (var tracked in runspace.SourceBreakpointAnchors.Values.Where(item =>
                         !Documents.Contains(item.Document) && PathsEqual(item.Document.SourcePath, document.SourcePath)))
            {
                if (tracked.Document.Text != document.Text)
                {
                    tracked.Anchor.Apply(tracked.Document.Text, document.Text,
                        SourceTextEdit.Between(tracked.Document.Text, document.Text));
                }
                tracked.Document = document;
            }
        }

        document.SourceTextEdited += (oldText, newText, edits, _) =>
        {
            if (document.ShowDebuggerBanner)
            {
                RefreshDebuggerExecutionMarker();
            }
            var owners = Runspaces.Select(runspace => (Runspace: runspace, Anchors: runspace.SourceBreakpointAnchors.Values
                .Where(item => ReferenceEquals(item.Document, document) &&
                    (!ReferenceEquals(_reloadingBreakpointDocument, document) || item.Anchor.IsExactStatement)).ToArray()))
                .Where(item => item.Anchors.Length > 0).ToArray();
            if (owners.Length == 0)
            {
                return;
            }

            var changes = ComposeSourceEdits(oldText, newText, edits);
            foreach (var (runspace, anchors) in owners)
            {
                foreach (var (before, after, edit) in changes)
                {
                    foreach (var tracked in anchors)
                    {
                        tracked.Anchor.Apply(before, after, edit);
                    }
                }
                RefreshBreakpointDisplay(runspace);
            }
        };
    }

    private static IReadOnlyList<(string Before, string After, SourceTextEdit Edit)> ComposeSourceEdits(
        string oldText, string newText, IReadOnlyList<SourceTextEdit>? edits)
    {
        if (edits is { Count: > 0 })
        {
            var text = oldText;
            var changes = new List<(string, string, SourceTextEdit)>(edits.Count);
            foreach (var edit in edits)
            {
                if (edit.Offset < 0 || edit.OldEnd > text.Length ||
                    !text.AsSpan(edit.Offset, edit.Removed.Length).SequenceEqual(edit.Removed))
                {
                    break;
                }
                var next = string.Concat(text.AsSpan(0, edit.Offset), edit.Inserted, text.AsSpan(edit.OldEnd));
                changes.Add((text, next, edit));
                text = next;
            }
            if (changes.Count == edits.Count && text == newText)
            {
                return changes;
            }
        }
        return [(oldText, newText, SourceTextEdit.Between(oldText, newText))];
    }

    private void RefreshDocumentBreakpointPaths(DocumentTabViewModel document)
    {
        foreach (var runspace in Runspaces.Where(runspace => runspace.SourceBreakpointAnchors.Values.Any(anchor =>
                     ReferenceEquals(anchor.Document, document))))
        {
            RefreshBreakpointDisplay(runspace);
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
        if (runspace.IsRetired) return;
        var breakpoints = runspace.Session.GetBreakpointSnapshot()
            .Select(breakpoint => (Native: breakpoint, Anchor: runspace.SourceBreakpointAnchors.GetValueOrDefault(breakpoint.Id)))
            .OrderBy(static entry => entry.Native.Kind)
            .ThenBy(static entry => entry.Anchor?.TargetPath ?? entry.Native.Path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static entry => entry.Native.Target, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static entry => entry.Anchor is { } tracked ? tracked.Anchor.Line ?? int.MaxValue : entry.Native.Line)
            .ThenBy(static entry => entry.Native.Column)
            .ThenBy(static entry => entry.Native.Id)
            .ToArray();

        var ids = breakpoints.Select(static entry => entry.Native.Id).ToHashSet();
        foreach (var id in runspace.SourceBreakpointAnchors.Keys.Where(id => !ids.Contains(id)).ToArray())
        {
            runspace.SourceBreakpointAnchors.Remove(id);
        }
        var rows = runspace.Breakpoints;
        for (var i = rows.Count - 1; i >= 0; i--)
        {
            if (!ids.Contains(rows[i].Id))
            {
                rows.RemoveAt(i);
            }
        }

        for (var i = 0; i < breakpoints.Length; i++)
        {
            var (breakpoint, tracked) = breakpoints[i];
            var row = rows.FirstOrDefault(row => row.Id == breakpoint.Id);
            if (row is null)
            {
                row = new BreakpointViewModel(breakpoint);
                rows.Insert(i, row);
            }
            else
            {
                var index = rows.IndexOf(row);
                if (index != i)
                {
                    rows.Move(index, i);
                }
            }

            var pending = tracked?.Anchor.Line is { } line && (line != breakpoint.Line ||
                !PathsEqual(tracked.TargetPath, breakpoint.Path) || breakpoint.IsBindingSuppressed && !tracked.Anchor.IsExactStatement);
            row.Update(breakpoint, tracked, pending);
        }

        var labels = rows.Select(static breakpoint => (breakpoint.Kind == BreakpointKind.Line
            ? $"{breakpoint.FileName}:{breakpoint.Location}" : breakpoint.Trigger) +
            (breakpoint.IsPending ? " (pending)" : breakpoint.Enabled ? "" : " (disabled)"));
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
            ApplyBreakpointLinesToDocuments(rows);
        }

        UpdateBreakpointWorkspace(runspace, breakpoints.Select(static entry => entry.Native));
    }

    private void ApplyBreakpointLinesToDocuments(IReadOnlyList<BreakpointViewModel> breakpoints)
    {
        foreach (var document in Documents)
        {
            ApplyBreakpointLinesToDocument(document, breakpoints);
        }
    }

    private static void ApplyBreakpointLinesToDocument(DocumentTabViewModel document, IReadOnlyList<BreakpointViewModel> breakpoints)
    {
        var lines = breakpoints.Where(breakpoint => breakpoint.CanNavigate && IsBreakpointForDocument(document, breakpoint.Path))
            .GroupBy(static breakpoint => breakpoint.Line)
            .OrderBy(static group => group.Key)
            .ToArray();

        var statementMarks = lines.SelectMany(group => group.Where(point => point.Column > 0)
            .Select(point => new DocumentTabViewModel.StatementBreakpointMark(point.Line, point.Column,
                Math.Max(1, point.StatementMarkerLength), point.IsBoundEnabled, point.IsTracepoint))).ToArray();
        if (!document.StatementBreakpointMarks.SequenceEqual(statementMarks))
            document.StatementBreakpointMarks = statementMarks;

        var lineWideTints = lines.Where(group => group.Any(point => point.Column == 0 && point.IsBoundEnabled && !point.IsPending))
            .Select(group => group.Key).ToArray();
        if (!document.LineWideBreakpointTints.SequenceEqual(lineWideTints))
            document.LineWideBreakpointTints = lineWideTints;

        var disabled = lines.Where(static group => group.All(static breakpoint => !breakpoint.Enabled))
            .Select(static group => group.Key).ToArray();
        if (!document.DisabledBreakpointLines.SequenceEqual(disabled))
        {
            document.DisabledBreakpointLines = disabled;
        }

        var pending = lines.Where(static group => group.All(static bp => bp.IsPending)).Select(static group => group.Key).ToArray();
        if (!document.PendingBreakpointLines.SequenceEqual(pending))
        {
            document.PendingBreakpointLines = pending;
        }

        var traces = lines.Where(static group => group.All(static bp => bp.IsTracepoint))
            .Select(static group => group.Key).ToArray();
        if (!document.TracepointLines.SequenceEqual(traces))
        {
            document.TracepointLines = traces;
        }

        var mixed = lines.Where(static group => group.Any(point => point.IsTracepoint) && group.Any(point => !point.IsTracepoint))
            .Select(static group => group.Key).ToArray();
        if (!document.MixedBreakpointLines.SequenceEqual(mixed))
        {
            document.MixedBreakpointLines = mixed;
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
