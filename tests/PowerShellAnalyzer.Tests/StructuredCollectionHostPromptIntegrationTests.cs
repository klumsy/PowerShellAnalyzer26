using System.Management.Automation;
using System.Security;
using System.Text.Json;
using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;
using FieldValue = PowerShellAnalyzer.Application.Models.HostPromptFieldValue;

namespace PowerShellAnalyzer.Tests;

public sealed class StructuredCollectionHostPromptIntegrationTests
{
    private const char SecretMarker = '\u00a7';
    private const string DirectPromptSetup = """
        $ErrorActionPreference = 'Stop'
        $fields = [System.Collections.ObjectModel.Collection[System.Management.Automation.Host.FieldDescription]]::new()
        function Add-PsaField($Name, [type]$Type, [bool]$Required, $Default = $null) {
            $field = [System.Management.Automation.Host.FieldDescription]::new($Name)
            $field.SetParameterType($Type)
            $field.IsMandatory = $Required
            if ($null -ne $Default) { $field.DefaultValue = [psobject]::AsPSObject($Default) }
            $fields.Add($field)
        }
        """;

    [Theory]
    [InlineData("Get-Item -ErrorAction Stop | ForEach-Object Name", "first,report.txt", "second file.txt")]
    [InlineData("Get-Content -ErrorAction Stop", "first content", "second content")]
    public async Task BuiltInMandatoryPathBindsTwoFilesWithoutSplittingTheComma(
        string script, string firstOutput, string secondOutput)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        var directory = Directory.CreateTempSubdirectory("psa-path-prompt-");
        try
        {
            var firstPath = Path.Combine(directory.FullName, "first,report.txt");
            var secondPath = Path.Combine(directory.FullName, "second file.txt");
            await File.WriteAllTextAsync(firstPath, "first content", token);
            await File.WriteAllTextAsync(secondPath, "second content", token);

            await using var session = new PowerShellSession("collection-path");
            var events = await StartAsync(session, script, token,
                allowProviderText: script.StartsWith("Get-Content ", StringComparison.Ordinal));
            var prompt = await events.NextStructuredPromptAsync();
            Assert.Contains(script.Split(' ')[0], prompt.Title, StringComparison.Ordinal);
            Assert.Equal(Collection("Path", HostPromptFieldKind.Text), Assert.Single(prompt.Fields));
            Assert.True(session.TryReplyToHostPrompt(prompt.Id, Reply(
                Items(new FieldValue.Text(firstPath), new FieldValue.Text(secondPath)))));
            await events.AssertClosedAsync(prompt);
            await events.AssertOutputAsync(firstOutput, secondOutput);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task MandatoryObjectArrayBindsLiteralStringsAndEnumeratesThroughWriteOutput()
    {
        using var deadline = Deadline();
        await using var session = new PowerShellSession("collection-objects");
        // Bare Write-Output prompts for PSObject, not object[]. Exercise a genuine object[] binder
        // field, then pass the resulting array to the built-in cmdlet.
        var events = await StartAsync(session, """
            function Invoke-PsaObjectArray {
                [CmdletBinding()]
                param([Parameter(Mandatory)][object[]]$InputObject)
                $InputObject.GetType().FullName
                Microsoft.PowerShell.Utility\Write-Output -InputObject $InputObject
            }
            Invoke-PsaObjectArray
            """, deadline.Token);
        var prompt = await events.NextStructuredPromptAsync();
        Assert.Equal(Collection("InputObject", HostPromptFieldKind.Text), Assert.Single(prompt.Fields));
        const string expression = "$(throw 'must not execute')";
        Assert.True(session.TryReplyToHostPrompt(prompt.Id, Reply(
            Items(new FieldValue.Text("  left,right  "), new FieldValue.Text(expression), new FieldValue.Text("17")))));
        await events.AssertClosedAsync(prompt);
        await events.AssertOutputAsync("System.Object[]", "  left,right  ", expression, "17");
    }

    [Fact]
    public async Task DirectPromptCopiesExactTypedDefaultsAndSubmittedSecretsWithoutProjectingDefaults()
    {
        using var deadline = Deadline();
        await using var session = new PowerShellSession("collection-defaults");
        const string privateText = "synthetic-private-array-text";
        const string privateUser = "synthetic-private-array-user";
        var events = await StartAsync(session, DirectPromptSetup + "\n" + $$"""
            $secret = [securestring]::new()
            $secret.AppendChar([char]{{(int)SecretMarker}})
            $credential = [pscredential]::new('{{privateUser}}', $secret)
            $words = [string[]]@('{{privateText}}', 'left,right')
            $counts = [int[]]@(-17, 42)
            $flags = [bool[]]@($false, $true)
            $secrets = [securestring[]]@($secret)
            $accounts = [pscredential[]]@($credential, [pscredential]::Empty)
            $objects = [object[]]@('{{privateText}}', 19, $false, $null, $secret, $credential)
            try {
                Add-PsaField Words ([string[]]) $false $words
                Add-PsaField Counts ([int[]]) $false $counts
                Add-PsaField Flags ([bool[]]) $false $flags
                Add-PsaField Secrets ([securestring[]]) $false $secrets
                Add-PsaField Accounts ([pscredential[]]) $false $accounts
                Add-PsaField Objects ([object[]]) $false $objects
                Add-PsaField NewSecrets ([securestring[]]) $true
                Add-PsaField NewAccounts ([pscredential[]]) $true
                $result = $Host.UI.Prompt('Collection defaults', '', $fields)
                foreach ($name in 'Words', 'Counts', 'Flags', 'Secrets', 'Accounts', 'Objects') {
                    $value = $result[$name]
                    ($value.GetType() -eq $fields.Where({ $_.Name -ceq $name })[0].DefaultValue.GetType())
                    [object]::ReferenceEquals($value, (Get-Variable -Name $name -ValueOnly))
                }
                [object]::ReferenceEquals($secret, $result['Secrets'][0])
                [object]::ReferenceEquals($credential, $result['Accounts'][0])
                [object]::ReferenceEquals($secret, $result['Accounts'][0].Password)
                [object]::ReferenceEquals($secret, $result['Objects'][4])
                [object]::ReferenceEquals($secret, $result['Objects'][5].Password)
                [object]::ReferenceEquals([pscredential]::Empty, $result['Accounts'][1])
                $words[0] = 'changed'
                $counts[0] = 0
                $flags[0] = $true
                $objects[0] = 'changed'
                $secret.Length; $secret.IsReadOnly()
            } finally {
                $secret.Dispose()
            }
            $null = Read-Host -Prompt 'Release copied collections'
            try {
                ($result['wOrDs'][0] -ceq '{{privateText}}'); $result['Words'][1]
                $result['Counts']; $result['Flags']
                ($result['Objects'][0] -ceq '{{privateText}}')
                ($result['Objects'][1] -is [int]); $result['Objects'][1]
                ($result['Objects'][2] -is [bool]); $result['Objects'][2]
                ($null -eq $result['Objects'][3])
                ($result['Accounts'][0].UserName -ceq '{{privateUser}}')
                ($result['Objects'][5].UserName -ceq '{{privateUser}}')
                foreach ($copy in @($result['Secrets'][0], $result['Accounts'][0].Password,
                                   $result['Objects'][4], $result['Objects'][5].Password)) {
                    $copy.Length; $copy.IsReadOnly()
                }
                ($result['NewSecrets'].GetType() -eq [securestring[]])
                ($result['NewAccounts'].GetType() -eq [pscredential[]])
                $result['NewSecrets'][0].Length; $result['NewSecrets'][0].IsReadOnly()
                $result['NewSecrets'][1].Length
                ($result['NewAccounts'][0].UserName -ceq 'new@synthetic.test')
                $result['NewAccounts'][0].Password.Length; $result['NewAccounts'][0].Password.IsReadOnly()
            } finally {
                $result['Secrets'][0].Dispose()
                $result['Accounts'][0].Password.Dispose()
                $result['Objects'][4].Dispose()
                $result['Objects'][5].Password.Dispose()
                foreach ($value in $result['NewSecrets']) { $value.Dispose() }
                $result['NewAccounts'][0].Password.Dispose()
            }
            """, deadline.Token);
        var prompt = await events.NextStructuredPromptAsync();
        Assert.Equal("Collection defaults", prompt.Title);
        Assert.Equal(new[]
        {
            Collection("Words", HostPromptFieldKind.Text, true, false),
            Collection("Counts", HostPromptFieldKind.Int32, true, false),
            Collection("Flags", HostPromptFieldKind.Boolean, true, false),
            Collection("Secrets", HostPromptFieldKind.SecureText, true, false),
            Collection("Accounts", HostPromptFieldKind.Credential, true, false),
            Collection("Objects", HostPromptFieldKind.Text, true, false),
            Collection("NewSecrets", HostPromptFieldKind.SecureText),
            Collection("NewAccounts", HostPromptFieldKind.Credential)
        }, prompt.Fields);
        var projection = JsonSerializer.Serialize(prompt);
        Assert.False(projection.Contains(privateText, StringComparison.Ordinal), "A default string was projected.");
        Assert.False(projection.Contains(privateUser, StringComparison.Ordinal), "A default username was projected.");

        using (var original = SyntheticSecret(2))
        using (var empty = SyntheticSecret(0))
        using (var password = SyntheticSecret(3))
        {
            FieldValue[] entries = [new FieldValue.Secret(original), new FieldValue.Secret(empty)];
            var reply = Reply(new FieldValue.Default(), new FieldValue.Default(), new FieldValue.Default(),
                new FieldValue.Default(), new FieldValue.Default(), new FieldValue.Default(),
                new FieldValue.Items(entries), Items(new FieldValue.Credential("new@synthetic.test", password)));
            Assert.True(session.TryReplyToHostPrompt(prompt.Id, reply));
            Assert.False(original.IsReadOnly());
            Assert.False(password.IsReadOnly());
            entries[0] = new FieldValue.Secret(empty);
        }

        await events.AssertClosedAsync(prompt);
        var release = (await events.NextAsync<HostPromptRequestedEvent>()).Request;
        Assert.Equal((HostPromptKind.Text, "Release copied collections"), (release.Kind, release.Title));
        Assert.True(session.TryReplyToHostPrompt(release.Id, new HostPromptResponse.Line("continue")));
        await events.AssertClosedAsync(release);
        await events.AssertOutputAsync(
            true, false, true, false, true, false, true, false, true, false, true, false,
            false, false, false, false, false, true, 1, false,
            true, "left,right", -17, 42, false, true, true, true, 19, true, false, true, true, true,
            1, true, 1, true, 1, true, 1, true, true, true, 2, true, 0, true, 3, true);
    }

    [Fact]
    public async Task DirectPromptDistinguishesEmptyArraySingleEmptyTextAndOmission()
    {
        using var deadline = Deadline();
        await using var session = new PowerShellSession("collection-empty");
        var events = await StartAsync(session, DirectPromptSetup + "\n" + """
            Add-PsaField Missing ([string[]]) $false
            Add-PsaField Empty ([string[]]) $false ([string[]]@('fallback'))
            Add-PsaField Blank ([string[]]) $true
            $result = $Host.UI.Prompt('Empty collections', '', $fields)
            $result.psbase.Count
            $result.ContainsKey('Missing')
            ($result['Empty'].GetType() -eq [string[]]); $result['Empty'].Length
            ($result['Blank'].GetType() -eq [string[]]); $result['Blank'].Length; $result['Blank'][0].Length
            """, deadline.Token);
        var prompt = await events.NextStructuredPromptAsync();
        Assert.False(session.TryReplyToHostPrompt(prompt.Id, Reply(new FieldValue.Omit(), new FieldValue.Omit(),
            Items(new FieldValue.Text("")))));
        Assert.True(session.TryReplyToHostPrompt(prompt.Id, Reply(new FieldValue.Omit(), Items(),
            Items(new FieldValue.Text("")))));
        await events.AssertClosedAsync(prompt);
        await events.AssertOutputAsync(2, false, true, 0, true, 1, 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HostAcceptsEmptyMandatoryArrayAndLetsTheSdkValidateIt(bool allowEmpty)
    {
        using var deadline = Deadline();
        await using var session = new PowerShellSession("collection-sdk-validation");
        var events = await StartAsync(session, $$"""
            function Invoke-PsaEmptyArray {
                [CmdletBinding()]
                param([Parameter(Mandatory)]{{(allowEmpty ? "[AllowEmptyCollection()]" : "")}}[string[]]$Words)
                $Words.Length
            }
            Invoke-PsaEmptyArray
            """, deadline.Token);
        var prompt = await events.NextStructuredPromptAsync();
        Assert.Equal(Collection("Words", HostPromptFieldKind.Text), Assert.Single(prompt.Fields));
        Assert.True(session.TryReplyToHostPrompt(prompt.Id, Reply(Items())));
        await events.AssertClosedAsync(prompt);
        if (allowEmpty)
        {
            await events.AssertOutputAsync(0);
        }
        else
        {
            var summary = await events.CompleteAsync();
            Assert.False(summary.WasStopped);
            Assert.Empty(summary.OutputObjects);
            Assert.Contains("empty array", Assert.Single(summary.Errors), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task InvalidCollectionRepliesAreRejectedAtomicallyAndExactLimitIsAccepted()
    {
        using var deadline = Deadline();
        await using var session = new PowerShellSession("collection-invalid");
        var events = await StartAsync(session, DirectPromptSetup + "\n" + """
            Add-PsaField Secrets ([securestring[]]) $true
            Add-PsaField Counts ([int[]]) $true
            Add-PsaField Flags ([bool[]]) $true
            Add-PsaField Label ([string]) $true
            $result = $Host.UI.Prompt('Retry collections', '', $fields)
            try {
                $result['Secrets'][0].Length
                ($result['Counts'].GetType() -eq [int[]]); $result['Counts'].Length
                $result['Counts'][0]; $result['Counts'][-1]
                ($result['Flags'].GetType() -eq [bool[]]); $result['Flags']
                $result['Label']
            } finally {
                $result['Secrets'][0].Dispose()
            }
            """, deadline.Token);
        var prompt = await events.NextStructuredPromptAsync();
        Assert.False(prompt.Fields.Single(field => field.Name == "Label").IsCollection);
        Assert.Equal(32, HostPromptRequest.MaximumCollectionItems);
        using var original = SyntheticSecret(2);
        using var disposed = SyntheticSecret(1);
        disposed.Dispose();
        var secret = Items(new FieldValue.Secret(original));
        var counts = Items(Enumerable.Range(-1, HostPromptRequest.MaximumCollectionItems)
            .Select(number => (FieldValue)new FieldValue.Text(number.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToArray());
        var flags = Items(new FieldValue.Boolean(false), new FieldValue.Boolean(true));
        var label = new FieldValue.Text("accepted, literally");

        foreach (var invalid in new FieldValue[]
        {
            new FieldValue.Text("1"), new FieldValue.Omit(), new FieldValue.Default(), new FieldValue.Items(null!),
            Items(new FieldValue.Text("1"), Items(new FieldValue.Text("2"))),
            Items(new FieldValue.Text("1"), new FieldValue.Omit()),
            Items(new FieldValue.Text("1"), new FieldValue.Default()),
            Items(new FieldValue.Text("1"), null!),
            Items(new FieldValue.Text("1"), new FieldValue.Text("2,3")),
            Items(new FieldValue.Text("1"), new FieldValue.Text("2147483648")),
            Items(Enumerable.Repeat<FieldValue>(new FieldValue.Text("1"), HostPromptRequest.MaximumCollectionItems + 1).ToArray())
        })
        {
            Assert.False(session.TryReplyToHostPrompt(prompt.Id, Reply(secret, invalid, flags, label)));
        }
        Assert.False(session.TryReplyToHostPrompt(prompt.Id, Reply(secret, counts, flags, Items(label))));
        Assert.False(session.TryReplyToHostPrompt(prompt.Id, Reply(
            Items(new FieldValue.Secret(original), new FieldValue.Secret(disposed)), counts, flags, label)));
        Assert.Equal(2, original.Length);
        Assert.False(original.IsReadOnly());

        var accepted = Reply(secret, counts, flags, label);
        Assert.True(session.TryReplyToHostPrompt(prompt.Id, accepted));
        Assert.False(session.TryReplyToHostPrompt(prompt.Id, accepted));
        await events.AssertClosedAsync(prompt);
        await events.AssertOutputAsync(2, true, 32, -1, 30, true, false, true, "accepted, literally");
    }

    [Theory]
    [InlineData("([string[]]@('wrong array type'))")]
    [InlineData("([object[]](,([string[]]@('nested'))))")]
    [InlineData("([object[]]@({ 'arbitrary object' }))")]
    [InlineData("([object[]]::new(33))")]
    public async Task UnsafeCollectionDefaultsAreRejectedBeforePublishingAnyPrompt(string expression)
    {
        using var deadline = Deadline();
        await using var session = new PowerShellSession("collection-unsafe-default");
        var events = await StartAsync(session, DirectPromptSetup + "\n" + $$"""
            Add-PsaField Safe ([string[]]) $true
            Add-PsaField Unsafe ([object[]]) $false {{expression}}
            $null = $Host.UI.Prompt('Do not publish', '', $fields)
            'unreachable'
            """, deadline.Token);
        var summary = await events.CompleteAsync();
        Assert.False(summary.WasStopped);
        Assert.Empty(summary.OutputObjects);
        var error = Assert.Single(summary.Errors);
        Assert.Contains("Unsafe", error, StringComparison.Ordinal);
        Assert.Contains("unsupported default value", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PrivateInvocationOwnsItsCollectionPromptBeforeTheFirstVerifiedNativeStop()
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        var directory = Directory.CreateTempSubdirectory("psa-owned-collection-");
        try
        {
            var path = Path.Combine(directory.FullName, "collection prompt.ps1");
            const string script = """
                param([Parameter(Mandatory)][pscredential[]]$Accounts)
                $Accounts.Length
                foreach ($account in $Accounts) {
                    try { $account.UserName; $account.Password.Length }
                    finally { $account.Password.Dispose() }
                }
                """;
            await File.WriteAllTextAsync(path, script, token);
            await using var workbench = new PowerShellSession("collection-workbench");
            var workbenchEvents = await StartAsync(workbench,
                "& '" + path.Replace("'", "''", StringComparison.Ordinal) + "'", token);
            var workbenchPrompt = await workbenchEvents.NextStructuredPromptAsync();
            await using var invocation = await new OwnedScriptDebugLauncher(new ObjectInspectionService())
                .LaunchAsync(path, script, [], token);
            var events = new PromptEvents(invocation.Events, token);
            var prompt = await events.NextStructuredPromptAsync();
            Assert.Equal(Collection("Accounts", HostPromptFieldKind.Credential), Assert.Single(prompt.Fields));
            Assert.NotEqual(workbenchPrompt.Id, prompt.Id);

            using (var first = SyntheticSecret(2))
            using (var second = SyntheticSecret(3))
            {
                var reply = Reply(Items(new FieldValue.Credential("first@synthetic.test", first),
                    new FieldValue.Credential("second@synthetic.test", second)));
                Assert.False(workbench.TryReplyToHostPrompt(prompt.Id, reply));
                Assert.False(invocation.TryReplyToHostPrompt(workbenchPrompt.Id, reply));
                Assert.False(await workbench.TryCancelHostPromptAsync(prompt.Id).WaitAsync(token));
                Assert.False(await invocation.TryCancelHostPromptAsync(workbenchPrompt.Id).WaitAsync(token));
                Assert.True(invocation.TryReplyToHostPrompt(prompt.Id, reply));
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
            var accounts = Assert.Single(stop.Locals, local => local.Name == "Accounts");
            Assert.True(accounts.IsTypeOnly);
            Assert.Null(accounts.RawValue);
            Assert.DoesNotContain(active.Locals, local => local.Name == "Accounts" && local.RawValue is not null);

            Assert.True(await invocation.TryResumeAsync(stop.StopId, DebugResumeActionKind.Continue).WaitAsync(token));
            Assert.Equal(DebugResumeActionKind.Continue, (await events.NextAsync<DebuggerResumedEvent>()).Action);
            await events.AssertOutputAsync(2, "first@synthetic.test", 2, "second@synthetic.test", 3);
            Assert.True(await workbench.TryCancelHostPromptAsync(workbenchPrompt.Id).WaitAsync(token));
            await workbenchEvents.AssertClosedAsync(workbenchPrompt);
            var canceled = await workbenchEvents.CompleteAsync();
            Assert.True(canceled.WasStopped);
            Assert.Empty(canceled.OutputObjects);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static HostPromptField Collection(string name, HostPromptFieldKind kind, bool hasDefault = false, bool required = true) =>
        new(name, name, "", kind, hasDefault, required) { IsCollection = true };

    private static FieldValue.Items Items(params FieldValue[] values) => new(values);

    private static HostPromptResponse.Fields Reply(params FieldValue[] values) => new(values);

    private static SecureString SyntheticSecret(int length)
    {
        var secret = new SecureString();
        for (var index = 0; index < length; index++) secret.AppendChar(SecretMarker);
        return secret;
    }

    private static CancellationTokenSource Deadline()
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        return deadline;
    }

    private static async Task<PromptEvents> StartAsync(PowerShellSession session, string script, CancellationToken token,
        bool allowProviderText = false) =>
        new(await session.ExecuteAsync(new ExecutionRequest(script) { AllowHostInteraction = true }, token), token,
            allowProviderText);

    private sealed class PromptEvents(ChannelReader<SessionEvent> reader, CancellationToken token, bool allowProviderText = false)
    {
        public async Task<T> NextAsync<T>() where T : SessionEvent
        {
            await foreach (var item in reader.ReadAllAsync(token))
            {
                switch (item)
                {
                    case OutputReceivedEvent output:
                        AssertNoSecret(output.Text);
                        _ = GetProbeScalar(output.Value);
                        break;
                    case ConsoleTextReceivedEvent console:
                        AssertNoSecret(console.Text);
                        break;
                    case ErrorReceivedEvent error:
                        AssertNoSecret(error.Text);
                        break;
                    case HostPromptRequestedEvent { Request: var request }:
                        AssertNoSecret(request.Title);
                        AssertNoSecret(request.Message);
                        foreach (var field in request.Fields)
                        {
                            AssertNoSecret(field.Name);
                            AssertNoSecret(field.Label);
                            AssertNoSecret(field.Help);
                        }
                        break;
                    case WarningReceivedEvent warning:
                        AssertNoSecret(warning.Text);
                        break;
                    case VerboseReceivedEvent verbose:
                        AssertNoSecret(verbose.Text);
                        break;
                    case DebugReceivedEvent debug:
                        AssertNoSecret(debug.Text);
                        break;
                    case InformationReceivedEvent information:
                        AssertNoSecret(information.Text);
                        break;
                }
                if (item is T expected) return expected;
                if (item is HostPromptRequestedEvent or HostPromptClosedEvent or DebuggerStoppedEvent
                    or DebuggerResumedEvent or ExecutionCompletedEvent)
                {
                    var errors = item is ExecutionCompletedEvent completed ? completed.Summary.Errors : [];
                    foreach (var error in errors) AssertNoSecret(error);
                    throw new InvalidOperationException(
                        $"Expected {typeof(T).Name}, received {item.GetType().Name}. {string.Join("; ", errors)}");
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

        public async Task AssertClosedAsync(HostPromptRequest prompt) =>
            Assert.Equal(prompt.Id, (await NextAsync<HostPromptClosedEvent>()).RequestId);

        public async Task<ExecutionSummary> CompleteAsync()
        {
            var summary = (await NextAsync<ExecutionCompletedEvent>()).Summary;
            Assert.False(await reader.WaitToReadAsync(token), "Unexpected events after completion.");
            foreach (var error in summary.Errors) AssertNoSecret(error);
            return summary;
        }

        public async Task AssertOutputAsync(params object[] expected)
        {
            var summary = await CompleteAsync();
            Assert.False(summary.WasStopped);
            Assert.Null(summary.DebugSourceError);
            Assert.Empty(summary.Errors);
            Assert.Equal(expected, summary.OutputObjects.Select(GetProbeScalar));
        }

        private object GetProbeScalar(object? value)
        {
            // Get-Content can decorate a string with provider metadata. Inspect only its CLR value.
            if (allowProviderText && value is PSObject { BaseObject: string text })
            {
                value = text;
            }
            Assert.True(value is bool or int or string, "Probe output was not a scalar.");
            if (value is string scalarText) AssertNoSecret(scalarText);
            return value!;
        }

        private static void AssertNoSecret(string text) =>
            Assert.False(text.Contains(SecretMarker), "A synthetic password marker appeared in an event.");
    }
}
