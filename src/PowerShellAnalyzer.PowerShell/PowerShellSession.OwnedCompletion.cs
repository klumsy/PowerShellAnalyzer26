using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private async Task<IReadOnlyList<CompletionItem>> CompleteOwnedConsoleAsync(OwnedDebugLease lease, long stopId,
        int frameIndex, string draft, int caret, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (draft.Length is 0 or > OwnedDebuggerConsoleEvent.CommandLimit || (uint)caret > (uint)draft.Length)
        {
            return [];
        }

        var (parsed, commandSlot) = await Task.Run(() =>
        {
            var syntax = CommandSignatureContext.ParseWithoutDiscovery(draft, out var tokens, out var errors);
            return (syntax, frameIndex > 0 && syntax is not null ? PausedCommandSlot.Find(draft, caret, syntax, tokens, errors) : null);
        }, token).ConfigureAwait(false);
        if (parsed is null)
        {
            return [];
        }
        var evaluation = new NativePausedWatchEvaluation(stopId, Guid.NewGuid());
        DebuggerRequest<IReadOnlyList<CompletionItem>> work;
        lock (_debugSync)
        {
            if (!IsCurrent() || lease.Invocation.HasPausedEvaluation)
            {
                return [];
            }

            lease.Invocation.ImmediateCompletion = evaluation;
            work = new(CompleteAtStop, token, static () => []);
            _debugCommandQueue.Enqueue(work);
        }

        try
        {
            using var cancellation = token.Register(() =>
                _ = TryInterruptOwnedConsoleAsync(lease, stopId, evaluation.Id));
            // The UI must not release the stop reservation while a custom completer is unwinding.
            var rows = await work.Completion.Task.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            lock (_debugSync)
            {
                return IsCurrent() ? rows : [];
            }
        }
        finally
        {
            lock (_debugSync)
            {
                if (ReferenceEquals(lease.Invocation.ImmediateCompletion, evaluation))
                {
                    lease.Invocation.ImmediateCompletion = null;
                }
            }
        }

        bool IsCurrent() => OwnsRunningInvocation(lease) && _attachedStopDebugger is null &&
            _debugResumeSource?.Task.IsCompleted == false && _completionDebugStop is { IsAttachedRunspace: false } stop &&
            stop.StopId == stopId && stop.CallStack.Any(frame =>
                frame.Index == frameIndex && frame.HasVerifiedLocalScope && !frame.IsHostInfrastructure);

        IReadOnlyList<CompletionItem> CompleteAtStop()
        {
            bool active;
            lock (_debugSync)
            {
                if (!IsCurrent() || evaluation.InterruptRequested ||
                    !ReferenceEquals(lease.Invocation.ImmediateCompletion, evaluation))
                {
                    return [];
                }
                active = frameIndex == _completionDebugStop!.ActiveFrameIndex;
            }

            return RunPrivateInspectorOperation(() =>
            {
                var key = PausedIndexKeySlice.TryCreateConsoleSlot(draft, caret);
                if (key is not null)
                {
                    return key.Receiver is { } receiver && TryReadStored(receiver.Name, receiver.Accesses, out var value)
                        ? KnownStringDictionary.CaptureStoredKeys(value is PSObject wrapped ? wrapped.BaseObject : value)
                            .Where(name => name.StartsWith(key.Prefix, StringComparison.OrdinalIgnoreCase))
                            .Select(name => new CompletionItem(IndexKeyCompletion.QuoteKey(name), name, "Stored dictionary key",
                                key.Start, key.Length, CompletionKind.Property)).ToArray()
                        : [];
                }

                if (active)
                {
                    return CompleteInDebugger(draft, caret, token,
                        trackCommand: script => TrackDebuggerConsoleCommand(evaluation, script));
                }

                if (PausedEditorMemberSlice.TryCreateDraftSlot(draft, caret, parsed) is { ReceiverName: { } name } member &&
                    TryReadStored(name, member.ReceiverAccesses, out var stored) && stored is not null)
                {
                    return CompleteStoredMember(draft, caret, member, stored, token,
                        script => TrackDebuggerConsoleCommand(evaluation, script));
                }

                if (commandSlot is not null) return CompletePausedCommand(frameIndex, commandSlot, token);

                // Never ask a completer in the executing frame to resolve the caller's variables.
                return _ownedWatchScopes?.GetValueOrDefault(frameIndex) is { } scope
                    ? CompleteStoredVariable(draft, parsed, scope, caret) : [];
            });
        }

        bool TryReadStored(string name, IReadOnlyList<StoredDebuggerAccess> accesses, out object? value) =>
            TryReadStoredCompletionReceiver(_ownedWatchScopes?.GetValueOrDefault(frameIndex), name, accesses, out value);
    }

    private IReadOnlyList<CompletionItem> CompleteStoredMember(string draft, int caret, PausedEditorMemberSlice member,
        object stored, CancellationToken token, Func<string?, bool>? trackCommand = null)
    {
        // Do not let the engine bind a caller's receiver name against the executing frame.
        var start = member.ReceiverEnd;
        var input = string.Concat(StoredCompletionReceiver, draft.AsSpan(start, member.MemberEnd - start));
        var delta = StoredCompletionReceiver.Length - start;
        var position = caret + delta;
        return CompleteInDebugger(input, position, token, stored, trackCommand)
            .Where(row => row.Kind is CompletionKind.Method or CompletionKind.Property &&
                row.ReplacementIndex >= member.MemberStart + delta && row.ReplacementIndex <= position &&
                row.ReplacementLength >= position - row.ReplacementIndex &&
                row.ReplacementLength <= input.Length - row.ReplacementIndex)
            .Select(row => row with { ReplacementIndex = row.ReplacementIndex - delta }).ToArray();
    }

    private static bool TryReadStoredCompletionReceiver(PSVariable[]? scope, string name,
        IReadOnlyList<StoredDebuggerAccess> accesses, out object? value)
    {
        var path = new VariablePath(name);
        var lookup = path.IsLocal ? name[(name.IndexOf(':') + 1)..] : name;
        value = null;
        if (!(path.IsLocal || path.IsUnqualified) ||
            scope?.FirstOrDefault(item => item.Name.Equals(lookup, StringComparison.OrdinalIgnoreCase)) is not { } slot ||
            !IsStoredDebuggerVariable(slot))
        {
            return false;
        }

        value = slot.Value;
        foreach (var access in accesses)
        {
            if (!access.TryRead(value, out value))
            {
                return false;
            }
        }
        return true;
    }

    private static CompletionItem[] CompleteStoredVariable(string draft, ScriptBlockAst script, PSVariable[] scope, int caret,
        bool bareVariable = false)
    {
        if (bareVariable)
            return Match(string.Empty, string.Empty, braced: false, splatted: false, caret - 1, 1);
        if (SplatVariableCompletion.OpensSlot(draft, caret))
        {
            return Match(string.Empty, string.Empty, braced: false, splatted: true, caret - 1, 1);
        }

        var matches = script.FindAll(node => node is VariableExpressionAst &&
            node.Extent.StartOffset < caret && caret <= node.Extent.EndOffset, searchNestedScriptBlocks: true)
            .OfType<VariableExpressionAst>().Take(2).ToArray();
        if (matches is not [var variable] || !(variable.VariablePath.IsUnqualified || variable.VariablePath.IsLocal) ||
            variable.Splatted && !SplatVariableCompletion.IsCommandArgument(variable))
        {
            return [];
        }

        var text = variable.Extent.Text;
        var braced = text.StartsWith("${", StringComparison.Ordinal) && text.EndsWith('}');
        var qualifier = variable.VariablePath.IsLocal ? "local:" : "";
        var nameStart = (braced ? 2 : 1) + qualifier.Length;
        var caretInName = caret - variable.Extent.StartOffset;
        if (caretInName < nameStart || caretInName > text.Length - (braced ? 1 : 0))
        {
            return [];
        }
        var prefix = text[nameStart..caretInName];
        if (!SplatVariableCompletion.IsSimpleName(prefix))
        {
            return [];
        }

        return Match(prefix, qualifier, braced, variable.Splatted, variable.Extent.StartOffset, text.Length);

        CompletionItem[] Match(string prefix, string qualifier, bool braced, bool splatted, int start, int length) =>
            scope.Where(item => IsStoredDebuggerVariable(item) && item.Name.Length > 0 &&
                    SplatVariableCompletion.IsSimpleName(item.Name) && item.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Select(item => item.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)
                .Select(name => new CompletionItem(braced ? "${" + qualifier + name + "}" : (splatted ? "@" : "$") + qualifier + name,
                    name, "Stored frame variable", start, length, CompletionKind.Variable)).ToArray();
    }
}
