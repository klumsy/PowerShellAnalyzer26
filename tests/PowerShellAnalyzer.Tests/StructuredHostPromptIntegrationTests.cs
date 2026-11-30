using System.Management.Automation;
using System.Security;
using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;
using FieldValue = PowerShellAnalyzer.Application.Models.HostPromptFieldValue;

namespace PowerShellAnalyzer.Tests;

public sealed class StructuredHostPromptIntegrationTests
{
    private const string MixedFunction = """
        function Invoke-PsaStructuredPromptProbe {
            [CmdletBinding()]
            param(
                [Parameter(Mandatory, HelpMessage = 'A synthetic label')][string]$Label,
                [Parameter(Mandatory)][int]$Count,
                [Parameter(Mandatory)][bool]$Enabled,
                [Parameter(Mandatory)][securestring]$Passphrase
            )
            $Label; $Count; $Enabled; $Passphrase.Length
        }
        """;

    private const string MixedCmdlet = """
        Import-Module -Assembly ([PowerShellAnalyzer.Tests.InvokePsaStructuredPromptProbeCommand].Assembly) `
            -Cmdlet Invoke-PsaStructuredPromptProbe -ErrorAction Stop
        """;

    [Theory]
    [InlineData(MixedFunction)]
    [InlineData(MixedCmdlet)]
    public async Task MandatoryParametersBindFromOneMixedPrompt(string setup)
    {
        using var timeout = Deadline();
        await using var session = new PowerShellSession("structured-mandatory");
        var run = await StartAsync(session, setup + "\n'before'; Invoke-PsaStructuredPromptProbe", timeout.Token);
        var prompt = await run.NextPromptAsync();
        Assert.Contains("Invoke-PsaStructuredPromptProbe", prompt.Title, StringComparison.Ordinal);
        Assert.Contains(run.Events.OfType<OutputReceivedEvent>(), item => Equals(item.Value, "before"));
        Assert.Equal(4, prompt.Fields.Count);
        var fields = prompt.Fields.ToDictionary(field => field.Name);
        Assert.Equal(HostPromptFieldKind.Text, fields["Label"].Kind);
        Assert.Equal("A synthetic label", fields["Label"].Help);
        Assert.Equal(HostPromptFieldKind.Int32, fields["Count"].Kind);
        Assert.Equal(HostPromptFieldKind.Boolean, fields["Enabled"].Kind);
        Assert.Equal(HostPromptFieldKind.SecureText, fields["Passphrase"].Kind);
        Assert.All(fields.Values, field =>
        {
            Assert.Equal(field.Name, field.Label);
            Assert.True(field.IsRequired);
            Assert.False(field.HasDefault);
        });

        using var passphrase = new SecureString();
        passphrase.AppendChar('x');
        var reply = new HostPromptResponse.Fields(prompt.Fields.Select<HostPromptField, FieldValue>(field => field.Name switch
        {
            "Label" => new FieldValue.Text("night shift"),
            "Count" => new FieldValue.Text("-12"),
            "Enabled" => new FieldValue.Boolean(false),
            "Passphrase" => new FieldValue.Secret(passphrase),
            _ => throw new InvalidOperationException($"Unexpected field {field.Name}.")
        }).ToArray());
        Assert.True(session.TryReplyToHostPrompt(prompt.Id, reply));
        await run.AssertClosedAsync(prompt);
        await run.AssertOutputAsync("before", "night shift", -12, false, 1);
        Assert.Single(run.Events.OfType<HostPromptRequestedEvent>());
    }

    [Fact]
    public async Task TransportAcceptsAWellTypedValueButTheSdkRunsItsValidatorAndRejectsIt()
    {
        using var timeout = Deadline();
        await using var session = new PowerShellSession("structured-binder-validation");
        const string script = """
            $global:PsaValidationCalls = 0
            function Invoke-PsaValidatedPrompt {
                [CmdletBinding()]
                param([Parameter(Mandatory)][ValidateScript({
                    $global:PsaValidationCalls++
                    throw 'structured-sdk-validator-rejection'
                })][int]$Count)
                'must not run'
            }
            Invoke-PsaValidatedPrompt
            $global:PsaValidationCalls
            """;
        var run = await StartAsync(session, script, timeout.Token);
        var prompt = await run.NextPromptAsync();
        Assert.Equal(new HostPromptField("Count", "Count", "", HostPromptFieldKind.Int32, false, true),
            Assert.Single(prompt.Fields));

        Assert.True(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Fields([new FieldValue.Text("17")])));
        await run.AssertClosedAsync(prompt);
        var summary = await run.CompleteAsync();
        Assert.False(summary.WasStopped);
        Assert.Contains(summary.Errors, error => error.Contains("structured-sdk-validator-rejection", StringComparison.Ordinal));
        Assert.Equal(new object?[] { 1 }, summary.OutputObjects);
    }

    [Fact]
    public async Task DirectPromptKeepsDefaultsPrivateAndDistinguishesOmissionFromExplicitEmptyValues()
    {
        using var timeout = Deadline();
        await using var session = new PowerShellSession("structured-defaults");
        const string hiddenDefault = "synthetic-hidden-text-default";
        const string hiddenSecret = "synthetic-submitted-secure-value";
        var run = await StartAsync(session, $$"""
            function Add-ProbeField($Name, [Type]$Type, [bool]$Required, $Default = $null) {
                $field = [System.Management.Automation.Host.FieldDescription]::new($Name)
                $field.SetParameterType($Type)
                $field.IsMandatory = $Required
                if ($null -ne $Default) { $field.DefaultValue = [psobject]::AsPSObject($Default) }
                $fields.Add($field)
            }
            $fields = [System.Collections.ObjectModel.Collection[System.Management.Automation.Host.FieldDescription]]::new()
            $defaultSecret = [securestring]::new()
            $defaultSecret.AppendChar([char]'a')
            $defaultSecret.AppendChar([char]'b')
            try {
                Add-ProbeField Title ([string]) $true '{{hiddenDefault}}'
                $fields[0].Label = 'Report &title'
                $fields[0].HelpMessage = 'Report heading'
                Add-ProbeField Count ([int]) $false 42
                Add-ProbeField Enabled ([bool]) $false $false
                Add-ProbeField DefaultSecret ([securestring]) $false $defaultSecret
                Add-ProbeField Missing ([string]) $false
                Add-ProbeField EmptyText ([string]) $false 'nonempty fallback'
                Add-ProbeField EmptySecret ([securestring]) $true
                Add-ProbeField SubmittedSecret ([securestring]) $true
                $result = $Host.UI.Prompt('Probe caption', 'Probe message', $fields)
            } finally {
                $defaultSecret.Dispose()
            }
            $null = Read-Host -Prompt 'Release structured result'
            try {
                $result.psbase.Count; $result.ContainsKey('mIsSiNg'); $result.ContainsKey('tItLe'); $result['TITLE']
                $result['COUNT'].GetType().FullName; $result['COUNT']
                $result['enabled'].GetType().FullName; $result['enabled']
                $result['DefaultSecret'] -is [securestring]; $result['DefaultSecret'].Length
                $result.ContainsKey('emptytext'); $result['EmptyText'].Length
                $result['EmptySecret'] -is [securestring]; $result['EmptySecret'].Length
                $result['SubmittedSecret'] -is [securestring]; $result['SubmittedSecret'].Length
            } finally {
                $result['DefaultSecret'].Dispose()
                $result['EmptySecret'].Dispose()
                $result['SubmittedSecret'].Dispose()
            }
            """, timeout.Token);
        var prompt = await run.NextPromptAsync();
        Assert.Equal("Probe caption", prompt.Title);
        Assert.Equal("Probe message", prompt.Message);
        Assert.Equal(new HostPromptField[]
        {
            new("Title", "Report title", "Report heading", HostPromptFieldKind.Text, true, true),
            new("Count", "Count", "", HostPromptFieldKind.Int32, true, false),
            new("Enabled", "Enabled", "", HostPromptFieldKind.Boolean, true, false),
            new("DefaultSecret", "DefaultSecret", "", HostPromptFieldKind.SecureText, true, false),
            new("Missing", "Missing", "", HostPromptFieldKind.Text, false, false),
            new("EmptyText", "EmptyText", "", HostPromptFieldKind.Text, true, false),
            new("EmptySecret", "EmptySecret", "", HostPromptFieldKind.SecureText, false, true),
            new("SubmittedSecret", "SubmittedSecret", "", HostPromptFieldKind.SecureText, false, true)
        }, prompt.Fields);
        Assert.DoesNotContain(run.Events, item => item.ToString().Contains(hiddenDefault, StringComparison.Ordinal));

        using (var emptySecret = new SecureString())
        using (var submittedSecret = new SecureString())
        {
            foreach (var character in hiddenSecret) submittedSecret.AppendChar(character);
            FieldValue[] values = [new FieldValue.Default(), new FieldValue.Default(), new FieldValue.Default(),
                new FieldValue.Default(), new FieldValue.Omit(), new FieldValue.Text(""),
                new FieldValue.Secret(emptySecret), new FieldValue.Secret(submittedSecret)];
            FieldValue[] invalid = [.. values];
            invalid[1] = new FieldValue.Omit();
            Assert.False(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Fields(invalid)));
            Assert.True(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Fields(values)));
        }

        await run.AssertClosedAsync(prompt);
        var gate = await run.NextPromptAsync(HostPromptKind.Text);
        Assert.True(session.TryReplyToHostPrompt(gate.Id, new HostPromptResponse.Line("continue")));
        await run.AssertClosedAsync(gate);
        await run.AssertOutputAsync(7, false, true, hiddenDefault, "System.Int32", 42, "System.Boolean", false,
            true, 2, true, 0, true, 0, true, hiddenSecret.Length);
        Assert.DoesNotContain(run.Events, item => item.ToString().Contains(hiddenSecret, StringComparison.Ordinal));
    }

    [Fact]
    public async Task InvalidAndCrossRunspaceRepliesDoNotConsumeThePromptAndCancellationRetiresIt()
    {
        using var timeout = Deadline();
        await using var first = new PowerShellSession("structured-first");
        await using var second = new PowerShellSession("structured-second");
        var script = MixedFunction + "\nInvoke-PsaStructuredPromptProbe";
        var firstRun = await StartAsync(first, script, timeout.Token);
        var firstPrompt = await firstRun.NextPromptAsync();
        var secondRun = await StartAsync(second, script, timeout.Token);
        var secondPrompt = await secondRun.NextPromptAsync();
        Assert.NotEqual(firstPrompt.Id, secondPrompt.Id);

        using var secret = new SecureString();
        var disposed = new SecureString();
        disposed.Dispose();
        HostPromptResponse.Fields Reply(HostPromptRequest prompt, string? fieldName = null, FieldValue? replacement = null) =>
            new(prompt.Fields.Select<HostPromptField, FieldValue>(field => field.Name == fieldName ? replacement! : field.Kind switch
            {
                HostPromptFieldKind.Text => new FieldValue.Text("valid"),
                HostPromptFieldKind.Int32 => new FieldValue.Text("17"),
                HostPromptFieldKind.Boolean => new FieldValue.Boolean(true),
                HostPromptFieldKind.SecureText => new FieldValue.Secret(secret),
                _ => throw new InvalidOperationException($"Unexpected field {field.Name}.")
            }).ToArray());

        Assert.False(first.TryReplyToHostPrompt(secondPrompt.Id, Reply(secondPrompt)));
        Assert.False(second.TryReplyToHostPrompt(firstPrompt.Id, Reply(firstPrompt)));
        Assert.False(await second.TryCancelHostPromptAsync(firstPrompt.Id).WaitAsync(timeout.Token));
        Assert.False(second.TryReplyToHostPrompt(secondPrompt.Id, new HostPromptResponse.Line("wrong response kind")));
        Assert.False(second.TryReplyToHostPrompt(secondPrompt.Id, new HostPromptResponse.Fields([])));
        Assert.False(second.TryReplyToHostPrompt(secondPrompt.Id, Reply(secondPrompt, "Label", new FieldValue.Omit())));
        Assert.False(second.TryReplyToHostPrompt(secondPrompt.Id, Reply(secondPrompt, "Label", new FieldValue.Default())));
        Assert.False(second.TryReplyToHostPrompt(secondPrompt.Id, Reply(secondPrompt, "Label", new FieldValue.Text("bad\nline"))));
        Assert.False(second.TryReplyToHostPrompt(secondPrompt.Id, Reply(secondPrompt, "Count", new FieldValue.Text("1,234"))));
        Assert.False(second.TryReplyToHostPrompt(secondPrompt.Id, Reply(secondPrompt, "Count", new FieldValue.Text("2147483648"))));
        Assert.False(second.TryReplyToHostPrompt(secondPrompt.Id, Reply(secondPrompt, "Enabled", new FieldValue.Text("true"))));
        Assert.False(second.TryReplyToHostPrompt(secondPrompt.Id, Reply(secondPrompt, "Passphrase", new FieldValue.Secret(disposed))));

        var accepted = Reply(secondPrompt);
        Assert.True(second.TryReplyToHostPrompt(secondPrompt.Id, accepted));
        Assert.False(second.TryReplyToHostPrompt(secondPrompt.Id, accepted));
        await secondRun.AssertClosedAsync(secondPrompt);
        await secondRun.AssertOutputAsync("valid", 17, true, 0);

        Assert.True(await first.TryCancelHostPromptAsync(firstPrompt.Id).WaitAsync(timeout.Token));
        await firstRun.AssertClosedAsync(firstPrompt);
        var stopped = await firstRun.CompleteAsync();
        Assert.True(stopped.WasStopped);
        Assert.Empty(stopped.OutputObjects);
        var next = await StartAsync(first, script, timeout.Token);
        var current = await next.NextPromptAsync();
        Assert.NotEqual(firstPrompt.Id, current.Id);
        Assert.False(first.TryReplyToHostPrompt(firstPrompt.Id, Reply(firstPrompt)));
        Assert.False(await first.TryCancelHostPromptAsync(firstPrompt.Id).WaitAsync(timeout.Token));
        Assert.True(first.TryReplyToHostPrompt(current.Id, Reply(current)));
        await next.AssertClosedAsync(current);
        await next.AssertOutputAsync("valid", 17, true, 0);
    }

    [Fact]
    public async Task DirectPromptRejectsUnsupportedArrayFieldsWithoutOpeningAPrompt()
    {
        using var timeout = Deadline();
        await using var session = new PowerShellSession("structured-unsupported");
        const string script = """
            $fields = [System.Collections.ObjectModel.Collection[System.Management.Automation.Host.FieldDescription]]::new()
            $field = [System.Management.Automation.Host.FieldDescription]::new('ArrayValues')
            $field.SetParameterType([datetime[]])
            $fields.Add($field)
            $Host.UI.Prompt('Unsupported', '', $fields)
            """;
        var run = await StartAsync(session, script, timeout.Token);
        var summary = await run.CompleteAsync();
        Assert.False(summary.WasStopped);
        Assert.Contains(summary.Errors, error => error.Contains("does not support the type", StringComparison.Ordinal)
            && error.Contains("ArrayValues", StringComparison.Ordinal));
        Assert.Empty(summary.OutputObjects);
        Assert.DoesNotContain(run.Events, item => item is HostPromptRequestedEvent);
    }

    private static CancellationTokenSource Deadline()
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        return timeout;
    }

    private static async Task<PromptRun> StartAsync(PowerShellSession session, string script, CancellationToken timeout) =>
        new(await session.ExecuteAsync(new ExecutionRequest(script) { AllowHostInteraction = true }, timeout), timeout);

    private sealed class PromptRun(ChannelReader<SessionEvent> reader, CancellationToken timeout)
    {
        internal List<SessionEvent> Events { get; } = [];

        private async Task<T> NextAsync<T>() where T : SessionEvent
        {
            while (await reader.WaitToReadAsync(timeout))
            {
                while (reader.TryRead(out var current))
                {
                    Events.Add(current);
                    if (current is T next) return next;
                    if (current is ExecutionCompletedEvent completed)
                    {
                        throw new InvalidOperationException($"Execution completed before {typeof(T).Name}. " +
                            string.Join("; ", completed.Summary.Errors));
                    }
                }
            }
            throw new InvalidOperationException($"No {typeof(T).Name} before the event stream closed.");
        }

        internal async Task<HostPromptRequest> NextPromptAsync(HostPromptKind kind = HostPromptKind.Structured)
        {
            var prompt = (await NextAsync<HostPromptRequestedEvent>()).Request;
            Assert.Equal(kind, prompt.Kind);
            return prompt;
        }

        internal async Task AssertClosedAsync(HostPromptRequest prompt) =>
            Assert.Equal(prompt.Id, (await NextAsync<HostPromptClosedEvent>()).RequestId);

        internal async Task<ExecutionSummary> CompleteAsync() => (await NextAsync<ExecutionCompletedEvent>()).Summary;

        internal async Task AssertOutputAsync(params object?[] expected)
        {
            var summary = await CompleteAsync();
            Assert.False(summary.WasStopped);
            Assert.Empty(summary.Errors);
            Assert.Equal(expected, summary.OutputObjects);
        }
    }
}

[Cmdlet(VerbsLifecycle.Invoke, "PsaStructuredPromptProbe")]
public sealed class InvokePsaStructuredPromptProbeCommand : PSCmdlet
{
    [Parameter(Mandatory = true, HelpMessage = "A synthetic label")]
    public string Label { get; set; } = "";

    [Parameter(Mandatory = true)]
    public int Count { get; set; }

    [Parameter(Mandatory = true)]
    public bool Enabled { get; set; }

    [Parameter(Mandatory = true)]
    public SecureString Passphrase { get; set; } = null!;

    protected override void EndProcessing()
    {
        WriteObject(Label);
        WriteObject(Count);
        WriteObject(Enabled);
        WriteObject(Passphrase.Length);
    }
}
