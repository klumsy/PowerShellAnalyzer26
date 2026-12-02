using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class ScriptLaunchTests
{
    [Theory]
    [InlineData("relative/path", null, null, "absolute")]
    [InlineData(null, "{\"name\":1,\"NAME\":2}", null, "unique")]
    [InlineData(null, "{\"-Verbose\":true}", null, "leading dash")]
    [InlineData(null, null, "{\"name\":42}", "JSON array")]
    [InlineData(null, "{\"name\":{\"data\":1}}", null, "values")]
    [InlineData(null, null, "[1e999]", "finite")]
    [InlineData(null, null, "[\"\\uD800\"]", "Unicode")]
    public void InvalidSettingsAreRejectedWithoutInvokingPowerShell(string? path, string? named, string? positional, string message)
    {
        Assert.False(ScriptLaunchOptions.TryParse(path, named, positional, out var options, out var error));
        Assert.Null(options);
        Assert.Contains(message, error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BindsLiteralTypedValuesInTheExactScriptAndRestoresThePreviousProvider(bool fromDraft)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        var root = Directory.CreateTempSubdirectory("psa-launch-binding-");
        try
        {
            var working = root.CreateSubdirectory("relay [west]").FullName;
            root.CreateSubdirectory("relay w");
            var path = Path.Combine(root.FullName, "Run-Relay.ps1");
            const string source = """
                [CmdletBinding()]
                param(
                    [Parameter(Position=0)][string] $Task,
                    [Parameter(Position=1)][int] $Batch,
                    [string[]] $Nodes,
                    [switch] $Fast,
                    [AllowEmptyString()][string] $Label
                )
                $Task
                $Batch
                $Nodes -join '|'
                $Fast.IsPresent
                $Label.Length
                (Get-Location).ProviderPath
                $PSCommandPath
                Set-Location Variable:
                """;
            await File.WriteAllTextAsync(path, fromDraft ? "throw 'Must not run the disk version'" : source, token);
            await using var session = new PowerShellSession("script-launch-binding");
            var startedAt = await ExecuteAsync(session, new("Set-Location Env:; (Get-Location).Path", AddToHistory: false), token);
            var input = Options(working, """{"Nodes":["east","west"],"Fast":true,"Label":""}""",
                """["-x; $('must not run')",42]""");
            var request = Request(path, source, input, fromDraft);
            var result = await ExecuteAsync(session, request, token);
            Assert.Empty(result.Errors);
            Assert.Equal(new object?[] { "-x; $('must not run')", 42, "east|west", true, 0, working, path }, result.OutputObjects);
            var restored = await ExecuteAsync(session, new("(Get-Location).Path; @(Get-History).Count; Test-Path variable:__psaNamed",
                AddToHistory: false), token);
            Assert.Equal(new object?[] { Assert.Single(startedAt.OutputObjects), 0, false }, restored.OutputObjects);
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfiguredHostPromptCanBeAnsweredOrStoppedAndLocationIsRestored(bool stop)
    {
        using var deadline = Deadline();
        var token = deadline.Token;
        var root = Directory.CreateTempSubdirectory("psa-launch-prompt-");
        try
        {
            var path = Path.Combine(root.FullName, "Request.ps1");
            const string script = """
                param([string] $Name)
                '{0}: {1}' -f $Name, (Read-Host 'Signal')
                """;
            await File.WriteAllTextAsync(path, script, token);
            await using var session = new PowerShellSession("script-launch-prompt");
            var initial = await ExecuteAsync(session, new("(Get-Location).Path", AddToHistory: false), token);
            var reader = await session.ExecuteAsync(Request(path, script, Options(root.FullName, """{"Name":"Relay"}""", null))
                with { AllowHostInteraction = true }, token);
            ExecutionSummary? result = null;
            var prompted = false;
            await foreach (var message in reader.ReadAllAsync(token))
            {
                if (message is HostPromptRequestedEvent prompt)
                {
                    Assert.False(prompted);
                    prompted = true;
                    if (stop)
                        await session.StopAsync(token);
                    else
                        Assert.True(session.TryReplyToHostPrompt(prompt.Request.Id, new HostPromptResponse.Line("ready")));
                }
                if (message is ExecutionCompletedEvent completed)
                    result = completed.Summary;
            }
            Assert.True(prompted);
            Assert.NotNull(result);
            Assert.Equal(stop, result.WasStopped);
            if (!stop) Assert.Equal("Relay: ready", Assert.Single(result.OutputObjects));
            var restored = await ExecuteAsync(session, new("(Get-Location).Path", AddToHistory: false), token);
            Assert.Equal(initial.OutputObjects, restored.OutputObjects);
        }
        finally { root.Delete(recursive: true); }
    }

    private static ScriptLaunchOptions Options(string? directory, string? named, string? positional)
    {
        Assert.True(ScriptLaunchOptions.TryParse(directory, named, positional, out var result, out var error), error);
        return result!;
    }

    private static ExecutionRequest Request(string path, string source, ScriptLaunchOptions options, bool fromDraft = false) =>
        new("Run verified script", ExecutionKind.File, SourcePath: path, AddToHistory: false,
            FileTextOverride: fromDraft ? source : null, ExpectedSavedFileText: fromDraft ? null : source) { ScriptLaunch = options };

    private static async Task<ExecutionSummary> ExecuteAsync(PowerShellSession session, ExecutionRequest request, CancellationToken token) =>
        await ReadSummaryAsync(await session.ExecuteAsync(request, token), token);

    private static async Task<ExecutionSummary> ReadSummaryAsync(ChannelReader<SessionEvent> reader, CancellationToken token)
    {
        await foreach (var item in reader.ReadAllAsync(token))
            if (item is ExecutionCompletedEvent finished)
                return finished.Summary;
        throw new InvalidOperationException("Execution did not publish a summary.");
    }

    private static CancellationTokenSource Deadline()
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        return deadline;
    }
}
