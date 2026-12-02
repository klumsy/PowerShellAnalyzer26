using System.Text.Json;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class OwnedScriptLaunchTests
{
    [Fact]
    public async Task ConfiguredPrivateEntryHasNativeFileIdentityAndBoundLiteralValues()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var token = deadline.Token;
        var root = Directory.CreateTempSubdirectory("psa-private-configured-");
        try
        {
            var scriptFolder = root.CreateSubdirectory("Saved source");
            var location = root.CreateSubdirectory("Relay [staging] 'A'").FullName;
            var path = Path.Combine(scriptFolder.FullName, "Inspect-Relay.ps1");
            const string label = "North 'Ridge' $(Write-Output should-not-evaluate)";
            const string source = """
                [CmdletBinding()]
                param(
                    [Parameter(Position=0, Mandatory)][string]$Station,
                    [Parameter(Mandatory)][int[]]$Samples,
                    [switch]$DryRun
                )
                $Station
                $Samples.GetType().FullName
                ($Samples -join ',')
                $DryRun.IsPresent
                $PSScriptRoot
                (Get-Location).ProviderPath
                """;
            await File.WriteAllTextAsync(path, source, token);
            Assert.True(ScriptLaunchOptions.TryParse(location, """{"Samples":[13,21],"DryRun":true}""",
                JsonSerializer.Serialize(new[] { label }), out var options, out var error), error);
            var originalProcessLocation = Environment.CurrentDirectory;
            await using var invocation = await new OwnedScriptDebugLauncher(new ObjectInspectionService())
                .LaunchAsync(path, source, [], options, token);
            DebugStopInfo? stop = null;
            ExecutionSummary? summary = null;
            await foreach (var item in invocation.Events.ReadAllAsync(token))
            {
                Assert.IsNotType<HostPromptRequestedEvent>(item);
                if (item is DebuggerStoppedEvent paused)
                {
                    Assert.Null(stop);
                    stop = paused.StopInfo;
                    Assert.Equal((path, 7, 1), (stop.ScriptPath, stop.Line, stop.Column));
                    Assert.Equal(source, Assert.Single(stop.CallStack, frame => frame.Index == stop.ActiveFrameIndex).DataTips?.SourceText);
                    Assert.True(await invocation.TryResumeAsync(stop.StopId, DebugResumeActionKind.Continue).WaitAsync(token));
                }
                else if (item is ExecutionCompletedEvent done) summary = done.Summary;
            }
            Assert.NotNull(stop);
            Assert.NotNull(summary);
            Assert.False(summary.WasStopped);
            Assert.Empty(summary.Errors);
            Assert.Equal(new object[] { label, "System.Int32[]", "13,21", true, scriptFolder.FullName, location }, summary.OutputObjects);
            Assert.Equal(originalProcessLocation, Environment.CurrentDirectory);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task DisappearingConfiguredFolderCannotRunThePrivateFile()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var token = deadline.Token;
        var root = Directory.CreateTempSubdirectory("psa-private-missing-configured-");
        try
        {
            var path = Path.Combine(root.FullName, "Should-Not-Run.ps1");
            const string source = "'must not run'";
            await File.WriteAllTextAsync(path, source, token);
            Assert.True(ScriptLaunchOptions.TryParse(Path.Combine(root.FullName, "missing"), "{}", "[]",
                out var options, out var error), error);
            await using var invocation = await new OwnedScriptDebugLauncher(new ObjectInspectionService())
                .LaunchAsync(path, source, [], options, token);
            ExecutionSummary? summary = null;
            await foreach (var item in invocation.Events.ReadAllAsync(token))
            {
                Assert.IsNotType<DebuggerStoppedEvent>(item);
                if (item is ExecutionCompletedEvent done) summary = done.Summary;
            }
            Assert.NotNull(summary);
            Assert.Empty(summary.OutputObjects);
            Assert.Contains(summary.Errors, message => message.Contains("directory", StringComparison.OrdinalIgnoreCase));
        }
        finally { root.Delete(recursive: true); }
    }
}
