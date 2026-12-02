using Avalonia.Threading;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly IBreakpointWorkspaceStore _breakpointWorkspaceStore;
    private readonly bool _persistBreakpoints;
    private bool _breakpointWorkspaceWritable;
    private string? _breakpointWorkspaceError;
    private readonly Dictionary<string, IReadOnlyList<SavedWorkspaceBreakpoint>> _unopenedBreakpointSlots =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<int, BreakpointWorkspaceDraft>> _openBreakpointSlots =
        new(StringComparer.OrdinalIgnoreCase);
    private long _breakpointWriteRevision;
    private Task _breakpointWorkspaceWrite = Task.CompletedTask;

    private async Task LoadBreakpointWorkspaceAsync()
    {
        if (!_persistBreakpoints)
        {
            return;
        }

        try
        {
            var definitions = await _breakpointWorkspaceStore.LoadAsync(_artifactRoot).ConfigureAwait(false);
            foreach (var slot in definitions.GroupBy(breakpoint => breakpoint.RunspaceName, StringComparer.OrdinalIgnoreCase))
            {
                _unopenedBreakpointSlots[slot.Key] = slot.ToArray();
            }
            _breakpointWorkspaceWritable = true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Do not replace an unreadable or newer workspace with an empty state.
            _breakpointWorkspaceError = $"Could not restore saved breakpoints: {error.Message}";
        }
    }

    private async Task<BreakpointWorkspaceRestore> RestoreBreakpointWorkspaceSlotAsync(string slot, IPowerShellSession session,
        IReadOnlyList<SavedWorkspaceBreakpoint>? definitions = null)
    {
        // Capture the slot on the UI thread, then resolve persisted source without touching UI state.
        definitions ??= await Dispatcher.UIThread.InvokeAsync(() => _unopenedBreakpointSlots.GetValueOrDefault(slot));
        if (definitions is not { Count: > 0 })
        {
            return new([], []);
        }

        return await Task.Run(async () =>
        {
            var restored = new List<RestoredWorkspaceBreakpoint>();
            var failed = new List<SavedWorkspaceBreakpoint>();
            var sourceFiles = new Dictionary<string, BreakpointSourceSnapshot?>(StringComparer.Ordinal);
            foreach (var definition in definitions)
            {
                string? source = null;
                int? line = null;
                SavedSourceBreakpointWitness? witness = null;
                if (definition is { Kind: BreakpointKind.Line, SourcePath: { } path, Anchor: { } anchor })
                {
                    if (!sourceFiles.TryGetValue(path, out var file))
                    {
                        try
                        {
                            var text = await _workspaceFileService.ReadAllTextAsync(path).ConfigureAwait(false);
                            file = new(text);
                        }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                        {
                            // Keep the definition as unbound if its source is not currently readable.
                        }
                        sourceFiles[path] = file;
                    }
                    source = file?.Text;
                    line = definition.Column == 0 ? file?.Index.Resolve(definition.Line, anchor) :
                        file?.Index.MatchesExactSource(definition.Line, anchor) == true &&
                        SourceBreakpointAnchor.Create(file.Text, definition.Line, definition.Column) is not null ? definition.Line : null;
                    // A relocated workbench anchor cannot certify the current script for a private launch.
                    if (file is not null && anchor.VerifiedForPrivateLaunch && definition.Column == 0 &&
                        line == definition.Line && Path.IsPathFullyQualified(path) &&
                        file.Index.MatchesExactSource(definition.Line, anchor))
                    {
                        witness = new(path, file.GetWitnessHash(), definition.Line);
                    }
                }

                try
                {
                    var native = await session.RestoreWorkspaceBreakpointAsync(definition, definition.Column == 0 ? line : null).ConfigureAwait(false);
                    var exact = witness is not null &&
                        native is { IsWorkspaceOwned: true, IsBindingSuppressed: false, Column: 0 } &&
                        native.Line == witness.Line && PathsEqual(native.Path, witness.Path);
                    restored.Add(new(native.Id, definition, line, source, exact ? witness : null));
                }
                catch (Exception error) when (error is InvalidOperationException or ArgumentException or NotSupportedException)
                {
                    failed.Add(definition);
                }
            }
            return new BreakpointWorkspaceRestore(restored, failed);
        }).ConfigureAwait(false);
    }

    private void ApplyRestoredBreakpointWorkspace(RunspaceTabViewModel runspace, BreakpointWorkspaceRestore restore)
    {
        _unopenedBreakpointSlots.Remove(runspace.WorkspaceSlot);
        if (restore.Failed.Count > 0)
        {
            // Keep entries that failed validation/binding so a shutdown cannot erase them.
            _unopenedBreakpointSlots[runspace.WorkspaceSlot] = restore.Failed;
        }

        if (restore.Restored.Count > 0)
        {
            var drafts = new Dictionary<int, BreakpointWorkspaceDraft>();
            _openBreakpointSlots[runspace.WorkspaceSlot] = drafts;
            foreach (var restored in restore.Restored)
            {
                drafts.Add(restored.NativeId, new(restored.Definition, null));
                if (restored is not { Source: { } text, BoundLine: { } line } ||
                    restored.Definition.SourcePath is not { } path ||
                    SourceBreakpointAnchor.Create(text, line, restored.Definition.Column) is not { } anchor)
                {
                    continue;
                }

                var document = FindDocumentForPath(path) ?? new DocumentTabViewModel(Path.GetFileName(path), text, path);
                if (!string.Equals(text, document.Text, StringComparison.Ordinal))
                {
                    anchor.Apply(text, document.Text, SourceTextEdit.Between(text, document.Text));
                }
                runspace.SourceBreakpointAnchors[restored.NativeId] = new(document, anchor, restored.Witness);
            }

            var unbound = restore.Restored.Count(item => item.Definition.Kind == BreakpointKind.Line && item.BoundLine is null);
            runspace.BreakpointWorkspaceStatusText = $"Restored {restore.Restored.Count} saved breakpoint{(restore.Restored.Count == 1 ? "" : "s")}" +
                (unbound > 0 ? $" ({unbound} unbound)." : ".");
        }
        if (restore.Failed.Count > 0)
        {
            runspace.BreakpointWorkspaceStatusText = (runspace.BreakpointWorkspaceStatusText +
                $" {restore.Failed.Count} saved breakpoint{(restore.Failed.Count == 1 ? "" : "s")} could not be applied.").Trim();
        }
        if (_breakpointWorkspaceError is { } error)
        {
            runspace.BreakpointWorkspaceStatusText = error;
        }
    }

    private void UpdateBreakpointWorkspace(RunspaceTabViewModel runspace, IEnumerable<BreakpointInfo> nativeBreakpoints)
    {
        if (!_breakpointWorkspaceWritable || _isDisposing)
        {
            return;
        }

        _openBreakpointSlots.TryGetValue(runspace.WorkspaceSlot, out var previous);
        var current = new Dictionary<int, BreakpointWorkspaceDraft>();
        foreach (var native in nativeBreakpoints.Where(item => item.IsWorkspaceOwned && !item.HasCustomAction))
        {
            var earlier = previous?.GetValueOrDefault(native.Id);
            if (CreateBreakpointWorkspaceDraft(runspace, native, earlier) is { } draft)
            {
                current[native.Id] = draft;
            }
        }

        if (current.Count == (previous?.Count ?? 0) && current.All(entry =>
            previous?.TryGetValue(entry.Key, out var draft) == true && draft == entry.Value))
        {
            return;
        }

        _openBreakpointSlots[runspace.WorkspaceSlot] = current;
        QueueBreakpointWorkspaceWrite();
    }

    private void QueueBreakpointWorkspaceWrite()
    {
        if (!_breakpointWorkspaceWritable || _isDisposing)
        {
            return;
        }
        var revision = Interlocked.Increment(ref _breakpointWriteRevision);
        var pending = _openBreakpointSlots.Values.SelectMany(slot => slot.Values)
            .Concat(_unopenedBreakpointSlots.Values.SelectMany(slot => slot).Select(saved => new BreakpointWorkspaceDraft(saved, null)))
            .ToArray();
        var previousWrite = _breakpointWorkspaceWrite;
        _breakpointWorkspaceWrite = Task.Run(() => WriteBreakpointWorkspaceAsync(previousWrite, pending, revision));
    }

    private static BreakpointWorkspaceDraft? CreateBreakpointWorkspaceDraft(
        RunspaceTabViewModel runspace, BreakpointInfo native, BreakpointWorkspaceDraft? previous)
    {
        var definition = new SavedWorkspaceBreakpoint(runspace.WorkspaceSlot, native.Kind,
            string.IsNullOrEmpty(native.Path) ? null : native.Path, native.Line, native.Column,
            native.Enabled, native.Target, native.Access, native.Condition, native.Tracepoint, HitFilter: native.HitFilter);
        if (native.Kind != BreakpointKind.Line)
        {
            return new(definition, null);
        }

        runspace.SourceBreakpointAnchors.TryGetValue(native.Id, out var tracked);
        var savedPath = tracked?.Document is { IsDirty: false, SourcePath: { } path } && Path.IsPathFullyQualified(path)
            ? path : null;
        if (savedPath is not null && tracked?.Anchor.Line is { } savedLine)
        {
            return new(definition with { SourcePath = savedPath, Line = savedLine }, tracked.Document.Text, tracked.Witness);
        }

        // A dirty line edit is not a new on-disk binding. Keep the last known source and current settings.
        if (previous is not { } saved)
        {
            return null;
        }
        var previousAnchor = saved.Definition.Anchor;
        var targetPath = savedPath ?? saved.Definition.SourcePath;
        if (previousAnchor is { VerifiedForPrivateLaunch: true } &&
            (native.Column != 0 || !PathsEqual(targetPath, saved.Definition.SourcePath)))
        {
            previousAnchor = previousAnchor with { VerifiedForPrivateLaunch = false };
        }
        return saved with
        {
            Definition = definition with
            {
                SourcePath = targetPath,
                Line = saved.Definition.Line,
                Anchor = previousAnchor
            }
        };
    }

    private async Task WriteBreakpointWorkspaceAsync(Task previous, BreakpointWorkspaceDraft[] pending, long revision)
    {
        await Task.Delay(80).ConfigureAwait(false);
        await previous.ConfigureAwait(false);
        if (revision != Interlocked.Read(ref _breakpointWriteRevision))
        {
            return;
        }

        var definitions = MaterializeBreakpointDrafts(pending);
        try
        {
            await _breakpointWorkspaceStore.SaveAsync(_artifactRoot, definitions).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!_isDisposing && revision == Interlocked.Read(ref _breakpointWriteRevision))
                {
                    StatusText = $"Could not save breakpoints: {error.Message}";
                }
            });
        }
    }

    private static List<SavedWorkspaceBreakpoint> MaterializeBreakpointDrafts(BreakpointWorkspaceDraft[] pending)
    {
        var definitions = new List<SavedWorkspaceBreakpoint>(pending.Length);
        var sourceIndexes = new Dictionary<string, BreakpointSourceSnapshot>(ReferenceEqualityComparer.Instance);
        foreach (var draft in pending)
        {
            var item = draft.Definition;
            if (draft.Source is { } text)
            {
                if (!sourceIndexes.TryGetValue(text, out var index))
                {
                    sourceIndexes[text] = index = new(text);
                }
                var anchor = index.Index.Capture(item.Line);
                if (anchor is not null && item.Column == 0 && draft.Witness is { } witness &&
                    item.Line == witness.Line && PathsEqual(item.SourcePath, witness.Path) &&
                    index.GetWitnessHash() == witness.TextHash)
                {
                    anchor = anchor with { VerifiedForPrivateLaunch = true };
                }
                item = item with { Anchor = anchor };
            }
            if (draft.Source is null || item.Anchor is not null)
            {
                definitions.Add(item);
            }
        }

        return definitions;
    }

    private sealed class BreakpointSourceSnapshot(string text)
    {
        private string? _witnessHash;
        public string Text { get; } = text;
        public WorkspaceBreakpointAnchor Index { get; } = new(text);
        public string GetWitnessHash() => _witnessHash ??= SavedSourceBreakpointWitness.Hash(Text);
    }

    private sealed record BreakpointWorkspaceDraft(SavedWorkspaceBreakpoint Definition, string? Source,
        SavedSourceBreakpointWitness? Witness = null);
    private sealed record RestoredWorkspaceBreakpoint(int NativeId, SavedWorkspaceBreakpoint Definition, int? BoundLine,
        string? Source, SavedSourceBreakpointWitness? Witness);
    private sealed record BreakpointWorkspaceRestore(IReadOnlyList<RestoredWorkspaceBreakpoint> Restored, IReadOnlyList<SavedWorkspaceBreakpoint> Failed);
}
