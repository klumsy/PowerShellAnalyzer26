using System.Management.Automation;
using System.Security;
using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;
using FieldValue = PowerShellAnalyzer.Application.Models.HostPromptFieldValue;

namespace PowerShellAnalyzer.Tests;

public sealed class StructuredCredentialHostPromptIntegrationTests
{
    // Detect accidental plaintext without extracting a password or printing a suspect event.
    private const char PasswordMarker = '\u00a7';

    [Theory]
    [InlineData(false, "synthetic-user", 5)]
    [InlineData(true, @"SYNTHETIC\user", 0)]
    public async Task SdkBindsMandatoryCredentialFromOneStructuredPrompt(bool mixed, string userName, int passwordLength)
    {
        using var deadline = Deadline();
        await using var session = new PowerShellSession("structured-credential-binder");
        var script = $$"""
            function Invoke-PsaCredentialProbe {
                [CmdletBinding()]
                param(
                    [Parameter(Mandatory, HelpMessage = 'Use a synthetic account')][pscredential]$Account
                    {{(mixed ? ",[Parameter(Mandatory)][int]$Count" : "")}}
                )
                $null = Read-Host -Prompt 'Release bound credential'
                try {
                    ($Account -is [pscredential]); $Account.UserName; $Account.Password.Length
                    {{(mixed ? "$Count" : "")}}
                } finally {
                    $Account.Password.Dispose()
                }
            }
            Invoke-PsaCredentialProbe
            """;
        var events = await StartAsync(session, script, deadline.Token);
        var prompt = await events.NextStructuredPromptAsync();
        Assert.Contains("Invoke-PsaCredentialProbe", prompt.Title, StringComparison.Ordinal);
        var fields = prompt.Fields.ToDictionary(field => field.Name);
        Assert.Equal(mixed ? 2 : 1, fields.Count);
        Assert.Equal(new HostPromptField("Account", "Account", "Use a synthetic account",
            HostPromptFieldKind.Credential, false, true), fields["Account"]);
        if (mixed)
        {
            Assert.Equal(new HostPromptField("Count", "Count", "", HostPromptFieldKind.Int32, false, true), fields["Count"]);
        }

        using (var password = SyntheticPassword(passwordLength))
        {
            Assert.False(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Credential(userName, password)));
            FieldValue[] values = prompt.Fields.Select<HostPromptField, FieldValue>(field => field.Name == "Account"
                ? new FieldValue.Credential(userName, password)
                : new FieldValue.Text("-17")).ToArray();
            Assert.True(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Fields(values)));
            Assert.Equal(passwordLength, password.Length);
            Assert.False(password.IsReadOnly());
        }

        await events.AssertClosedAsync(prompt);
        // The script reads the bound password only after the reply owner has disposed its original.
        var release = (await events.NextAsync<HostPromptRequestedEvent>()).Request;
        Assert.Equal((HostPromptKind.Text, "Release bound credential"), (release.Kind, release.Title));
        Assert.True(session.TryReplyToHostPrompt(release.Id, new HostPromptResponse.Line("continue")));
        await events.AssertClosedAsync(release);
        await events.AssertOutputAsync(mixed ? [true, userName, passwordLength, -17] : [true, userName, passwordLength]);
    }

    [Fact]
    public async Task DirectPromptKeepsCredentialDefaultsPrivateAndReturnsAnIndependentSelectedPassword()
    {
        using var deadline = Deadline();
        await using var session = new PowerShellSession("structured-credential-defaults");
        const string privateDefaultUser = "synthetic-private-default-user";
        var events = await StartAsync(session, $$"""
            $ErrorActionPreference = 'Stop'
            $fields = [System.Collections.ObjectModel.Collection[System.Management.Automation.Host.FieldDescription]]::new()
            function Add-CredentialField($Name, $Default) {
                $field = [System.Management.Automation.Host.FieldDescription]::new($Name)
                $field.SetParameterType([pscredential])
                $field.IsMandatory = $false
                if ($null -ne $Default) { $field.DefaultValue = [psobject]::AsPSObject($Default) }
                $fields.Add($field)
            }
            $original = [securestring]::new()
            $original.AppendChar([char]{{(int)PasswordMarker}})
            $original.AppendChar([char]{{(int)PasswordMarker}})
            $default = [pscredential]::new('{{privateDefaultUser}}', $original)
            try {
                Add-CredentialField Selected $default
                Add-CredentialField Missing $null
                Add-CredentialField Empty ([pscredential]::Empty)
                $result = $Host.UI.Prompt('Credential defaults', 'Select deliberately', $fields)
                $selected = $result['sElEcTeD']
                [object]::ReferenceEquals($default, $selected)
                [object]::ReferenceEquals($original, $selected.Password)
                $original.Length; $original.IsReadOnly()
            } finally {
                $original.Dispose()
            }
            try {
                $result.psbase.Count; $result.ContainsKey('mIsSiNg')
                ($selected -is [pscredential]); ($selected.UserName -ceq '{{privateDefaultUser}}')
                $selected.Password.Length; $selected.Password.IsReadOnly()
                [object]::ReferenceEquals([pscredential]::Empty, $result['Empty'])
                ($null -eq $result['Empty'].Password)
            } finally {
                $selected.Password.Dispose()
            }
            """, deadline.Token);
        var prompt = await events.NextStructuredPromptAsync();
        Assert.Equal(("Credential defaults", "Select deliberately"), (prompt.Title, prompt.Message));
        Assert.Equal(new HostPromptField[]
        {
            new("Selected", "Selected", "", HostPromptFieldKind.Credential, true, false),
            new("Missing", "Missing", "", HostPromptFieldKind.Credential, false, false),
            new("Empty", "Empty", "", HostPromptFieldKind.Credential, true, false)
        }, prompt.Fields);

        Assert.False(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Fields(
            [new FieldValue.Omit(), new FieldValue.Omit(), new FieldValue.Default()])));
        Assert.False(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Fields(
            [new FieldValue.Default(), new FieldValue.Default(), new FieldValue.Default()])));
        Assert.True(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Fields(
            [new FieldValue.Default(), new FieldValue.Omit(), new FieldValue.Default()])));
        await events.AssertClosedAsync(prompt);
        await events.AssertOutputAsync(false, false, 2, false, 2, false, true, true, 2, true, true, true);
    }

    [Fact]
    public async Task InvalidSecondCredentialDoesNotConsumeEitherValueAndPromptIdsStayWithTheirRunspace()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        await using var first = new PowerShellSession("structured-credential-first");
        await using var second = new PowerShellSession("structured-credential-second");
        const string script = """
            $ErrorActionPreference = 'Stop'
            $fields = [System.Collections.ObjectModel.Collection[System.Management.Automation.Host.FieldDescription]]::new()
            foreach ($name in 'First', 'Second') {
                $field = [System.Management.Automation.Host.FieldDescription]::new($name)
                $field.SetParameterType([pscredential])
                $field.IsMandatory = $true
                $fields.Add($field)
            }
            $result = $Host.UI.Prompt('Two accounts', '', $fields)
            foreach ($name in 'First', 'Second') {
                $value = $result[$name]
                try { $value.UserName; $value.Password.Length }
                finally { $value.Password.Dispose() }
            }
            """;
        var firstEvents = await StartAsync(first, script, token);
        var firstPrompt = await firstEvents.NextStructuredPromptAsync();
        var secondEvents = await StartAsync(second, script, token);
        var secondPrompt = await secondEvents.NextStructuredPromptAsync();
        Assert.NotEqual(firstPrompt.Id, secondPrompt.Id);

        using var original = SyntheticPassword(3);
        using var replacement = SyntheticPassword(7);
        using var oversize = SyntheticPassword(HostPromptRequest.MaximumInputLength + 1);
        var disposed = SyntheticPassword(2);
        disposed.Dispose();
        const string upn = "other@synthetic.test";
        var validSecond = new FieldValue.Credential(upn, original);
        var accepted = new HostPromptResponse.Fields([new FieldValue.Credential("replacement", replacement), validSecond]);
        Assert.False(first.TryReplyToHostPrompt(secondPrompt.Id, accepted));
        Assert.False(second.TryReplyToHostPrompt(firstPrompt.Id, accepted));
        Assert.False(await second.TryCancelHostPromptAsync(firstPrompt.Id).WaitAsync(token));

        foreach (var badName in new[] { "", "  ", "bad\nname", "@domain", @"domain\", @"domain\user@domain", "user @domain",
                     new string('a', HostPromptRequest.MaximumUserNameLength + 1) })
        {
            RejectSecond(new FieldValue.Credential(badName, original));
        }
        RejectSecond(new FieldValue.Credential(upn, disposed));
        RejectSecond(new FieldValue.Credential(upn, oversize));
        RejectSecond(new FieldValue.Credential(upn, null!));
        RejectSecond(new FieldValue.Secret(original));
        RejectSecond(new FieldValue.Default());
        RejectSecond(new FieldValue.Omit());
        Assert.Equal(3, original.Length);
        Assert.False(original.IsReadOnly());

        Assert.True(await first.TryCancelHostPromptAsync(firstPrompt.Id).WaitAsync(token));
        await firstEvents.AssertClosedAsync(firstPrompt);
        var canceled = await firstEvents.CompleteAsync();
        Assert.True(canceled.WasStopped);
        Assert.Empty(canceled.OutputObjects);
        var nextEvents = await StartAsync(first, script, token);
        var nextPrompt = await nextEvents.NextStructuredPromptAsync();
        Assert.NotEqual(firstPrompt.Id, nextPrompt.Id);
        Assert.False(first.TryReplyToHostPrompt(firstPrompt.Id, accepted));
        Assert.False(await first.TryCancelHostPromptAsync(firstPrompt.Id).WaitAsync(token));

        Assert.True(second.TryReplyToHostPrompt(secondPrompt.Id, accepted));
        Assert.False(second.TryReplyToHostPrompt(secondPrompt.Id, accepted));
        await secondEvents.AssertClosedAsync(secondPrompt);
        await secondEvents.AssertOutputAsync("replacement", 7, upn, 3);
        Assert.True(first.TryReplyToHostPrompt(nextPrompt.Id, accepted));
        await nextEvents.AssertClosedAsync(nextPrompt);
        await nextEvents.AssertOutputAsync("replacement", 7, upn, 3);

        void RejectSecond(FieldValue invalid) => Assert.False(second.TryReplyToHostPrompt(secondPrompt.Id,
            new HostPromptResponse.Fields([new FieldValue.Credential("not-committed", original), invalid])));
    }

    [Fact]
    public async Task PrivateDebuggerBindsCredentialBeforeItsFirstVerifiedNativeStop()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        const string script = """
            param([Parameter(Mandatory)][pscredential]$Account, [Parameter(Mandatory)][int]$Count)
            $Account.UserName
            $Account.Password.Length
            $Count
            $Account.Password.Dispose()
            """;
        var directory = Directory.CreateTempSubdirectory("psa-owned-credential-");
        var path = Path.Combine(directory.FullName, "credential prompt.ps1");
        try
        {
            await File.WriteAllTextAsync(path, script, token);
            await using var invocation = await new OwnedScriptDebugLauncher(new ObjectInspectionService())
                .LaunchAsync(path, script, [], token);
            var events = new PromptEvents(invocation.Events, token);
            var prompt = await events.NextStructuredPromptAsync();
            Assert.Equal(2, prompt.Fields.Count);
            const string userName = "debugger@synthetic.test";
            using (var password = SyntheticPassword(4))
            {
                var fields = prompt.Fields.Select<HostPromptField, FieldValue>(field => (field.Name, field.Kind) switch
                {
                    ("Account", HostPromptFieldKind.Credential) => new FieldValue.Credential(userName, password),
                    ("Count", HostPromptFieldKind.Int32) => new FieldValue.Text("23"),
                    _ => throw new InvalidOperationException("Unexpected binding field.")
                }).ToArray();
                Assert.True(invocation.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Fields(fields)));
            }
            await events.AssertClosedAsync(prompt);
            var stop = (await events.NextAsync<DebuggerStoppedEvent>()).StopInfo;
            Assert.True(stop.StopId > 0);
            Assert.False(stop.IsAttachedRunspace);
            Assert.False(stop.WasOwnedScriptBreakpoint);
            Assert.Equal((path, 2, 1), (stop.ScriptPath, stop.Line, stop.Column));
            var active = Assert.Single(stop.CallStack, frame => frame.Index == stop.ActiveFrameIndex);
            Assert.False(active.IsHostInfrastructure);
            Assert.Equal(script, active.DataTips?.SourceText);
            Assert.Contains(stop.Locals, local => local.Name == "Count" && Equals(local.RawValue, 23));
            var account = Assert.Single(stop.Locals, local => local.Name == "Account");
            Assert.Equal("<credential>", account.DisplayValue);
            Assert.True(account.IsTypeOnly);
            Assert.All(stop.Locals.Concat(stop.CallStack.SelectMany(frame => frame.Locals)), local =>
            {
                if (local.IsTypeOnly)
                {
                    Assert.Null(local.RawValue);
                }
                Assert.False(local.RawValue is PSObject, "A captured scalar should not retain its live wrapper.");
            });

            Assert.True(await invocation.TryResumeAsync(stop.StopId, DebugResumeActionKind.Continue).WaitAsync(token));
            Assert.Equal(DebugResumeActionKind.Continue, (await events.NextAsync<DebuggerResumedEvent>()).Action);
            await events.AssertOutputAsync(userName, 4, 23);
            Assert.False(stop.Locals.Concat(stop.CallStack.SelectMany(frame => frame.Locals)).Any(local =>
                local.RawValue is PSCredential or SecureString or PSObject { BaseObject: PSCredential or SecureString }),
                "The native stop retained a raw credential or password in its locals snapshot.");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static SecureString SyntheticPassword(int length)
    {
        var password = new SecureString();
        for (var i = 0; i < length; i++) password.AppendChar(PasswordMarker);
        return password;
    }

    private static CancellationTokenSource Deadline()
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        return deadline;
    }

    private static async Task<PromptEvents> StartAsync(PowerShellSession session, string script, CancellationToken token) =>
        new(await session.ExecuteAsync(new ExecutionRequest(script) { AllowHostInteraction = true }, token), token);

    private sealed class PromptEvents(ChannelReader<SessionEvent> reader, CancellationToken token)
    {
        public async Task<T> NextAsync<T>() where T : SessionEvent
        {
            await foreach (var item in reader.ReadAllAsync(token))
            {
                if (item is OutputReceivedEvent output)
                {
                    Assert.True(output.Value is bool or int or string, "A probe output event contained a non-scalar value.");
                    if (output.Value is string value) AssertNoPassword(value);
                }
                if (item is HostPromptRequestedEvent { Request: var prompt })
                {
                    AssertNoPassword(prompt.Title);
                    AssertNoPassword(prompt.Message);
                    foreach (var field in prompt.Fields)
                    {
                        AssertNoPassword(field.Name);
                        AssertNoPassword(field.Label);
                        AssertNoPassword(field.Help);
                    }
                }

                var text = item switch
                {
                    OutputReceivedEvent outputEvent => outputEvent.Text,
                    ConsoleTextReceivedEvent console => console.Text,
                    ErrorReceivedEvent error => error.Text,
                    WarningReceivedEvent warning => warning.Text,
                    VerboseReceivedEvent verbose => verbose.Text,
                    DebugReceivedEvent debug => debug.Text,
                    InformationReceivedEvent information => information.Text,
                    _ => null
                };
                if (text is not null) AssertNoPassword(text);
                if (item is T expected) return expected;
                if (item is HostPromptRequestedEvent or HostPromptClosedEvent or DebuggerStoppedEvent
                    or DebuggerResumedEvent or ExecutionCompletedEvent)
                {
                    throw new InvalidOperationException($"Expected {typeof(T).Name}, received {item.GetType().Name}.");
                }
            }
            throw new InvalidOperationException($"Event stream ended before {typeof(T).Name}.");
        }

        public async Task<HostPromptRequest> NextStructuredPromptAsync()
        {
            var prompt = (await NextAsync<HostPromptRequestedEvent>()).Request;
            Assert.Equal(HostPromptKind.Structured, prompt.Kind);
            Assert.Null(prompt.Credential);
            return prompt;
        }

        private static void AssertNoPassword(string text) =>
            Assert.False(text.Contains(PasswordMarker), "A test password marker appeared in an event.");

        public async Task AssertClosedAsync(HostPromptRequest prompt) =>
            Assert.Equal(prompt.Id, (await NextAsync<HostPromptClosedEvent>()).RequestId);

        public async Task<ExecutionSummary> CompleteAsync()
        {
            var summary = (await NextAsync<ExecutionCompletedEvent>()).Summary;
            Assert.False(await reader.WaitToReadAsync(token), "Unexpected events after execution completed.");
            return summary;
        }

        public async Task AssertOutputAsync(params object[] expected)
        {
            var summary = await CompleteAsync();
            Assert.False(summary.WasStopped);
            Assert.True(summary.DebugSourceError is null, "Debug source verification failed.");
            Assert.True(summary.Errors.Count == 0, $"Execution returned {summary.Errors.Count} errors.");
            Assert.Equal(expected.Length, summary.OutputObjects.Count);
            // A failure must not print unexpected output that could contain a secret.
            for (var i = 0; i < expected.Length; i++)
                Assert.True(Equals(expected[i], summary.OutputObjects[i]), $"Unexpected value in output slot {i}.");
        }
    }
}
