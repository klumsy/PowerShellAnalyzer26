using System.Collections.ObjectModel;
using System.Management.Automation;
using System.Management.Automation.Host;
using System.Security;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private const int MaximumHostChoices = 2048;
    private HostInteraction? _hostInteraction;

    private sealed class HostInteraction(ExecutionEventStream writer, CancellationToken cancellation, OwnedDebugLease? lease)
    {
        public ExecutionEventStream Writer { get; } = writer;
        public CancellationToken Cancellation { get; } = cancellation;
        public OwnedDebugLease? Lease { get; } = lease;
        public bool Retired { get; private set; }
        public PendingHostPrompt? Pending { get; set; }

        public void Retire()
        {
            Retired = true;
            Pending?.Reply.TrySetResult(null);
        }
    }

    private sealed record PendingHostPrompt(HostPromptRequest Request)
    {
        public TaskCompletionSource<HostPromptResponse?> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public bool TryReplyToHostPrompt(Guid requestId, HostPromptResponse response) => TryReplyToHostPrompt(requestId, response, null);

    private bool TryReplyToHostPrompt(Guid requestId, HostPromptResponse response, OwnedDebugLease? lease)
    {
        lock (_pipelineSync)
        {
            if (_disposed || _hostInteraction is not { Retired: false, Pending: { } pending } owner ||
                !ReferenceEquals(owner.Lease, lease) || owner.Cancellation.IsCancellationRequested ||
                pending.Request.Id != requestId || pending.Reply.Task.IsCompleted || !CanUseHostInteraction(owner))
            {
                return false;
            }

            switch (response)
            {
                case HostPromptResponse.Line { Value: { Length: <= HostPromptRequest.MaximumInputLength } } line
                    when pending.Request.Kind == HostPromptKind.Text && !line.Value.AsSpan().ContainsAny('\r', '\n', '\0'):
                case HostPromptResponse.Choice choice
                    when pending.Request.Kind == HostPromptKind.Choice && (uint)choice.Index < (uint)pending.Request.Choices.Count:
                    return pending.Reply.TrySetResult(response);
                case HostPromptResponse.MultipleChoice { Indices: { } selected } when pending.Request.Kind == HostPromptKind.MultipleChoice:
                    return CopyHostChoiceIndices(selected, pending.Request.Choices.Count) is { } copyOfSelection &&
                        pending.Reply.TrySetResult(new HostPromptResponse.MultipleChoice(copyOfSelection));
                case HostPromptResponse.Key key when pending.Request.RawKey is { } input && MatchesRawKey(input, key):
                    return pending.Reply.TrySetResult(key);
                case HostPromptResponse.Secret { Value: { } secret } when pending.Request.Kind == HostPromptKind.SecureText:
                    try
                    {
                        if (secret.Length > HostPromptRequest.MaximumInputLength)
                        {
                            return false;
                        }
                        var copy = secret.Copy();
                        copy.MakeReadOnly();
                        return pending.Reply.TrySetResult(new HostPromptResponse.Secret(copy));
                    }
                    catch (ObjectDisposedException)
                    {
                        return false;
                    }
                case HostPromptResponse.Credential credential when pending.Request.Kind == HostPromptKind.Credential:
                    return TryAcceptHostCredential(owner, pending, credential);
                case HostPromptResponse.Fields fields when pending.Request.Kind == HostPromptKind.Structured:
                    return TryAcceptHostFields(pending, fields);
                default:
                    return false;
            }
        }
    }

    public Task<bool> TryCancelHostPromptAsync(Guid requestId) => TryCancelHostPromptAsync(requestId, null);

    private async Task<bool> TryCancelHostPromptAsync(Guid requestId, OwnedDebugLease? lease)
    {
        System.Management.Automation.PowerShell pipeline;
        lock (_pipelineSync)
        {
            if (_disposed || _activePowerShell is not { } active ||
                _hostInteraction is not { Retired: false, Pending: { } pending } owner ||
                !ReferenceEquals(owner.Lease, lease) || owner.Cancellation.IsCancellationRequested ||
                pending.Request.Id != requestId || pending.Reply.Task.IsCompleted || !CanUseHostInteraction(owner))
            {
                return false;
            }
            pipeline = _pipelineStopRequested = active;
            if (lease is not null && _debuggerEntry is { } entry)
            {
                entry.StopRequested = true;
            }
            owner.Retire();
        }
        await StopPipelineAsync(pipeline).ConfigureAwait(false);
        return true;
    }

    private void CancelHostInteraction(HostInteraction owner)
    {
        lock (_pipelineSync)
        {
            owner.Retire();
        }
    }

    // The caller holds _pipelineSync, so a detach cannot interleave with prompt admission.
    private bool HasOwnedHostPrompt(OwnedDebugLease lease) =>
        _hostInteraction is { Pending: not null } interaction && ReferenceEquals(interaction.Lease, lease);

    private bool CanUseHostInteraction(HostInteraction interaction)
    {
        if (interaction.Lease is not { } lease)
        {
            return !_isDebuggerStopped;
        }

        lock (_debugSync)
        {
            return OwnsRunningInvocation(lease) && !_isDebuggerStopped && !_runspace.Debugger.InBreakpoint &&
                lease.Invocation.EvaluatingCondition is null;
        }
    }

    private HostPromptResponse WaitForHostReply(HostPromptKind kind, string title, string message,
        IReadOnlyList<HostPromptChoice>? choices = null, int? defaultChoice = null, HostPromptCredential? credential = null,
        IReadOnlyList<HostPromptField>? fields = null, IReadOnlyList<int>? defaultChoices = null, HostRawKeyInput? rawKey = null)
    {
        HostInteraction owner;
        PendingHostPrompt pending;
        lock (_pipelineSync)
        {
            if (_hostInteraction is not { } interaction)
            {
                throw HostInputUnavailable();
            }
            owner = interaction;
            if (_disposed || owner.Retired || owner.Cancellation.IsCancellationRequested)
            {
                throw new PipelineStoppedException();
            }
            if (!CanUseHostInteraction(owner))
            {
                throw HostInputUnavailable();
            }
            if (owner.Pending is not null)
            {
                throw new HostException("This runspace already has a pending input request.");
            }

            FlushPendingConsoleBuffer();
            var request = new HostPromptRequest(Guid.NewGuid(), kind, LimitHostText(title, 256), LimitHostText(message, 2048),
                choices ?? [], defaultChoice)
            {
                Credential = credential, Fields = fields ?? [], DefaultChoices = defaultChoices ?? [], RawKey = rawKey
            };
            pending = new PendingHostPrompt(request);
            owner.Pending = pending;
            WriteEvent(owner.Writer, new HostPromptRequestedEvent(request, DateTimeOffset.UtcNow));
        }

        try
        {
            // Only the PowerShell worker waits; reply and Stop never wait under this lock.
            var received = pending.Reply.Task.GetAwaiter().GetResult();
            lock (_pipelineSync)
            {
                if (received is null || owner.Retired || owner.Cancellation.IsCancellationRequested ||
                    _disposed || owner.Lease is not null && OwnedLaunchDisposalRequested || !ReferenceEquals(_hostInteraction, owner))
                {
                    (received as HostPromptResponse.Secret)?.Value.Dispose();
                    (received as HostPromptResponse.Credential)?.Password.Dispose();
                    if (received is HostPromptResponse.Fields structured)
                    {
                        DisposeHostFieldSecrets(structured.Values);
                    }
                    throw new PipelineStoppedException();
                }
                return received;
            }
        }
        finally
        {
            lock (_pipelineSync)
            {
                owner.Pending = null;
                WriteEvent(owner.Writer, new HostPromptClosedEvent(pending.Request.Id, DateTimeOffset.UtcNow));
            }
        }
    }

    private static HostException HostInputUnavailable() =>
        new("Interactive input is only available during a workbench run or a private debugger invocation that still owns input.");

    private string ReadHostLine(string title, string message) =>
        ((HostPromptResponse.Line)WaitForHostReply(HostPromptKind.Text, title, message)).Value;

    private SecureString ReadHostSecret(string title, string message) =>
        ((HostPromptResponse.Secret)WaitForHostReply(HostPromptKind.SecureText, title, message)).Value;

    private int ReadHostChoice(string caption, string message, IReadOnlyList<ChoiceDescription> choices, int defaultChoice)
    {
        if (defaultChoice < -1 || defaultChoice >= choices.Count)
        {
            throw new HostException("The host cannot display this choice list.");
        }
        return ((HostPromptResponse.Choice)WaitForHostReply(HostPromptKind.Choice,
            string.IsNullOrWhiteSpace(caption) ? "Choose an option" : caption, message,
            CaptureHostChoiceLabels(choices), defaultChoice < 0 ? null : defaultChoice)).Index;
    }

    private Collection<int> ReadHostMultipleChoice(string? caption, string? message, IReadOnlyList<ChoiceDescription> choices,
        IEnumerable<int>? defaultChoices)
    {
        var options = CaptureHostChoiceLabels(choices);
        var defaults = CopyHostChoiceIndices(defaultChoices ?? [], options.Count) ??
            throw new HostException("The host cannot display these default choices.");
        var reply = (HostPromptResponse.MultipleChoice)WaitForHostReply(HostPromptKind.MultipleChoice,
            string.IsNullOrWhiteSpace(caption) ? "Choose options" : caption, message ?? string.Empty, options, defaultChoices: defaults);
        return new Collection<int>(reply.Indices.ToList());
    }

    private static IReadOnlyList<HostPromptChoice> CaptureHostChoiceLabels(IReadOnlyList<ChoiceDescription> choices)
    {
        if (choices.Count is 0 or > MaximumHostChoices || choices.Any(choice => choice is null))
            throw new HostException("The host cannot display this choice list.");
        return Array.AsReadOnly(choices.Select((choice, index) => new HostPromptChoice(index,
            LimitHostText(choice.Label.Replace("&&", "\0", StringComparison.Ordinal).Replace("&", "", StringComparison.Ordinal)
                .Replace('\0', '&'), 256), LimitHostText(choice.HelpMessage, 512))).ToArray());
    }

    private static IReadOnlyList<int>? CopyHostChoiceIndices(IEnumerable<int> indices, int choiceCount)
    {
        var copied = new List<int>();
        var seen = new HashSet<int>();
        try
        {
            foreach (var index in indices)
            {
                if ((uint)index >= (uint)choiceCount || !seen.Add(index)) return null;
                copied.Add(index);
            }
        }
        catch (InvalidOperationException) { return null; }
        return copied.AsReadOnly();
    }

    private Dictionary<string, PSObject> ReadHostField(string caption, string message, IReadOnlyList<FieldDescription> fields)
    {
        if (fields is not [{ DefaultValue: null, Attributes.Count: 0, IsMandatory: true, HelpMessage.Length: 0 } field] ||
            field.ParameterTypeFullName is not ("System.String" or "System.Security.SecureString"))
        {
            return ReadStructuredHostFields(caption, message, fields);
        }

        var label = string.IsNullOrWhiteSpace(field.Label) ? field.Name : field.Label;
        var title = string.IsNullOrWhiteSpace(caption) ? label : caption;
        var detail = string.IsNullOrWhiteSpace(caption) ? message : string.Join("\n", new[] { message, label }.Where(text => !string.IsNullOrWhiteSpace(text)));
        object response = field.ParameterTypeFullName == "System.Security.SecureString"
            ? ReadHostSecret(title, detail)
            : ReadHostLine(title, detail);
        return new Dictionary<string, PSObject>(StringComparer.OrdinalIgnoreCase) { [field.Name] = PSObject.AsPSObject(response) };
    }

    private static string LimitHostText(string? text, int limit) => text is null ? string.Empty :
        text.Length <= limit ? text : text[..(limit - 3)] + "...";
}
