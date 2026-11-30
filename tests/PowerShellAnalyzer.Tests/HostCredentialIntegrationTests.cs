using System.Security;
using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class HostCredentialIntegrationTests
{
    private const string CredentialOutput = "$credential -is [pscredential]; $credential.UserName; $credential.Password.Length";
    private const string SamplePassword = "synthetic-credential-test";

    [Theory]
    [InlineData(@"Get-Credential -UserName 'LAB\Named.User' -Title 'Sign in' -Message 'Synthetic sign-in'", @"LAB\Named.User", "Sign in", "Synthetic sign-in")]
    [InlineData("Get-Credential", "", null, null)]
    [InlineData("Get-Credential 'Positional.User@lab.invalid'", "Positional.User@lab.invalid", null, null)]
    public async Task GetCredentialPromptsAndReturnsTheExactEditedUsername(
        string command, string initialName, string? title, string? message)
    {
        using var timeout = Deadline();
        await using var session = new PowerShellSession("sdk-credential");
        var run = await StartAsync(session, $"$credential = {command}; {CredentialOutput}", timeout.Token);
        var prompt = await run.NextPromptAsync();
        Assert.Equal(new HostPromptCredential(initialName, "", false, true, true, true), prompt.Credential);
        if (title is not null) Assert.Equal(title, prompt.Title);
        if (message is not null) Assert.Equal(message, prompt.Message);

        const string editedName = @"OTHER\Edited.User";
        using (var password = CreatePassword(SamplePassword))
        {
            Assert.True(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Credential(editedName, password)));
            Assert.False(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Credential(editedName, password)));
        }

        await run.AssertCredentialAsync(prompt, editedName, SamplePassword.Length);
        Assert.DoesNotContain(run.Events, item => item.ToString().Contains(SamplePassword, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Generic", "AlwaysPrompt", false, false, true, false)]
    [InlineData("Domain", "ValidateUserNameSyntax", false, true, false, true)]
    [InlineData("Domain", "ReadOnlyUserName", true, true, false, true)]
    public async Task SixArgumentPromptPreservesTargetAndOptionFlagsAndAcceptsAnExplicitEmptyPassword(
        string types, string options, bool readOnly, bool validate, bool generic, bool domain)
    {
        using var timeout = Deadline();
        await using var session = new PowerShellSession("credential-options");
        var script = $$"""
            $credential = $Host.UI.PromptForCredential('Scoped sign-in', 'Synthetic only', 'LAB\Fixed.User', 'test-target.invalid',
                [System.Management.Automation.PSCredentialTypes]::{{types}}, [System.Management.Automation.PSCredentialUIOptions]::{{options}})
            {{CredentialOutput}}
            """;
        var run = await StartAsync(session, script, timeout.Token);
        var prompt = await run.NextPromptAsync();
        Assert.Equal("Scoped sign-in", prompt.Title);
        Assert.Equal("Synthetic only", prompt.Message);
        Assert.Equal(new HostPromptCredential(@"LAB\Fixed.User", "test-target.invalid", readOnly, validate, generic, domain), prompt.Credential);

        using var empty = new SecureString();
        const string editedName = @"LAB\fixed.user";
        if (readOnly)
        {
            Assert.False(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Credential(editedName, empty)));
        }
        var expectedName = readOnly ? @"LAB\Fixed.User" : editedName;
        Assert.True(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Credential(expectedName, empty)));
        await run.AssertCredentialAsync(prompt, expectedName, 0);
    }

    [Fact]
    public async Task InvalidRepliesDoNotConsumeThePromptAndTheAcceptedPasswordSurvivesCallerDisposal()
    {
        using var timeout = Deadline();
        await using var session = new PowerShellSession("credential-validation");
        var script = "$credential = Get-Credential; $null = Read-Host -Prompt 'Release credential result'; " + CredentialOutput;
        var run = await StartAsync(session, script, timeout.Token);
        var prompt = await run.NextPromptAsync();

        Assert.Equal(256, HostPromptRequest.MaximumUserNameLength);
        var maximumName = new string('U', HostPromptRequest.MaximumUserNameLength);
        using var empty = new SecureString();
        Assert.False(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Line("not a credential")));
        Assert.False(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Secret(empty)));
        Assert.False(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Choice(0)));
        foreach (var invalid in new[] { "", "  ", "user\tname", "user\nname", "user\0name", maximumName + "X" })
        {
            Assert.False(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Credential(invalid, empty)));
        }

        var disposed = new SecureString();
        disposed.Dispose();
        Assert.False(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Credential(maximumName, disposed)));
        using var oversized = CreatePassword(new string('x', HostPromptRequest.MaximumInputLength + 1));
        Assert.False(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Credential(maximumName, oversized)));

        using (var password = CreatePassword(new string('x', HostPromptRequest.MaximumInputLength)))
        {
            Assert.True(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Credential(maximumName, password)));
        }

        await run.AssertClosedAsync(prompt);
        // Keep the script from reading the credential until the caller's SecureString has been disposed.
        var gate = (await run.NextAsync<HostPromptRequestedEvent>()).Request;
        Assert.Equal(HostPromptKind.Text, gate.Kind);
        Assert.False(session.TryReplyToHostPrompt(prompt.Id, new HostPromptResponse.Credential(maximumName, empty)));
        Assert.False(session.TryReplyToHostPrompt(gate.Id, new HostPromptResponse.Credential(maximumName, empty)));
        Assert.True(session.TryReplyToHostPrompt(gate.Id, new HostPromptResponse.Line("continue")));
        await run.AssertCredentialAsync(gate, maximumName, HostPromptRequest.MaximumInputLength);
    }

    [Fact]
    public async Task ConcurrentRunspacesCannotAnswerEachOthersCredentialRequests()
    {
        using var timeout = Deadline();
        await using var first = new PowerShellSession("credential-first");
        await using var second = new PowerShellSession("credential-second");
        const string script = "$credential = Get-Credential; " + CredentialOutput;
        var firstRun = await StartAsync(first, script, timeout.Token);
        var firstPrompt = await firstRun.NextPromptAsync();
        var secondRun = await StartAsync(second, script, timeout.Token);
        var secondPrompt = await secondRun.NextPromptAsync();
        Assert.NotEqual(firstPrompt.Id, secondPrompt.Id);

        using var empty = new SecureString();
        var firstReply = new HostPromptResponse.Credential("First.User", empty);
        var secondReply = new HostPromptResponse.Credential("Second.User", empty);
        Assert.False(first.TryReplyToHostPrompt(secondPrompt.Id, secondReply));
        Assert.False(second.TryReplyToHostPrompt(firstPrompt.Id, firstReply));
        Assert.True(second.TryReplyToHostPrompt(secondPrompt.Id, secondReply));
        await secondRun.AssertCredentialAsync(secondPrompt, "Second.User", 0);
        Assert.True(first.TryReplyToHostPrompt(firstPrompt.Id, firstReply));
        await firstRun.AssertCredentialAsync(firstPrompt, "First.User", 0);
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("cancel request")]
    [InlineData("cancel owner")]
    public async Task StoppingACredentialRequestRetiresItsIdEvenDuringTheNextExecution(string action)
    {
        using var timeout = Deadline();
        using var owner = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        await using var session = new PowerShellSession("credential-stop");
        const string script = "try { $null = Get-Credential } catch { 'caught' }; 'must not continue'";
        var run = await StartAsync(session, script, timeout.Token, owner.Token);
        var retired = await run.NextPromptAsync();
        switch (action)
        {
            case "stop": await session.StopAsync().WaitAsync(timeout.Token); break;
            case "cancel request": Assert.True(await session.TryCancelHostPromptAsync(retired.Id).WaitAsync(timeout.Token)); break;
            case "cancel owner": await owner.CancelAsync(); break;
        }

        await run.AssertClosedAsync(retired);
        var stopped = await run.CompleteAsync();
        Assert.True(stopped.WasStopped);
        Assert.Empty(stopped.OutputObjects);

        var next = await StartAsync(session, "$credential = Get-Credential; " + CredentialOutput, timeout.Token);
        var current = await next.NextPromptAsync();
        Assert.NotEqual(retired.Id, current.Id);
        using var empty = new SecureString();
        Assert.False(session.TryReplyToHostPrompt(retired.Id, new HostPromptResponse.Credential("Stale.User", empty)));
        Assert.False(await session.TryCancelHostPromptAsync(retired.Id).WaitAsync(timeout.Token));
        Assert.True(session.TryReplyToHostPrompt(current.Id, new HostPromptResponse.Credential("Next.User", empty)));
        await next.AssertCredentialAsync(current, "Next.User", 0);
    }

    private static SecureString CreatePassword(string synthetic)
    {
        var password = new SecureString();
        foreach (var character in synthetic) password.AppendChar(character);
        return password;
    }

    private static CancellationTokenSource Deadline()
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        return timeout;
    }

    private static async Task<CredentialRun> StartAsync(PowerShellSession session, string script, CancellationToken timeout,
        CancellationToken? owner = null) =>
        new(await session.ExecuteAsync(new ExecutionRequest(script) { AllowHostInteraction = true }, owner ?? timeout), timeout);

    private sealed class CredentialRun(ChannelReader<SessionEvent> reader, CancellationToken timeout)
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
            throw new InvalidOperationException($"No {typeof(T).Name}. Observed {string.Join("; ", Events.Select(item => item.GetType().Name))}.");
        }

        internal async Task<HostPromptRequest> NextPromptAsync()
        {
            var request = (await NextAsync<HostPromptRequestedEvent>()).Request;
            Assert.Equal(HostPromptKind.Credential, request.Kind);
            return request;
        }

        internal async Task AssertClosedAsync(HostPromptRequest prompt) =>
            Assert.Equal(prompt.Id, (await NextAsync<HostPromptClosedEvent>()).RequestId);

        internal async Task<ExecutionSummary> CompleteAsync() => (await NextAsync<ExecutionCompletedEvent>()).Summary;

        internal async Task AssertCredentialAsync(HostPromptRequest prompt, string username, int passwordLength)
        {
            await AssertClosedAsync(prompt);
            var summary = await CompleteAsync();
            Assert.False(summary.WasStopped);
            Assert.Empty(summary.Errors);
            Assert.Equal(new object?[] { true, username, passwordLength }, summary.OutputObjects);
        }
    }
}
