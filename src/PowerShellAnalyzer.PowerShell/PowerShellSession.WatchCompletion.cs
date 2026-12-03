using System.Management.Automation;
using System.Management.Automation.Language;
using System.Reflection;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    public async Task<IReadOnlyList<CompletionItem>> CompletePausedWatchAsync(DebugStopInfo stop, int frameIndex,
        string draft, int caret, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (draft.Length is 0 or > OwnedDebuggerWatchValue.ExpressionLimit || (uint)caret > (uint)draft.Length)
            return [];

        lock (_debugSync)
            if (!IsCurrentLocked()) return [];

        var slot = await Task.Run(() => ParseStoredWatchDraft(draft, caret), cancellationToken).ConfigureAwait(false);
        if (slot is null) return [];

        Task<IReadOnlyList<CompletionItem>>? request;
        lock (_debugSync)
        {
            if (!IsCurrentLocked()) return [];
            request = TryQueueDebuggerOperation<IReadOnlyList<CompletionItem>>(CompleteAtStop, cancellationToken,
                expectedStopId: stop.StopId, onRetired: static () => []);
        }

        if (request is null) return [];
        var rows = await request.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_debugSync) return IsCurrentLocked() ? rows : [];

        bool IsCurrentLocked() => !_disposed && stop is { StopId: > 0, IsAttachedRunspace: false, WasOwnedScriptBreakpoint: false } &&
            _attachedStopDebugger is null && IsCompletionStopCurrentLocked(stop) &&
            stop.CallStack.ElementAtOrDefault(frameIndex) is { Index: var index, HasVerifiedLocalScope: true, IsHostInfrastructure: false } &&
            index == frameIndex;

        IReadOnlyList<CompletionItem> CompleteAtStop()
        {
            lock (_debugSync)
                if (!IsCurrentLocked()) return [];
            if (_runspace.Debugger.GetCallStack().ElementAtOrDefault(frameIndex) is not { } nativeFrame ||
                RunWithoutBreakpoints(() => GetVerifiedDebuggerScope(frameIndex + 1, nativeFrame)) is not { } variables)
                return [];

            return CompleteStoredWatchDraft(draft, caret, slot, variables, cancellationToken);
        }
    }

    private async Task<IReadOnlyList<CompletionItem>> CompleteOwnedWatchAsync(OwnedDebugLease lease, long stopId,
        int frameIndex, string draft, int caret, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (draft.Length is 0 or > OwnedDebuggerWatchValue.ExpressionLimit || (uint)caret > (uint)draft.Length) return [];
        var slot = await Task.Run(() => ParseStoredWatchDraft(draft, caret), token).ConfigureAwait(false);
        if (slot is null) return [];

        DebuggerRequest<IReadOnlyList<CompletionItem>> request;
        lock (_debugSync)
        {
            if (!IsCurrentLocked()) return [];
            request = new(CompleteAtStop, token, static () => []);
            _debugCommandQueue.Enqueue(request);
        }

        var rows = await request.Completion.Task.WaitAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        lock (_debugSync) return IsCurrentLocked() ? rows : [];

        bool IsCurrentLocked() => OwnsRunningInvocation(lease) && _attachedStopDebugger is null &&
            !lease.Invocation.HasPausedEvaluation && _debugResumeSource?.Task.IsCompleted == false &&
            _completionDebugStop is { StopId: var id, IsAttachedRunspace: false } stop && id == stopId &&
            stop.CallStack.ElementAtOrDefault(frameIndex) is { Index: var index, HasVerifiedLocalScope: true, IsHostInfrastructure: false } &&
            index == frameIndex;

        IReadOnlyList<CompletionItem> CompleteAtStop()
        {
            lock (_debugSync)
                if (!IsCurrentLocked()) return [];
            return _ownedWatchScopes?.GetValueOrDefault(frameIndex) is { } variables
                ? CompleteStoredWatchDraft(draft, caret, slot, variables, token) : [];
        }
    }

    private static StoredWatchDraft? ParseStoredWatchDraft(string draft, int caret)
    {
        if (CommandSignatureContext.ParseWithoutDiscovery(draft) is not { } syntax) return null;
        var key = PausedIndexKeySlice.TryCreateConsoleSlot(draft, caret);
        var member = key is null ? FindWatchMember(draft, caret, syntax) : null;
        var bare = false;
        if (key is null && member is null && caret > 0 && draft[caret - 1] == '$')
        {
            // Let the parser distinguish an empty variable from a literal or comment.
            const string name = "PsaWatchVariableSlot";
            var probe = CommandSignatureContext.ParseWithoutDiscovery(draft.Insert(caret, name));
            bare = probe?.Find(node => node is VariableExpressionAst variable && variable.Extent.StartOffset == caret - 1 &&
                variable.Extent.EndOffset == caret + name.Length && variable.VariablePath.UserPath == name,
                searchNestedScriptBlocks: true) is not null;
        }
        return new(syntax, key, member, bare);
    }

    private static StoredWatchMember? FindWatchMember(string draft, int caret, ScriptBlockAst syntax)
    {
        if (PausedEditorMemberSlice.TryCreateDraftSlot(draft, caret, syntax) is { ReceiverName: { } name } member)
            return new(name, member.ReceiverAccesses, member.MemberStart, member.MemberEnd, draft[member.MemberStart..caret]);

        var quoted = syntax.FindAll(node => node is MemberExpressionAst { Static: false, Member: StringConstantExpressionAst literal } &&
            literal.StringConstantType is StringConstantType.SingleQuoted or StringConstantType.DoubleQuoted &&
            literal.Extent.StartOffset < caret && caret <= literal.Extent.EndOffset, searchNestedScriptBlocks: true)
            .OfType<MemberExpressionAst>().Take(2).ToArray();
        if (quoted is not [var access] || access.Member is not StringConstantExpressionAst token ||
            PausedEditorMemberSlice.TryReadLocalReceiver(draft, access.Expression) is not { } receiver ||
            !draft.AsSpan(access.Expression.Extent.EndOffset, token.Extent.StartOffset - access.Expression.Extent.EndOffset)
                .SequenceEqual(access.NullConditional ? "?." : ".")) return null;

        var start = token.Extent.StartOffset;
        var end = token.Extent.EndOffset;
        if (!StoredDebuggerAccess.IsQuotedKey(token)) return null;
        var prefix = draft[start..Math.Min(caret, end - 1)] + draft[start];
        if (CommandSignatureContext.ParseWithoutDiscovery(prefix) is not { } parsed ||
            parsed.EndBlock?.Statements is not [PipelineAst { PipelineElements: [CommandExpressionAst { Expression: StringConstantExpressionAst literal }] }] ||
            literal.Extent.EndOffset != prefix.Length) return null;
        return new(receiver.Name, receiver.Accesses, start, end, literal.Value);
    }

    private static IReadOnlyList<CompletionItem> CompleteStoredWatchDraft(string draft, int caret, StoredWatchDraft slot,
        PSVariable[] variables, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var visible = variables.Where(variable => !HiddenDebuggerLocals.Contains(variable.Name)).ToArray();
        if (slot.Key is { } key)
        {
            return key.Receiver is { } receiver && TryReadStoredCompletionReceiver(visible, receiver.Name, receiver.Accesses, out var value)
                ? ProjectStoredIndexKeys(key, value, token) : [];
        }

        if (slot.Member is { } member)
        {
            return TryReadStoredCompletionReceiver(visible, member.ReceiverName, member.Accesses, out var value) && value is not null
                ? CompleteWatchMember(member, value, token) : [];
        }

        return CompleteStoredVariable(draft, slot.Syntax, visible, caret, slot.BareVariable);
    }

    private static IReadOnlyList<CompletionItem> CompleteWatchMember(StoredWatchMember member, object value, CancellationToken token)
    {
        var raw = value is PSObject wrapper ? wrapper.BaseObject : value;
        var rows = new Dictionary<string, CompletionItem>(StringComparer.OrdinalIgnoreCase);
        if (value is PSObject stored)
        {
            foreach (var name in DebuggerLocalStructureCapture.GetStoredNoteNames(stored))
                Add(name, CompletionKind.Property, "Stored note property");
        }

        if (raw is not (null or PSCustomObject))
        {
            // Project names from metadata only. No getter, adapter or completer runs.
            foreach (var candidate in raw.GetType().GetMembers(BindingFlags.Public | BindingFlags.Instance))
            {
                switch (candidate)
                {
                    case PropertyInfo property when property.GetMethod?.IsPublic == true && property.GetIndexParameters().Length == 0:
                    case FieldInfo:
                        Add(candidate.Name, CompletionKind.Property, "CLR property or field");
                        break;
                    case MethodInfo { IsSpecialName: false }:
                        Add(candidate.Name, CompletionKind.Method, "CLR method");
                        break;
                    case EventInfo:
                        Add(candidate.Name, CompletionKind.Event, "CLR event");
                        break;
                }
            }
        }
        return rows.Values.OrderBy(row => row.ListItemText, StringComparer.OrdinalIgnoreCase).Take(256).ToArray();

        void Add(string name, CompletionKind kind, string description)
        {
            token.ThrowIfCancellationRequested();
            if (name.Length is 0 or > 128 || name.Any(char.IsControl) || !name.StartsWith(member.Prefix, StringComparison.OrdinalIgnoreCase)) return;
            var text = SplatVariableCompletion.IsSimpleName(name) ? name : IndexKeyCompletion.QuoteKey(name);
            if (kind == CompletionKind.Method) text += "(";
            rows.TryAdd(name, new(text, name, description, member.Start, member.End - member.Start, kind));
        }
    }

    private sealed record StoredWatchDraft(ScriptBlockAst Syntax, PausedIndexKeySlice? Key, StoredWatchMember? Member, bool BareVariable);
    private sealed record StoredWatchMember(string ReceiverName, IReadOnlyList<StoredDebuggerAccess> Accesses, int Start, int End, string Prefix);
}
