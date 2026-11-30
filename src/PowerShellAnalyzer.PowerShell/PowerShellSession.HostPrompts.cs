using System.Management.Automation;
using System.Management.Automation.Host;
using System.Security;
using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.PowerShell;

public sealed partial class PowerShellSession
{
    private HostInteraction? _hostInteraction;

    private sealed class HostInteraction(ChannelWriter<SessionEvent> writer, CancellationToken cancellation)
    {
        public ChannelWriter<SessionEvent> Writer { get; } = writer;
        public CancellationToken Cancellation { get; } = cancellation;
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

    public bool TryReplyToHostPrompt(Guid requestId, HostPromptResponse response)
    {
        lock (_pipelineSync)
        {
            if (_disposed || _isDebuggerStopped || _hostInteraction is not { Retired: false, Pending: { } pending } owner ||
                owner.Cancellation.IsCancellationRequested || pending.Request.Id != requestId || pending.Reply.Task.IsCompleted)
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

    public async Task<bool> TryCancelHostPromptAsync(Guid requestId)
    {
        System.Management.Automation.PowerShell pipeline;
        lock (_pipelineSync)
        {
            if (_disposed || _activePowerShell is not { } active ||
                _hostInteraction is not { Retired: false, Pending: { } pending } owner ||
                pending.Request.Id != requestId || pending.Reply.Task.IsCompleted)
            {
                return false;
            }
            pipeline = _pipelineStopRequested = active;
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

    private HostPromptResponse WaitForHostReply(HostPromptKind kind, string title, string message,
        IReadOnlyList<HostPromptChoice>? choices = null, int? defaultChoice = null, HostPromptCredential? credential = null,
        IReadOnlyList<HostPromptField>? fields = null)
    {
        HostInteraction owner;
        PendingHostPrompt pending;
        lock (_pipelineSync)
        {
            if (_isDebuggerStopped || _hostInteraction is not { } interaction)
            {
                throw new HostException("Interactive input is only available while running a script or command in the workbench.");
            }
            owner = interaction;
            if (_disposed || owner.Retired || owner.Cancellation.IsCancellationRequested)
            {
                throw new PipelineStoppedException();
            }
            if (owner.Pending is not null)
            {
                throw new HostException("This runspace already has a pending input request.");
            }

            FlushPendingConsoleBuffer();
            var request = new HostPromptRequest(Guid.NewGuid(), kind, LimitHostText(title, 256), LimitHostText(message, 2048),
                choices ?? [], defaultChoice) { Credential = credential, Fields = fields ?? [] };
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
                    _disposed || !ReferenceEquals(_hostInteraction, owner))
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

    private string ReadHostLine(string title, string message) =>
        ((HostPromptResponse.Line)WaitForHostReply(HostPromptKind.Text, title, message)).Value;

    private SecureString ReadHostSecret(string title, string message) =>
        ((HostPromptResponse.Secret)WaitForHostReply(HostPromptKind.SecureText, title, message)).Value;

    private int ReadHostChoice(string caption, string message, IReadOnlyList<ChoiceDescription> choices, int defaultChoice)
    {
        if (choices.Count is 0 or > 64 || defaultChoice < -1 || defaultChoice >= choices.Count)
        {
            throw new HostException("The host cannot display this choice list.");
        }
        var options = choices.Select((choice, index) => new HostPromptChoice(index,
            LimitHostText(choice.Label.Replace("&&", "\0", StringComparison.Ordinal).Replace("&", "", StringComparison.Ordinal)
                .Replace('\0', '&'), 256), LimitHostText(choice.HelpMessage, 512))).ToArray();
        return ((HostPromptResponse.Choice)WaitForHostReply(HostPromptKind.Choice,
            string.IsNullOrWhiteSpace(caption) ? "Choose an option" : caption, message,
            Array.AsReadOnly(options), defaultChoice < 0 ? null : defaultChoice)).Index;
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
