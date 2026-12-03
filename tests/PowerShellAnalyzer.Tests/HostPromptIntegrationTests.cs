using System.Security;
using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class HostPromptIntegrationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RawKeyWaitsInTheOwningPipelineAndReturnsTheRequestedTransition(bool down)
    {
        using var timeout = Deadline();
        await using var session = new PowerShellSession("raw-key");
        await using var peer = new PowerShellSession("raw-key-peer");
        var script = "$key = $Host.UI.RawUI.ReadKey('TRANSITION,NoEcho'); " +
            "$key.VirtualKeyCode; [int]$key.Character; [int]$key.ControlKeyState; $key.KeyDown";
        var run = await StartAsync(session, script.Replace("TRANSITION", down ? "IncludeKeyDown" : "IncludeKeyUp", StringComparison.Ordinal), timeout.Token);
        var prompt = (await run.NextAsync<HostPromptRequestedEvent>()).Request;
        Assert.Equal(HostPromptKind.RawKey, prompt.Kind);
        Assert.Equal(new HostRawKeyInput(down, !down, NoEcho: true, AllowCtrlC: false), prompt.RawKey);
        var key = new HostPromptResponse.Key(65, 'A', HostKeyState.Shift, down);
        Assert.False(peer.TryReplyToHostPrompt(prompt.Id, key));
        Assert.False(session.TryReplyToHostPrompt(Guid.NewGuid(), key));
        Assert.False(session.TryReplyToHostPrompt(prompt.Id, key with { KeyDown = !down }));
        Assert.False(session.TryReplyToHostPrompt(prompt.Id, key with { VirtualKeyCode = 500 }));
        Assert.False(session.TryReplyToHostPrompt(prompt.Id, key with { State = (HostKeyState)0xffff }));
        Assert.False(session.TryReplyToHostPrompt(prompt.Id, key with { VirtualKeyCode = 67, Character = '\u0003', State = HostKeyState.LeftCtrl }));
        Assert.False(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Line("not a key")));
        Assert.True(session.TryReplyToHostPrompt(prompt.Id, key));
        var summary = await run.CompleteAsync();
        Assert.Empty(summary.Errors);
        Assert.Equal(new object?[] { 65, 65, 16, down }, summary.OutputObjects);
        Assert.DoesNotContain(run.Events.OfType<ConsoleTextReceivedEvent>(), item => item.Text.StartsWith('A'));
        Assert.Contains(run.Events.OfType<HostPromptClosedEvent>(), item => item.RequestId == prompt.Id);
        Assert.False(session.TryReplyToHostPrompt(prompt.Id, key));
    }

    [Fact]
    public async Task RawKeyEchoesPrintableInputOnlyWhenRequested()
    {
        using var timeout = Deadline();
        await using var session = new PowerShellSession("echo-key");
        var run = await StartAsync(session, "$key = $Host.UI.RawUI.ReadKey('IncludeKeyDown'); [int]$key.Character", timeout.Token);
        var prompt = (await run.NextAsync<HostPromptRequestedEvent>()).Request;
        Assert.False(prompt.RawKey!.NoEcho);
        Assert.True(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Key(77, 'm', HostKeyState.None, true)));
        var summary = await run.CompleteAsync();
        Assert.Equal(new object?[] { 109 }, summary.OutputObjects);
        Assert.StartsWith("m109", string.Concat(run.Events.OfType<ConsoleTextReceivedEvent>().Select(item => item.Text)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RawKeyRejectsInvalidFlagsOrNoninteractiveCalls(bool allowInput)
    {
        using var timeout = Deadline();
        await using var session = new PowerShellSession("raw-key-policy");
        var script = allowInput ? "$Host.UI.RawUI.ReadKey('NoEcho')" : "$Host.UI.RawUI.ReadKey('IncludeKeyDown,NoEcho')";
        var run = new PromptRun(await session.ExecuteAsync(new ExecutionRequest(script) { AllowHostInteraction = allowInput }, timeout.Token), timeout.Token);
        var summary = await run.CompleteAsync();
        Assert.Contains(summary.Errors, error => error.Contains(allowInput ? "ReadKey requires" : "Interactive input is only available", StringComparison.Ordinal));
        Assert.DoesNotContain(run.Events, value => value is HostPromptRequestedEvent);
    }

    internal const string MultipleChoiceScript = """
        $choices = [System.Management.Automation.Host.ChoiceDescription[]]@(
            [System.Management.Automation.Host.ChoiceDescription]::new('&Console summary', 'Include the completed run summary')
            [System.Management.Automation.Host.ChoiceDescription]::new('&XML && metadata', 'Include the captured XML')
            [System.Management.Automation.Host.ChoiceDescription]::new('&Chart', 'Include the plotted measurements')
        )
        $picked = @($Host.UI.PromptForChoice('Build a report', 'Choose the sections to include.', $choices, [int[]](2, 0)))
        "selected:$($picked -join ',')"
        """;

    internal const string LongChoiceFixture = """
        $choices = [System.Management.Automation.Host.ChoiceDescription[]]@(
            foreach ($i in 1..512) {
                $helpText = if ($i -eq 512) { 'Outer relay commissioning' } else { 'Station calibration' }
                [System.Management.Automation.Host.ChoiceDescription]::new(('Station {0:D3}' -f $i), $helpText)
            }
        )
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LongChoiceListsPreserveNativeChoiceIndices(bool multiple)
    {
        using var timeout = Deadline();
        await using var session = new PowerShellSession("long-choice");
        var args = multiple ? "[int[]](3,0)" : "0";
        var script = LongChoiceFixture + "\n" + "$picked = @($Host.UI.PromptForChoice('Station survey', 'Choose stations.', $choices, " + args + ")); ($picked -join ',')";
        var run = await StartAsync(session, script, timeout.Token);
        var prompt = (await run.NextAsync<HostPromptRequestedEvent>()).Request;
        Assert.Equal(512, prompt.Choices.Count);
        Assert.Equal(new HostPromptChoice(511, "Station 512", "Outer relay commissioning"), prompt.Choices[^1]);
        HostPromptResponse reply = multiple ? new HostPromptResponse.MultipleChoice([3, 0, 511]) : new HostPromptResponse.Choice(511);
        Assert.True(session.TryReplyToHostPrompt(prompt.Id, reply));
        var summary = await run.CompleteAsync();
        Assert.Empty(summary.Errors);
        Assert.Equal([multiple ? "3,0,511" : "511"], summary.OutputObjects);
    }

    [Theory]
    [InlineData(false, 2048)]
    [InlineData(true, 2049)]
    public async Task LongChoiceCapacityIsBoundedWithoutTruncatingValidOptions(bool tooMany, int count)
    {
        using var timeout = Deadline();
        await using var session = new PowerShellSession("long-choice-capacity");
        var source = LongChoiceFixture.Replace("1..512", $"1..{count}", StringComparison.Ordinal);
        var run = await StartAsync(session, source + "\n$Host.UI.PromptForChoice('Capacity', 'Select one', $choices, -1)", timeout.Token);
        if (tooMany)
        {
            var refused = await run.CompleteAsync();
            Assert.NotEmpty(refused.Errors);
            Assert.DoesNotContain(run.Events, item => item is HostPromptRequestedEvent);
            return;
        }
        var prompt = (await run.NextAsync<HostPromptRequestedEvent>()).Request;
        Assert.Equal(count, prompt.Choices.Count);
        Assert.True(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Choice(count - 1)));
        var result = await run.CompleteAsync();
        Assert.Empty(result.Errors);
        Assert.Equal(count - 1, Assert.Single(result.OutputObjects));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task SearchableChoicesDemoReturnsTheChosenStationRecords(int region)
    {
        using var timeout = Deadline();
        await using var session = new PowerShellSession("searchable-choices-demo");
        var file = Path.Combine(TestPaths.FindRepoRoot(), "scripts", "62b-Searchable-Choices-Demo.ps1");
        var source = await File.ReadAllTextAsync(file, timeout.Token);
        var start = source.IndexOf($"#region @{region}", StringComparison.Ordinal);
        var end = source.IndexOf("#endregion", start, StringComparison.Ordinal);
        var run = await StartAsync(session, source[start..end], timeout.Token);
        var prompt = (await run.NextAsync<HostPromptRequestedEvent>()).Request;
        Assert.Equal(192, prompt.Choices.Count);
        HostPromptResponse answer = region == 1 ? new HostPromptResponse.Choice(191) : new HostPromptResponse.MultipleChoice([191, 0]);
        Assert.True(session.TryReplyToHostPrompt(prompt.Id, answer));
        var summary = await run.CompleteAsync();
        Assert.Empty(summary.Errors);
        var indices = summary.OutputObjects.Select(item => Assert.IsType<System.Management.Automation.PSObject>(item).Properties["ChoiceIndex"].Value);
        Assert.Equal(region == 1 ? [191] : [191, 0], indices);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MultipleChoiceWaitsForAnAnswerFromTheWorkbench(bool empty)
    {
        using var timeout = Deadline();
        await using var session = new PowerShellSession("multi-choice");
        await using var peer = new PowerShellSession("different-session");
        var run = await StartAsync(session, MultipleChoiceScript, timeout.Token);
        var prompt = (await run.NextAsync<HostPromptRequestedEvent>()).Request;
        Assert.Equal(HostPromptKind.MultipleChoice, prompt.Kind);
        Assert.Equal([2, 0], prompt.DefaultChoices);
        Assert.Null(prompt.DefaultChoice);
        Assert.Equal(["Console summary", "XML & metadata", "Chart"], prompt.Choices.Select(choice => choice.Label));
        Assert.Equal("Include the captured XML", prompt.Choices[1].Help);
        Assert.Empty(run.Events.OfType<OutputReceivedEvent>());

        Assert.False(peer.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.MultipleChoice([1])));
        Assert.False(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Choice(1)));
        Assert.False(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.MultipleChoice([1, 1])));
        Assert.False(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.MultipleChoice([-1, 1])));
        Assert.False(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.MultipleChoice([1, 3])));
        Assert.False(session.TryReplyToHostPrompt(Guid.NewGuid(), new HostPromptResponse.MultipleChoice([1, 0])));
        int[] answer = empty ? [] : [1, 0];
        Assert.True(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.MultipleChoice(answer)));
        if (!empty) answer[0] = 99;
        Assert.False(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.MultipleChoice([0])));
        Assert.Equal(prompt.Id, (await run.NextAsync<HostPromptClosedEvent>()).RequestId);
        var summary = await run.CompleteAsync();
        Assert.Empty(summary.Errors);
        Assert.Equal([empty ? "selected:" : "selected:1,0"], summary.OutputObjects);
    }

    [Fact]
    public async Task InvalidMultipleChoiceDefaultsFailWithoutOpeningAPrompt()
    {
        using var timeout = Deadline();
        await using var session = new PowerShellSession("invalid-multi-choice-defaults");
        var script = MultipleChoiceScript.Replace("[int[]](2, 0)", "[int[]](2, 3)", StringComparison.Ordinal);
        var run = await StartAsync(session, script, timeout.Token);
        var summary = await run.CompleteAsync();
        Assert.Contains(summary.Errors, message => message.Contains("default choices", StringComparison.Ordinal));
        Assert.DoesNotContain(run.Events, value => value is HostPromptRequestedEvent);
    }

    [Fact]
    public async Task CheckedInMultiChoiceDemoReturnsTheSelectedSectionsInOrder()
    {
        using var timeout = Deadline();
        await using var session = new PowerShellSession("interactive-demo-multi-choice");
        var path = Path.Combine(TestPaths.FindRepoRoot(), "scripts", "62-Interactive-Input-Demo.ps1");
        var demo = await File.ReadAllTextAsync(path, timeout.Token);
        var start = demo.IndexOf("#region @9", StringComparison.Ordinal);
        var end = demo.IndexOf("#endregion", start, StringComparison.Ordinal);
        var run = await StartAsync(session, demo[start..end], timeout.Token);
        var prompt = (await run.NextAsync<HostPromptRequestedEvent>()).Request;
        Assert.Equal("Harbor report sections", prompt.Title);
        Assert.Equal([0, 2], prompt.DefaultChoices);
        Assert.True(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.MultipleChoice([3, 0])));
        var summary = await run.CompleteAsync();
        Assert.Empty(summary.Errors);
        var report = Assert.IsType<System.Management.Automation.PSObject>(Assert.Single(summary.OutputObjects));
        Assert.Equal(2, report.Properties["SectionCount"].Value);
        Assert.Equal("Maintenance notes, Station summary", report.Properties["Sections"].Value);
    }

    [Fact]
    public async Task NamedAndUnnamedReadsWaitForExactRepliesWithoutBlockingAnotherRunspace()
    {
        using var timeout = Deadline();
        await using var session = new PowerShellSession("prompts");
        await using var peer = new PowerShellSession("peer");
        const string script = "'before'; Write-Host 'prompt prefix' -NoNewline; $a = Read-Host -Prompt 'Report label'; \"response:$a\"; $b = Read-Host; \"empty:$($b.Length)\"";
        var run = await StartAsync(session, script, timeout.Token);
        var prompt = (await run.NextAsync<HostPromptRequestedEvent>()).Request;
        Assert.Equal(HostPromptKind.Text, prompt.Kind);
        Assert.Equal("Report label", prompt.Title);
        Assert.Contains(run.Events.OfType<OutputReceivedEvent>(), item => Equals(item.Value, "before"));
        Assert.Contains(run.Events.OfType<ConsoleTextReceivedEvent>(), item => item.Text.Contains("prompt prefix", StringComparison.Ordinal));

        var other = await StartAsync(peer, "'peer ready'", timeout.Token);
        Assert.Equal(new object?[] { "peer ready" }, (await other.CompleteAsync()).OutputObjects);
        Assert.False(peer.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Line("wrong runspace")));
        Assert.False(session.TryReplyToHostPrompt(Guid.NewGuid(), new HostPromptResponse.Line("wrong request")));
        Assert.False(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Choice(0)));
        Assert.False(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Line("not\na line")));
        Assert.False(await session.TryCancelHostPromptAsync(Guid.NewGuid()));
        Assert.True(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Line("night shift")));
        Assert.False(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Line("duplicate")));
        Assert.Equal(prompt.Id, (await run.NextAsync<HostPromptClosedEvent>()).RequestId);

        var second = (await run.NextAsync<HostPromptRequestedEvent>()).Request;
        Assert.Equal("PowerShell input", second.Title);
        Assert.NotEqual(prompt.Id, second.Id);
        Assert.False(await session.TryCancelHostPromptAsync(prompt.Id));
        Assert.True(session.TryReplyToHostPrompt(second.Id, new HostPromptResponse.Line(string.Empty)));
        Assert.Equal(second.Id, (await run.NextAsync<HostPromptClosedEvent>()).RequestId);
        var summary = await run.CompleteAsync();
        Assert.Empty(summary.Errors);
        Assert.Equal(new object?[] { "before", "response:night shift", "empty:0" }, summary.OutputObjects);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public async Task ChoiceNeverAutomaticallySelectsDefault(int defaultChoice)
    {
        using var timeout = Deadline();
        await using var session = new PowerShellSession("choice");
        var script = """
            $choices = [System.Management.Automation.Host.ChoiceDescription[]]@('&Yes', '&No')
            $Host.UI.PromptForChoice('Publish report', 'Publish the synthetic draft?', $choices, DEFAULT_CHOICE)
            """.Replace("DEFAULT_CHOICE", defaultChoice.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        var run = await StartAsync(session, script, timeout.Token);
        var prompt = (await run.NextAsync<HostPromptRequestedEvent>()).Request;
        Assert.Equal(HostPromptKind.Choice, prompt.Kind);
        Assert.Equal("Publish report", prompt.Title);
        Assert.Equal(defaultChoice < 0 ? null : defaultChoice, prompt.DefaultChoice);
        Assert.Equal(new[] { "Yes", "No" }, prompt.Choices.Select(choice => choice.Label));
        Assert.False(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Choice(2)));
        Assert.True(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Choice(1)));
        Assert.Equal(prompt.Id, (await run.NextAsync<HostPromptClosedEvent>()).RequestId);
        Assert.Equal(new object?[] { 1 }, (await run.CompleteAsync()).OutputObjects);
    }

    [Fact]
    public async Task NativeShouldProcessUsesTheSelectedAnswer()
    {
        using var timeout = Deadline();
        await using var session = new PowerShellSession("confirm");
        const string script = """
            function Test-Approval {
                [CmdletBinding(SupportsShouldProcess)] param()
                if ($PSCmdlet.ShouldProcess('draft report', 'Publish')) { 'approved' } else { 'declined' }
            }
            Test-Approval -Confirm
            """;
        var run = await StartAsync(session, script, timeout.Token);
        var prompt = (await run.NextAsync<HostPromptRequestedEvent>()).Request;
        Assert.Contains("draft report", prompt.Message, StringComparison.OrdinalIgnoreCase);
        var no = Assert.Single(prompt.Choices, value => value.Label.Equals("No", StringComparison.OrdinalIgnoreCase));
        Assert.True(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Choice(no.Index)));
        Assert.Equal(new object?[] { "declined" }, (await run.CompleteAsync()).OutputObjects);
    }

    [Theory]
    [InlineData("-AsSecureString", " -Prompt 'Synthetic password'")]
    [InlineData("-MaskInput", " -Prompt 'Synthetic password'")]
    [InlineData("-AsSecureString", "")]
    public async Task SecureReadsTransferACopyWithoutPuttingRawInputInEvents(string option, string promptArgument)
    {
        using var timeout = Deadline();
        await using var session = new PowerShellSession("masked");
        var run = await StartAsync(session, $"$value = Read-Host {option}{promptArgument}; $value.Length", timeout.Token);
        var prompt = (await run.NextAsync<HostPromptRequestedEvent>()).Request;
        Assert.Equal(HostPromptKind.SecureText, prompt.Kind);
        Assert.False(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Line("not a secure value")));
        const string synthetic = "synthetic-test-only";
        using (var response = new SecureString())
        {
            foreach (var character in synthetic) response.AppendChar(character);
            Assert.True(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Secret(response)));
        }
        Assert.Equal(new object?[] { synthetic.Length }, (await run.CompleteAsync()).OutputObjects);
        Assert.DoesNotContain(run.Events, value => value.ToString().Contains(synthetic, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("cancel card")]
    [InlineData("token")]
    [InlineData("dispose")]
    public async Task StoppingReleasesPromptWaitAndRetiresTheReply(string stop)
    {
        using var timeout = Deadline();
        using var owner = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        await using var session = new PowerShellSession("stop-prompt");
        var run = await StartAsync(session, "try { Read-Host -Prompt 'Wait here' } catch { 'caught' }; 'must not continue'", timeout.Token, owner.Token);
        var prompt = (await run.NextAsync<HostPromptRequestedEvent>()).Request;
        switch (stop)
        {
            case "stop": await session.StopAsync().WaitAsync(timeout.Token); break;
            case "cancel card": Assert.True(await session.TryCancelHostPromptAsync(prompt.Id).WaitAsync(timeout.Token)); break;
            case "token": await owner.CancelAsync(); break;
            case "dispose": await session.DisposeAsync().AsTask().WaitAsync(timeout.Token); break;
        }
        Assert.Equal(prompt.Id, (await run.NextAsync<HostPromptClosedEvent>()).RequestId);
        var summary = await run.CompleteAsync();
        Assert.True(summary.WasStopped);
        Assert.Empty(summary.OutputObjects);
        Assert.False(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Line("too late")));
        Assert.False(await session.TryCancelHostPromptAsync(prompt.Id));
        if (stop != "dispose")
        {
            var next = await StartAsync(session, "'next execution'", timeout.Token);
            Assert.Equal(new object?[] { "next execution" }, (await next.CompleteAsync()).OutputObjects);
        }
    }

    [Fact]
    public async Task NoninteractiveExecutionDoesNotWaitOrFabricateAnAnswer()
    {
        using var timeout = Deadline();
        await using var session = new PowerShellSession("noninteractive");
        var reader = await session.ExecuteAsync(new ExecutionRequest("Read-Host -Prompt 'No owner'"), timeout.Token);
        var run = new PromptRun(reader, timeout.Token);
        var summary = await run.CompleteAsync();
        Assert.Contains(summary.Errors, error => error.Contains("Interactive input is only available", StringComparison.Ordinal));
        Assert.Empty(summary.OutputObjects);
        Assert.DoesNotContain(run.Events, value => value is HostPromptRequestedEvent);
    }

    [Fact]
    public async Task DebugConsoleCannotOpenAPromptInTheSuspendedPipeline()
    {
        using var timeout = Deadline();
        await using var session = new PowerShellSession("stopped-prompt");
        var path = TestPaths.GetFixturePath("debug-console.ps1");
        Assert.NotNull(await session.ToggleLineBreakpointAsync(path, 7, cancellationToken: timeout.Token));
        var script = $"& '{path.Replace("'", "''", StringComparison.Ordinal)}'";
        var run = await StartAsync(session, script, timeout.Token);
        var stop = (await run.NextAsync<DebuggerStoppedEvent>()).StopInfo;
        var command = await session.ExecuteDebuggerCommandAsync("Read-Host -Prompt 'Not a foreground prompt'", stop.ActiveFrameIndex, timeout.Token);
        var diagnostic = command.Errors.Concat(command.OutputObjects.OfType<System.Management.Automation.ErrorRecord>().Select(error => error.ToString()));
        Assert.Contains(diagnostic, error => error.Contains("Interactive input is only available", StringComparison.Ordinal));
        Assert.Null(command.DebuggerResumeAction);
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, timeout.Token);
        Assert.Contains("after", (await run.CompleteAsync()).OutputObjects);
        Assert.DoesNotContain(run.Events, value => value is HostPromptRequestedEvent);
    }

    [Fact]
    public async Task NoninteractiveCredentialsFailWithoutSupplyingAFakeValue()
    {
        using var timeout = Deadline();
        await using var session = new PowerShellSession("credential-declined");
        const string script = "$credential = Get-Credential -UserName 'synthetic' -Message 'Test only'; if ($null -ne $credential) { $credential.Password.Length }";
        var run = new PromptRun(await session.ExecuteAsync(new ExecutionRequest(script), timeout.Token), timeout.Token);
        var summary = await run.CompleteAsync();
        Assert.Contains(summary.Errors, error => error.Contains("Interactive input is only available", StringComparison.Ordinal));
        Assert.Empty(summary.OutputObjects);
        Assert.DoesNotContain(run.Events, value => value is HostPromptRequestedEvent);
    }

    private static CancellationTokenSource Deadline()
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        return timeout;
    }

    private static async Task<PromptRun> StartAsync(PowerShellSession session, string script, CancellationToken timeout, CancellationToken? owner = null) =>
        new(await session.ExecuteAsync(new ExecutionRequest(script) { AllowHostInteraction = true }, owner ?? timeout), timeout);

    private sealed class PromptRun(ChannelReader<SessionEvent> reader, CancellationToken timeout)
    {
        internal List<SessionEvent> Events { get; } = [];

        internal async Task<T> NextAsync<T>() where T : SessionEvent
        {
            while (await reader.WaitToReadAsync(timeout))
            {
                while (reader.TryRead(out var current))
                {
                    Events.Add(current);
                    if (current is T next) return next;
                }
            }
            throw new InvalidOperationException($"No {typeof(T).Name}. Observed {string.Join("; ", Events)}");
        }

        internal async Task<ExecutionSummary> CompleteAsync() => (await NextAsync<ExecutionCompletedEvent>()).Summary;
    }
}
