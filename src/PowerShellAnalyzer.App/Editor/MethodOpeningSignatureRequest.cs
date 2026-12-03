using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.Editor;

internal sealed class MethodOpeningSignatureRequest
{
    private CancellationTokenSource? _active;

    internal bool IsPending => _active is not null;

    internal static bool HasOpener(string text, int caret)
    {
        if (text.Length > 131_072 || caret <= 1 || caret > text.Length || text[caret - 1] != '(')
        {
            return false;
        }

        // A cheap look-behind on the UI thread. The engine still verifies the token and its call.
        var start = Math.Max(0, caret - 256);
        var index = caret - 2;
        SkipSpace();
        if (index >= start && text[index] == ']')
        {
            var depth = 1;
            while (index > start && depth > 0)
            {
                var ch = text[--index];
                depth += ch == ']' ? 1 : ch == '[' ? -1 : 0;
            }
            if (depth != 0)
            {
                return false;
            }
            index--;
            SkipSpace();
        }

        var end = index;
        if (index >= start && text[index] is '\'' or '"')
        {
            var quote = text[index--];
            while (index >= start && text[index] != quote && text[index] is not ('\r' or '\n'))
            {
                index--;
            }
            if (index < start || text[index--] != quote)
            {
                return false;
            }
        }
        else
        {
            while (index >= start && (char.IsLetterOrDigit(text[index]) || text[index] == '_'))
            {
                index--;
            }
        }

        if (index == end)
        {
            return false;
        }
        SkipSpace();
        return index >= start && (text[index] == '.' || index > start && text[index] == ':' && text[index - 1] == ':');

        void SkipSpace()
        {
            while (index >= start && text[index] is ' ' or '\t')
            {
                index--;
            }
        }
    }

    internal void Cancel()
    {
        var request = _active;
        _active = null;
        request?.Cancel();
    }

    internal async Task<CommandSignatureHelp?> QueryAsync(IPowerShellSession session, string text, int caret, DebugStopInfo? stop,
        bool editorDraft = false, WorkspaceSignatureHelpRequest? workspace = null, DebugCallStackFrameInfo? caller = null)
    {
        Cancel();
        using var request = new CancellationTokenSource();
        _active = request;
        try
        {
            var help = workspace is not null
                ? await session.GetEditorMethodOpeningSignatureHelpAsync(workspace, request.Token)
                : editorDraft
                ? await session.GetEditorMethodOpeningSignatureHelpAsync(text, caret, request.Token)
                : caller is not null && stop is not null
                    ? await session.GetPausedCallerSignatureHelpAsync(stop, caller, text, caret, openingOnly: true, request.Token)
                    : await session.GetMethodOpeningSignatureHelpAsync(text, caret, stop, request.Token);
            if (help?.SourceDiskWitness is { } witness && !await witness.IsCurrentAsync(request.Token))
                return null;
            return ReferenceEquals(_active, request) && !request.IsCancellationRequested &&
                help is { IsMethodSignature: true, Signatures.Count: > 0 } && help.InvocationNameEndOffset == caret ? help : null;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            return null;
        }
        catch (InvalidOperationException) when (request.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            if (ReferenceEquals(_active, request))
            {
                _active = null;
            }
        }
    }
}
