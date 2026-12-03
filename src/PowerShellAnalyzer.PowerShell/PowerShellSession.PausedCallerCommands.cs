using System.Management.Automation;
using System.Management.Automation.Language;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    public async Task<CommandSignatureHelp?> GetPausedCallerSignatureHelpAsync(DebugStopInfo stop, DebugCallStackFrameInfo frame,
        string scriptText, int cursorIndex, bool openingOnly, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (scriptText.Length > 32_768) return null;

        long revision;
        lock (_debugSync)
        {
            revision = _pausedSignatureRevision;
            if (!IsCurrentLocked()) return null;
        }
        var (method, command) = await Task.Run(() => CommandSignatureContext.FindSignature(scriptText, cursorIndex,
            includeDraft: false, openingOnly: openingOnly), cancellationToken).ConfigureAwait(false);
        if (method is null && command is null) return null;

        Task<OwnedSignatureCapture?>? request;
        lock (_debugSync)
        {
            if (!IsCurrentLocked()) return null;
            request = TryQueueDebuggerOperation<OwnedSignatureCapture?>(Capture, cancellationToken,
                expectedStopId: stop.StopId, onRetired: static () => null);
        }
        if (request is null) return null;
        var capture = await request.ConfigureAwait(false);
        var help = capture?.Command is { } metadata && command is not null
            ? await Task.Run(() => ProjectCallerSignature(metadata, command, cancellationToken), cancellationToken).ConfigureAwait(false)
            : capture?.Method;
        cancellationToken.ThrowIfCancellationRequested();
        lock (_debugSync) return IsCurrentLocked() ? help : null;

        bool IsCurrentLocked() => !_disposed && revision == _pausedSignatureRevision &&
            stop is { StopId: > 0, IsAttachedRunspace: false, WasOwnedScriptBreakpoint: false } &&
            _attachedStopDebugger is null && IsCompletionStopCurrentLocked(stop) &&
            frame.Index > stop.ActiveFrameIndex && frame.HasVerifiedLocalScope && !frame.IsHostInfrastructure &&
            ReferenceEquals(_currentDebugStopInfo?.CallStack.ElementAtOrDefault(frame.Index), frame);

        OwnedSignatureCapture? Capture()
        {
            lock (_debugSync)
                if (!IsCurrentLocked()) return null;
            if (method is not null && GetNativeCallerVariables(frame.Index) is { } scope)
                return new(ProjectMethodSignature(method,
                    (VariablePath path, out object? value) => ReadCallerVariable(scope, path, out value), CommandSignatureSource.DebuggerCaller), null);

            return command is null ? null : new(null, ReadCallerMetadata(frame.Index,
                () => ReadPausedSignatureCommand(command, cancellationToken)));
        }
    }

    private static CommandSignatureHelp? ProjectCallerSignature(PausedSignatureCommand metadata, CommandSignatureContext context,
        CancellationToken token) => ProjectPausedSignature(metadata, context, token) is { } help
            ? help with { Source = CommandSignatureSource.DebuggerCaller } : null;

    private static bool ReadCallerVariable(PSVariable[] scope, VariablePath path, out object? value) =>
        TryReadStoredCompletionReceiver(scope, path.UserPath, [], out value);

    private IReadOnlyList<CompletionItem> CompletePausedCommand(int frameIndex, PausedCommandSlot slot, CancellationToken token)
    {
        if (slot.Value is not null)
            return ReadMetadata(() => CompletePausedArgumentValue(slot, token)) ?? [];

        if (slot.IsParameter)
        {
            var captured = ReadMetadata(() => ReadPausedSignatureCommand(slot.Context, token));
            if (captured is null || ProjectPausedSignature(captured, slot.Context, token) is not { } help) return [];

            var bound = slot.Context.Command.CommandElements.OfType<CommandParameterAst>()
                .Where(argument => argument.Extent.StartOffset != slot.Start).Select(argument => argument.ParameterName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return help.Signatures.SelectMany(signature => signature.Parameters)
                .Where(parameter => parameter.Name.StartsWith(slot.Prefix, StringComparison.OrdinalIgnoreCase) && !bound.Contains(parameter.Name))
                .DistinctBy(parameter => parameter.Name, StringComparer.OrdinalIgnoreCase)
                .OrderBy(parameter => parameter.Name, StringComparer.OrdinalIgnoreCase)
                .Select(parameter => new CompletionItem("-" + parameter.Name, parameter.Name, parameter.TypeName,
                    slot.Start, slot.Length, CompletionKind.ParameterName)).ToArray();
        }

        if (!CommandSignatureContext.IsCommandName(slot.Prefix) && !CommandSignatureContext.IsCommandName(slot.Prefix + "a"))
            return [];

        return ReadMetadata(() =>
        {
            const CommandTypes kinds = CommandTypes.Alias | CommandTypes.Cmdlet | CommandTypes.Function | CommandTypes.Filter;
            var qualifierLength = slot.Prefix.LastIndexOf('\\') + 1;
            var qualifier = slot.Prefix[..qualifierLength];
            var prefix = slot.Prefix[qualifierLength..];
            var pattern = prefix != "?";
            return _watchSessionState.InvokeCommand.GetCommands(pattern ? slot.Prefix + "*" : slot.Prefix, kinds, nameIsPattern: pattern)
                .Where(command =>
                {
                    token.ThrowIfCancellationRequested();
                    return command.Visibility == SessionStateEntryVisibility.Public && CommandSignatureContext.IsCommandName(command.Name) &&
                        command.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
                })
                .Select(command => new CompletionItem(qualifier + command.Name, qualifier + command.Name,
                    string.IsNullOrEmpty(command.ModuleName) ? command.CommandType.ToString() : command.ModuleName,
                    slot.Start, slot.Length, CompletionKind.Command))
                .DistinctBy(item => item.CompletionText, StringComparer.OrdinalIgnoreCase)
                .Take(256).OrderBy(item => item.ListItemText, StringComparer.OrdinalIgnoreCase).ToArray();
        }) ?? [];

        T? ReadMetadata<T>(Func<T?> read) where T : class => frameIndex == 0
            ? RunPrivateInspectorOperation(read) : ReadCallerMetadata(frameIndex, read);
    }

    private T? ReadCallerMetadata<T>(int frameIndex, Func<T?> read) where T : class => RunPrivateInspectorOperation(() =>
        TryInVerifiedCallerScope(frameIndex, read, out var result) ? result : null);

    // Match IntelliSense to explicit evaluation. The child scope keeps ordinary assignments local;
    // the debugger's actual executing frame and cursor are not moved.
    private T InvokeCallerDebuggerCommand<T>(int frameIndex, string text, Func<string, T> invoke) =>
        TryInVerifiedCallerScope(frameIndex, () => invoke($"& {{\n{text}\n}}"), out var result)
            ? result : invoke(BuildFrameScopedDebuggerScript(text, frameIndex + 1));

    private bool TryInVerifiedCallerScope<T>(int frameIndex, Func<T> action, out T result)
    {
        result = default!;
        return frameIndex > 0 && _attachedStopDebugger is null &&
            _runspace.Debugger.GetCallStack().ElementAtOrDefault(frameIndex) is { } nativeFrame &&
            RunWithoutBreakpoints(() => GetVerifiedDebuggerScope(frameIndex + 1, nativeFrame)) is not null &&
            OwnedDebuggerNativeContext.TryInFrameScope(nativeFrame, action, out result);
    }

    private PSVariable[]? GetNativeCallerVariables(int frameIndex) =>
        frameIndex > 0 && _attachedStopDebugger is null &&
        _runspace.Debugger.GetCallStack().ElementAtOrDefault(frameIndex) is { } nativeFrame
            ? RunWithoutBreakpoints(() => GetVerifiedDebuggerScope(frameIndex + 1, nativeFrame)) : null;
}
