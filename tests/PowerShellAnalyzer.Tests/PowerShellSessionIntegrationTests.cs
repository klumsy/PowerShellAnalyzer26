using System.Diagnostics;
using System.Management.Automation;
using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Infrastructure;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class PowerShellSessionIntegrationTests
{
    [Fact]
    public async Task StreamsOutputAndProgressFromRealScript()
    {
        await using var session = new PowerShellSession("integration-streaming");

        var script = """
            $ProgressPreference = 'Continue'
            1..3 | ForEach-Object {
                Write-Output "tick:$($_)"
                Write-Progress -Activity 'Streaming' -Status "step:$($_)" -PercentComplete ($_ * 33)
                Start-Sleep -Milliseconds 150
            }
            Write-Warning 'warning-finished'
            """;

        var stopwatch = Stopwatch.StartNew();
        var reader = await session.ExecuteAsync(new ExecutionRequest(script));
        var firstMeaningfulEvent = await ReadUntilAsync(
            reader,
            static item => item is OutputReceivedEvent,
            TimeSpan.FromSeconds(2));

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(1));
        Assert.NotNull(firstMeaningfulEvent);

        var events = await ReadRemainingAsync(reader);
        if (firstMeaningfulEvent is not null)
        {
            events = [firstMeaningfulEvent, .. events];
        }

        var outputs = events.OfType<OutputReceivedEvent>().Select(static output => output.Text).ToArray();

        Assert.Equal(["tick:1", "tick:2", "tick:3"], outputs);
        Assert.NotEmpty(events.OfType<ProgressUpdatedEvent>());
        Assert.Single(events.OfType<WarningReceivedEvent>(), static warning => warning.Text.Contains("warning-finished", StringComparison.Ordinal));
        Assert.Single(events.OfType<ExecutionCompletedEvent>());
    }

    [Fact]
    public async Task PreservesNativeProgressHierarchyOperationAndCompletion()
    {
        var token = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("integration-progress-details");
        var stream = await session.ExecuteAsync(new ExecutionRequest("""
            $ProgressPreference = 'Continue'
            Write-Progress -Id 11 -Activity 'Deploy' -PercentComplete 24 -SecondsRemaining 180
            Write-Progress -Id 25 -ParentId 11 -Activity 'Verify' -CurrentOperation 'Check package digest'
            Write-Progress -Id 25 -ParentId 11 -Activity 'Verify' -Completed
            Write-Progress -Id 11 -Activity 'Deploy' -Completed
            """), token);
        var updates = new List<ProgressUpdate>();
        await foreach (var e in stream.ReadAllAsync(token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(e);
            if (e is ProgressUpdatedEvent progress) updates.Add(progress.Progress);
        }
        Assert.Equal([11, 25, 25, 11], updates.Select(update => update.ActivityId));
        Assert.Equal((-1, 24, 180), (updates[0].ParentActivityId, updates[0].PercentComplete, updates[0].SecondsRemaining));
        Assert.Equal((11, "Check package digest", -1), (updates[1].ParentActivityId, updates[1].CurrentOperation, updates[1].PercentComplete));
        Assert.Equal([false, false, true, true], updates.Select(update => update.IsCompleted));
    }

    [Fact]
    public async Task PublishesRawObjectsBeforeBarrierAndPreservesEveryOccurrence()
    {
        using var barrier = new PipelineTestBarrier();
        await using var session = new PowerShellSession("integration-raw-streaming");
        var script = $$"""
            $row = [pscustomobject]@{ PSTypeName = 'PSA.TestRow'; Name = 'early'; Count = 7 }
            $row
            {{barrier.WaitScript}}
            $builder = [System.Text.StringBuilder]::new('decorated')
            $builder | Add-Member NoteProperty Label 'extra'
            $builder
            ,@('not', 'enumerated')
            $null
            [int]42
            $row
            $builder
            """;

        var cancellationToken = TestContext.Current.CancellationToken;
        var reader = await session.ExecuteAsync(new ExecutionRequest(script), cancellationToken);
        await barrier.WaitUntilReachedAsync(cancellationToken);
        var first = Assert.IsType<OutputReceivedEvent>(await ReadUntilAsync(
            reader, static item => item is OutputReceivedEvent or ExecutionCompletedEvent, TimeSpan.FromSeconds(5)));
        Assert.False(barrier.IsReleased);
        Assert.False(reader.Completion.IsCompleted);
        var row = Assert.IsType<PSObject>(first.Value);
        Assert.Equal("PSA.TestRow", row.TypeNames[0]);
        Assert.Equal("early", row.Properties["Name"].Value);
        Assert.Equal(7, row.Properties["Count"].Value);

        barrier.Release();
        var events = await ReadRemainingAsync(reader);
        var outputs = new[] { first }.Concat(events.OfType<OutputReceivedEvent>()).ToArray();
        Assert.Collection(outputs,
            output => Assert.Same(row, output.Value),
            output =>
            {
                var builder = Assert.IsType<PSObject>(output.Value);
                Assert.IsType<System.Text.StringBuilder>(builder.BaseObject);
                Assert.Equal("extra", builder.Properties["Label"].Value);
            },
            output => Assert.Equal(["not", "enumerated"], Assert.IsType<object[]>(output.Value)),
            output => Assert.Null(output.Value),
            output => Assert.Equal(42, Assert.IsType<int>(output.Value)),
            output => Assert.Same(row, output.Value),
            output =>
            {
                var builder = Assert.IsType<PSObject>(output.Value);
                Assert.Same(((PSObject)outputs[1].Value!).BaseObject, builder.BaseObject);
                Assert.Equal("extra", builder.Properties["Label"].Value);
            });
        Assert.Contains(events.OfType<ConsoleTextReceivedEvent>(), static item =>
            item.Text.Contains("Name", StringComparison.Ordinal) && item.Text.Contains("Count", StringComparison.Ordinal));
        var completed = Assert.IsType<ExecutionCompletedEvent>(events.Last());
        Assert.False(completed.Summary.WasStopped);
        Assert.Empty(completed.Summary.Errors);
        Assert.Equal(outputs.Length, completed.Summary.OutputObjects.Count);
        for (var index = 0; index < outputs.Length; index++)
        {
            Assert.Same(outputs[index].Value, completed.Summary.OutputObjects[index]);
        }
    }

    [Fact]
    public async Task ResultPreviewDoesNotInvokeScriptToStringInTheFormattingPipeline()
    {
        await using var session = new PowerShellSession("integration-live-preview");
        var events = await ReadRemainingAsync(await session.ExecuteAsync(new ExecutionRequest("""
            $global:previewCalls = 0
            $row = [pscustomobject]@{ Name = 'formatter-row' }
            $row | Add-Member ScriptMethod ToString { $global:previewCalls++; 'script-tostring' } -Force
            $row
            $global:previewCalls
            """), TestContext.Current.CancellationToken));

        var completed = Assert.IsType<ExecutionCompletedEvent>(events.Last());
        Assert.Empty(completed.Summary.Errors);
        Assert.Equal(2, completed.Summary.OutputObjects.Count);
        Assert.Equal(0, Assert.IsType<int>(completed.Summary.OutputObjects[1]));
        Assert.Contains(events.OfType<ConsoleTextReceivedEvent>(), item => item.Text.Contains("formatter-row", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ParsesInvalidScriptAndReturnsLineInformation()
    {
        await using var session = new PowerShellSession("integration-parse");

        var issues = await session.ParseAsync("Get-Process | ForEach-Object {");

        Assert.NotEmpty(issues);
        Assert.Equal(1, issues[0].Line);
    }

    [Fact]
    public async Task ReturnsHelpForBuiltInCmdlet()
    {
        await using var session = new PowerShellSession("integration-help");

        var help = await session.GetHelpAsync("Get-Process");

        Assert.Equal("Get-Process", help.CommandName);
        Assert.Equal("Get-Process", help.Query);
        Assert.False(string.IsNullOrWhiteSpace(help.Synopsis));
        Assert.NotEmpty(help.SyntaxItems);
        Assert.NotEmpty(help.Parameters);
        Assert.False(string.IsNullOrWhiteSpace(help.RawText));
        Assert.Contains("Get-Process", help.RawText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task BootstrapsLegacyPsaHelpersIntoEachRunspace()
    {
        await using var session = new PowerShellSession("integration-psa-helpers");

        var reader = await session.ExecuteAsync(new ExecutionRequest(
            "Get-Command Out-PSAhtml, Out-PSAchart, Get-HelpAsHtml, gethelpAsHtml | Select-Object -ExpandProperty Name"));
        var events = await ReadRemainingAsync(reader);
        var outputs = events.OfType<OutputReceivedEvent>().Select(static output => output.Text).ToArray();

        Assert.Contains("Out-PSAhtml", outputs);
        Assert.Contains("Out-PSAchart", outputs);
        Assert.Contains("Get-HelpAsHtml", outputs);
        Assert.Contains("gethelpAsHtml", outputs);
    }

    [Fact]
    public async Task OutPsaHtmlConvertsObjectsIntoHtmlOutput()
    {
        await using var session = new PowerShellSession("integration-out-psahtml");

        var reader = await session.ExecuteAsync(new ExecutionRequest(
            "Get-Process | Select-Object -First 3 Name, Id, CPU | Out-PSAhtml"));
        var events = await ReadRemainingAsync(reader);
        var htmlOutput = Assert.Single(events.OfType<OutputReceivedEvent>());

        Assert.Contains("<html", htmlOutput.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<table", htmlOutput.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetHelpAsHtmlReturnsHtmlDocument()
    {
        await using var session = new PowerShellSession("integration-get-help-as-html");

        var reader = await session.ExecuteAsync(new ExecutionRequest("gethelpAsHtml Get-Process | Out-PSAhtml"));
        var events = await ReadRemainingAsync(reader);
        var htmlOutput = Assert.Single(events.OfType<OutputReceivedEvent>());

        Assert.Contains("<html", htmlOutput.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Get-Process", htmlOutput.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OutPsaChartPreservesPipelineObjectsForChartProjection()
    {
        await using var session = new PowerShellSession("integration-out-psachart");

        var reader = await session.ExecuteAsync(new ExecutionRequest("""
            1..4 | ForEach-Object {
                [pscustomobject]@{
                    Label = "Item$($_)"
                    Value = $_ * 10
                }
            } | Out-PSAchart
            """));
        var events = await ReadRemainingAsync(reader);
        var outputs = events.OfType<OutputReceivedEvent>().ToArray();

        Assert.Equal(4, outputs.Length);
        Assert.All(outputs, static output => Assert.Contains("Item", output.Text, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReturnsProviderDrives()
    {
        await using var session = new PowerShellSession("integration-drives");

        var drives = await session.GetDrivesAsync();

        Assert.NotEmpty(drives);
        Assert.Contains(drives, drive => drive.ProviderName.Length > 0);
        Assert.Contains(drives, static drive => drive.RawValue is not null);
        Assert.Equal(@"Microsoft.PowerShell.Core\Alias::", Assert.Single(drives, drive => drive.Name == "Alias").LiteralProviderPath);
        Assert.All(
            drives.Where(static drive => string.Equals(drive.ProviderName, "FileSystem", StringComparison.OrdinalIgnoreCase)),
            static drive => Assert.True(Path.IsPathRooted(drive.DisplayPath), $"Expected rooted display path, got '{drive.DisplayPath}'."));
        Assert.All(
            drives.Where(static drive => !string.Equals(drive.ProviderName, "FileSystem", StringComparison.OrdinalIgnoreCase)),
            static drive => Assert.False(string.IsNullOrWhiteSpace(drive.DisplayPath), $"Expected provider-qualified display path for '{drive.Name}'."));
    }

    [Fact]
    public async Task ResolvesTheMountedDriveRootSeparatelyFromItsLiteralWorkingLocation()
    {
        var root = Directory.CreateTempSubdirectory("psa-provider-literal-[root]'-");
        try
        {
            var exact = root.CreateSubdirectory("scope[1]");
            var wildcardMatch = root.CreateSubdirectory("scope1");
            var token = TestContext.Current.CancellationToken;
            await File.WriteAllTextAsync(Path.Combine(exact.FullName, "leaf[1]'.ps1"), "# literal", token);
            await File.WriteAllTextAsync(Path.Combine(wildcardMatch.FullName, "wrong.ps1"), "# wildcard", token);
            await using var session = new PowerShellSession("integration-literal-provider-location");
            var escapedRoot = root.FullName.Replace("'", "''", StringComparison.Ordinal);
            var command = $"New-PSDrive -Name LiteralCopy -PSProvider FileSystem -Root '{escapedRoot}' -Scope Global | Out-Null; "
                + "Set-Location -LiteralPath 'LiteralCopy:scope[1]'";
            var reader = await session.ExecuteAsync(new ExecutionRequest(command), token);
            Assert.Empty((await ReadRemainingAsync(reader)).OfType<ErrorReceivedEvent>());

            const string prefix = @"Microsoft.PowerShell.Core\FileSystem::";
            var drive = Assert.Single(await session.GetDrivesAsync(token), item => item.Name == "LiteralCopy");
            Assert.Equal(prefix + root.FullName, drive.LiteralProviderPath);
            Assert.Equal(new[] { "scope1", "scope[1]" },
                (await session.GetChildrenAsync(drive.LocationPath!, token)).Select(item => item.Name).Order(StringComparer.Ordinal));
            var admission = Assert.IsAssignableFrom<ProviderLocationContext>(session.CaptureProviderLocationContext());
            var location = Assert.IsType<ProviderEntry>((await session.TryResolveProviderPathAsync(admission, ".", token)).Entry);
            Assert.Equal(prefix + exact.FullName, location.LiteralProviderPath);
            Assert.StartsWith("LiteralCopy:", location.LocationPath, StringComparison.Ordinal);
            var child = Assert.Single(await session.GetChildrenAsync(location.LocationPath!, token));
            Assert.Equal(prefix + Path.Combine(exact.FullName, "leaf[1]'.ps1"), child.LiteralProviderPath);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ReturnsChildrenForRealFileSystemPath()
    {
        await using var session = new PowerShellSession("integration-provider-children");
        var repoRoot = TestPaths.FindRepoRoot();

        var children = await session.GetChildrenAsync(repoRoot);

        Assert.NotEmpty(children);
        Assert.Contains(children, static child => child.Name.Equals("src", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(children, static child => child.IsContainer);
        Assert.Contains(children, static child => child.RawValue is not null);

        var folder = Assert.Single(children, child => child.Name == "src");
        var folderRecord = Assert.IsType<PSObject>(folder.RawValue);
        Assert.Equal(folderRecord.Properties["PSPath"].Value, folder.LiteralProviderPath);
        Assert.Null(folder.SizeBytes);
        Assert.Null(folderRecord.Properties["SizeBytes"].Value);
        var snapshot = await session.InspectObjectAsync(folderRecord, previewOnly: true, debuggerStop: null, debuggerFrame: 0);
        Assert.Equal("<null>", Assert.Single(snapshot!.SummaryEntries, property => property.Name == "SizeBytes").Value);

        var solution = Assert.Single(children, child => child.Name == "PowerShellAnalyzer26.sln");
        Assert.Equal(new FileInfo(solution.DisplayPath).Length, solution.SizeBytes);
        var fileSize = Assert.IsType<PSObject>(solution.RawValue).Properties["SizeBytes"].Value;
        Assert.Equal(solution.SizeBytes, Assert.IsType<long>(PSObject.AsPSObject(fileSize).BaseObject));
    }

    [Fact]
    public async Task ReturnsChildrenForProviderQualifiedAliasPath()
    {
        await using var session = new PowerShellSession("integration-provider-alias-children");

        var children = await session.GetChildrenAsync("Alias:");

        Assert.NotEmpty(children);
        Assert.Contains(children, static child => !string.IsNullOrWhiteSpace(child.Name));
        Assert.All(children, static child => Assert.Equal("Alias", child.ProviderName, ignoreCase: true));

        var alias = children[0];
        var record = Assert.IsType<PSObject>(alias.RawValue);
        Assert.Equal(@"Microsoft.PowerShell.Core\Alias::" + alias.Name, alias.LiteralProviderPath);
        Assert.Equal(record.Properties["PSPath"].Value, alias.LiteralProviderPath);
        Assert.Null(alias.LastModifiedUtc);
        Assert.Null(record.Properties["LastModifiedUtc"].Value);
        var snapshot = await session.InspectObjectAsync(record, previewOnly: true, debuggerStop: null, debuggerFrame: 0);
        Assert.Equal("<null>", Assert.Single(snapshot!.SummaryEntries, property => property.Name == "LastModifiedUtc").Value);
    }

    [Fact]
    public async Task ExecutesFullPs1Fixture()
    {
        await using var session = new PowerShellSession("integration-script-file");
        var scriptPath = TestPaths.GetFixturePath("full-script.ps1");
        var escapedPath = scriptPath.Replace("'", "''", StringComparison.Ordinal);

        var reader = await session.ExecuteAsync(new ExecutionRequest($"& '{escapedPath}'", ExecutionKind.File, scriptPath, scriptPath));
        var events = await ReadRemainingAsync(reader);
        var outputs = events.OfType<OutputReceivedEvent>().ToArray();

        Assert.Contains(outputs, output => output.Text == "script-start");
        Assert.Contains(outputs, output => output.Text == "script-end");
        Assert.Contains(outputs, output => output.Value is System.Xml.XmlDocument);
        Assert.NotEmpty(events.OfType<ProgressUpdatedEvent>());
    }

    [Fact]
    public async Task ImportsModuleAndExecutesExportedFunction()
    {
        await using var session = new PowerShellSession("integration-module");
        var modulePath = TestPaths.GetFixturePath("SampleModule", "SampleModule.psm1");
        var escapedPath = modulePath.Replace("'", "''", StringComparison.Ordinal);

        var script = $"""
            Import-Module '{escapedPath}' -Force
            Get-SampleModuleResult -Name 'Codex'
            """;

        var reader = await session.ExecuteAsync(new ExecutionRequest(script, ExecutionKind.Module));
        var events = await ReadRemainingAsync(reader);

        Assert.NotEmpty(events.OfType<VerboseReceivedEvent>());
        Assert.Contains(events.OfType<OutputReceivedEvent>(), static output => output.Text.Contains("Codex", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReturnsCompletionMatchesForBuiltInCmdlet()
    {
        await using var session = new PowerShellSession("integration-completion");

        var completions = await session.CompleteAsync("Get-Pro", "Get-Pro".Length);

        var command = Assert.Single(completions, static item => item.CompletionText == "Get-Process");
        Assert.Equal(CompletionKind.Command, command.Kind);
        Assert.Equal("Get-Process", command.ListItemText);
        Assert.Contains("-InputObject", command.ToolTip);
    }

    [Fact]
    public async Task ReturnsCompletionMatchesForDotNetStaticMembers()
    {
        await using var session = new PowerShellSession("integration-completion-dotnet-static");

        var script = "[string]::Is";
        var completions = await session.CompleteAsync(script, script.Length);

        Assert.Contains(
            completions,
            static item => CompletionContains(item, "IsNullOrEmpty") || CompletionContains(item, "IsNullOrWhiteSpace"));
    }

    [Fact]
    public async Task ReturnsCompletionMatchesForDotNetInstanceMembers()
    {
        await using var session = new PowerShellSession("integration-completion-dotnet-instance");

        var script = """
            $process = [System.Diagnostics.Process]::GetCurrentProcess()
            $process.
            """;

        var completions = await session.CompleteAsync(script, script.Length);

        Assert.Contains(
            completions,
            static item => CompletionContains(item, "Kill") || CompletionContains(item, "Id") || CompletionContains(item, "ProcessName"));
    }

    [Fact]
    public async Task ReturnsCompletionMatchesForPowerShellObjectMembers()
    {
        await using var session = new PowerShellSession("integration-completion-psobject");

        var script = """
            $item = [pscustomobject]@{
                Name = 'alpha'
                Count = 3
            }
            $item.
            """;

        var completions = await session.CompleteAsync(script, script.Length);

        Assert.Contains(completions, static item => CompletionContains(item, "Name"));
        Assert.Contains(completions, static item => CompletionContains(item, "Count"));
    }

    [Fact]
    public async Task ReturnsCompletionMatchesForCmdletParameters()
    {
        await using var session = new PowerShellSession("integration-completion-parameters");

        var script = "Get-Process -Na";
        var completions = await session.CompleteAsync(script, script.Length);

        Assert.Contains(completions, static item => CompletionContains(item, "-Name"));
        Assert.Contains(completions, static item => item.ReplacementIndex >= 0 && item.ReplacementLength >= 0);
    }

    [Fact]
    public async Task ReturnsCompletionMatchesForVariables()
    {
        await using var session = new PowerShellSession("integration-completion-variables");
        await ReadRemainingAsync(await session.ExecuteAsync(new ExecutionRequest("$sampleVariable = 'alpha'")));

        var script = "$sam";
        var completions = await session.CompleteAsync(script, script.Length);

        Assert.Contains(completions, static item => CompletionContains(item, "$sampleVariable"));
    }

    [Fact]
    public async Task ReturnsCompletionMatchesForAliases()
    {
        await using var session = new PowerShellSession("integration-completion-aliases");

        var script = "gps";
        var completions = await session.CompleteAsync(script, script.Length);

        Assert.Contains(
            completions,
            static item => CompletionContains(item, "gps") || CompletionContains(item, "Get-Process"));
    }

    [Fact]
    public async Task ReturnsReplacementSpanForMidLineParameterCompletion()
    {
        await using var session = new PowerShellSession("integration-completion-midline");

        const string script = "Get-Process -Na | Select-Object";
        var caretIndex = "Get-Process -Na".Length;
        var completions = await session.CompleteAsync(script, caretIndex);

        var parameter = Assert.Single(completions, static item => CompletionContains(item, "-Name"));
        Assert.Equal("Get-Process ".Length, parameter.ReplacementIndex);
        Assert.Equal(3, parameter.ReplacementLength);
    }

    [Theory]
    [InlineData("psaprob", "psaprob", "psaprobe", CompletionKind.Command, "Get-PsaCompletionProbe")]
    [InlineData("psaprobe -Tem", "-Tem", "-Temperature", CompletionKind.ParameterName, "[string] Temperature")]
    [InlineData("psaprobe -Temperature Wa", "Wa", "Warm", CompletionKind.ParameterValue, "Warm")]
    [InlineData("psaprobe -Temperature ", "", "Warm", CompletionKind.ParameterValue, "Warm")]
    [InlineData("psaprobe ", "", "Cold", CompletionKind.ParameterValue, "Cold")]
    [InlineData("$completionRo", "$completionRo", "$completionRow", CompletionKind.Variable, "completionRow")]
    [InlineData("$completionRow.Uni", "Uni", "UniqueMember", CompletionKind.Property, "UniqueMember")]
    [InlineData("$completionBuilder.AppendL", "AppendL", "AppendLine(", CompletionKind.Method, "AppendLine()")]
    [InlineData("$completionBuilder.Cap", "Cap", "Capacity", CompletionKind.Property, "Capacity")]
    [InlineData("$completionTimer.El", "El", "Elapsed", CompletionKind.Property, "ElapsedEventHandler")]
    [InlineData("[string]::Em", "Em", "Empty", CompletionKind.Property, "static string Empty")]
    public async Task CompletionUsesLiveRunspaceAndReturnsNativeInsertionAndMetadata(
        string prefix,
        string replacedText,
        string expectedInsertion,
        CompletionKind expectedKind,
        string expectedDetails)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var session = new PowerShellSession("integration-live-completion");
        var setup = await session.ExecuteAsync(new ExecutionRequest("""
            function Get-PsaCompletionProbe { param([ValidateSet('Warm', 'Cold')][string]$Temperature) }
            Set-Alias psaprobe Get-PsaCompletionProbe
            $completionRow = [pscustomobject]@{ UniqueMember = 42 }
            $completionBuilder = [System.Text.StringBuilder]::new()
            $completionTimer = [System.Timers.Timer]::new()
            """), cancellationToken);
        Assert.Empty((await ReadRemainingAsync(setup)).OfType<ErrorReceivedEvent>());

        var completions = await session.CompleteAsync(prefix + " | Out-String", prefix.Length, cancellationToken);

        var item = Assert.Single(completions, item => item.CompletionText == expectedInsertion);
        Assert.Equal(prefix.Length - replacedText.Length, item.ReplacementIndex);
        Assert.Equal(replacedText.Length, item.ReplacementLength);
        Assert.Equal(expectedKind, item.Kind);
        Assert.Contains(expectedDetails, item.ToolTip);
    }

    [Fact]
    public async Task ModuleArgumentCompleterPreservesNativeOrderAndIsIsolatedToItsRunspace()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var imported = new PowerShellSession("integration-completion-module");
        await using var isolated = new PowerShellSession("integration-completion-isolated");
        var modulePath = TestPaths.GetFixturePath("CompletionBoundaryModule", "CompletionBoundaryModule.psm1")
            .Replace("'", "''", StringComparison.Ordinal);
        var import = await imported.ExecuteAsync(new ExecutionRequest($"Import-Module '{modulePath}' -ErrorAction Stop"), cancellationToken);
        Assert.Empty((await ReadRemainingAsync(import)).OfType<ErrorReceivedEvent>());
        var stub = await isolated.ExecuteAsync(new ExecutionRequest("function Get-PsaBoundaryTarget { param([string]$Target) }"), cancellationToken);
        Assert.Empty((await ReadRemainingAsync(stub)).OfType<ErrorReceivedEvent>());

        const string prefix = "Get-PsaBoundaryTarget -Target ";
        const string draft = prefix + " | Out-String";
        var completions = await imported.CompleteAsync(draft, prefix.Length, cancellationToken);
        Assert.Equal(["ZuluFixture", "AlphaFixture"], completions.Select(item => item.CompletionText));
        Assert.All(completions, item =>
        {
            Assert.Equal(CompletionKind.ParameterValue, item.Kind);
            Assert.Equal($"Fixture target: {item.CompletionText}", item.ToolTip);
            Assert.Equal(prefix.Length, item.ReplacementIndex);
            Assert.Equal(0, item.ReplacementLength);
        });

        var otherCompletions = await isolated.CompleteAsync(draft, prefix.Length, cancellationToken);
        Assert.DoesNotContain(otherCompletions, item => item.CompletionText is "ZuluFixture" or "AlphaFixture");
    }

    [Fact]
    public async Task CompletionPreservesProviderItemAndContainerKindsAndPaths()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var temp = Directory.CreateTempSubdirectory("psa-completion-");
        try
        {
            const string fileName = "Probe.txt";
            const string folderName = "Probe Directory";
            await File.WriteAllTextAsync(Path.Combine(temp.FullName, fileName), "", cancellationToken);
            temp.CreateSubdirectory(folderName);
            await using var session = new PowerShellSession("integration-provider-completion");
            var location = temp.FullName.Replace("'", "''", StringComparison.Ordinal);
            var setup = await session.ExecuteAsync(new ExecutionRequest($"Set-Location -LiteralPath '{location}'"), cancellationToken);
            Assert.Empty((await ReadRemainingAsync(setup)).OfType<ErrorReceivedEvent>());

            const string script = "Get-Item ./Probe";
            var completions = await session.CompleteAsync(script, script.Length, cancellationToken);
            var file = Assert.Single(completions, item => item.ListItemText == fileName);
            var folder = Assert.Single(completions, item => item.ListItemText == folderName);

            Assert.Equal(CompletionKind.ProviderItem, file.Kind);
            Assert.Equal(CompletionKind.ProviderContainer, folder.Kind);
            Assert.Contains(fileName, file.ToolTip);
            Assert.Contains(folderName, folder.ToolTip);
            Assert.Contains(folderName, folder.CompletionText);
            Assert.Equal("Get-Item ".Length, folder.ReplacementIndex);
            Assert.Equal("./Probe".Length, folder.ReplacementLength);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task StopsAtBarrierWithPartialResultsAndStartsTheNextCommandCleanly()
    {
        using var barrier = new PipelineTestBarrier();
        await using var session = new PowerShellSession("integration-stop");
        var cancellationToken = TestContext.Current.CancellationToken;
        var script = $$"""
            'before-stop'
            {{barrier.WaitScript}}
            'after-stop'
            """;

        var reader = await session.ExecuteAsync(new ExecutionRequest(script), cancellationToken);
        await barrier.WaitUntilReachedAsync(cancellationToken);
        var first = Assert.IsType<OutputReceivedEvent>(await ReadUntilAsync(
            reader, static item => item is OutputReceivedEvent or ExecutionCompletedEvent, TimeSpan.FromSeconds(5)));
        Assert.Equal("before-stop", first.Value);
        await session.StopAsync(cancellationToken);

        var remainingEvents = await ReadRemainingAsync(reader);
        var completed = Assert.Single(remainingEvents.OfType<ExecutionCompletedEvent>());
        Assert.True(completed.Summary.WasStopped);
        Assert.Same(first.Value, Assert.Single(completed.Summary.OutputObjects));
        Assert.Empty(completed.Summary.Errors);
        Assert.Empty(remainingEvents.OfType<OutputReceivedEvent>());

        var next = await ReadRemainingAsync(await session.ExecuteAsync(new ExecutionRequest("""
            if (Get-Command Publish-PSAResult -ErrorAction Ignore) { throw 'Capture command leaked' }
            if (Get-Variable -Scope Global | Where-Object Name -Like '__psaResults_*') { throw 'Capture variable leaked' }
            function Publish-PSAResult { 'user-command' }
            $nested = & { Publish-PSAResult }
            "next:$nested"
            """), cancellationToken));
        Assert.Equal("next:user-command", Assert.Single(next.OfType<OutputReceivedEvent>()).Value);
        var nextSummary = Assert.Single(next.OfType<ExecutionCompletedEvent>()).Summary;
        Assert.False(nextSummary.WasStopped);
        Assert.Equal("next:user-command", Assert.Single(nextSummary.OutputObjects));
        Assert.Empty(nextSummary.Errors);
    }

    [Fact]
    public async Task ExecutesSnippetCatalogScriptAgainstRealRunspace()
    {
        var snippetCatalog = new FileSnippetCatalog(Path.Combine(TestPaths.FindRepoRoot(), "snippets"));
        var snippet = Assert.Single(
            await snippetCatalog.GetSnippetsAsync(),
            static item => item.Name == "GetProcessGrid");

        await using var session = new PowerShellSession("integration-snippet");
        var reader = await session.ExecuteAsync(new ExecutionRequest(snippet.ScriptText, ExecutionKind.Selection, snippet.Name));
        var events = await ReadRemainingAsync(reader);

        var outputs = events.OfType<OutputReceivedEvent>().ToArray();

        Assert.NotEmpty(outputs);
        Assert.Contains(outputs, static output => output.Value is not null);
    }

    [Fact]
    public async Task PersistsVariablesAcrossCommandsInOwnedRunspace()
    {
        await using var session = new PowerShellSession("integration-persistent-state");

        await ReadRemainingAsync(await session.ExecuteAsync(new ExecutionRequest("$persistedGreeting = 'hello-state'")));
        var reader = await session.ExecuteAsync(new ExecutionRequest("$persistedGreeting"));
        var events = await ReadRemainingAsync(reader);

        Assert.Contains(events.OfType<OutputReceivedEvent>(), static output => string.Equals(output.Text, "hello-state", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DefaultPromptUsesBootstrappedAnalyzerPrompt()
    {
        await using var session = new PowerShellSession("integration-prompt-default");

        var actual = await session.GetPromptTextAsync();
        Assert.Equal("PSA26>", actual);
    }

    [Fact]
    public async Task PromptMatchesPwshAfterCustomPromptOverride()
    {
        await using var session = new PowerShellSession("integration-prompt-custom");
        const string promptScript = "function prompt { 'CUSTOM-PS> ' }";

        await ReadRemainingAsync(await session.ExecuteAsync(new ExecutionRequest(promptScript)));

        var actual = await session.GetPromptTextAsync();
        var expected = await RunPwshAndCapturePromptAsync(promptScript);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task ClearHostEmitsConsoleClearedEvent()
    {
        await using var session = new PowerShellSession("integration-clear-host");

        var reader = await session.ExecuteAsync(new ExecutionRequest("""
            'before-clear'
            cls
            'after-clear'
            """));
        var events = await ReadRemainingAsync(reader);

        Assert.Contains(events, static item => item is ConsoleClearedEvent);
        Assert.Contains(events.OfType<OutputReceivedEvent>(), static output => string.Equals(output.Text, "after-clear", StringComparison.Ordinal));
    }

    [Fact]
    public async Task StreamsMixedRealWorldResultShapes()
    {
        await using var session = new PowerShellSession("integration-mixed-results");

        var script = """
            [pscustomobject]@{ Name = 'alpha'; Count = 3; Created = [datetime]::UtcNow }
            [xml]'<root><item>42</item></root>'
            Get-Command Get-Process | Select-Object -First 1 Name, CommandType, Source
            """;

        var reader = await session.ExecuteAsync(new ExecutionRequest(script));
        var events = await ReadRemainingAsync(reader);
        var outputs = events.OfType<OutputReceivedEvent>().ToArray();

        Assert.Contains(outputs, static output => output.Value is System.Xml.XmlDocument);
        Assert.Contains(outputs, static output => output.Text.Contains("alpha", StringComparison.Ordinal));
        Assert.Contains(outputs, static output => output.Text.Contains("Get-Process", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task EmitsFormatterRenderedConsoleTextAlongsideBoundObjects()
    {
        await using var session = new PowerShellSession("integration-formatting");

        var script = "Get-Process | Select-Object -First 2 Name, Id";
        var reader = await session.ExecuteAsync(new ExecutionRequest(script));
        var events = await ReadRemainingAsync(reader);

        var rawObjects = events.OfType<OutputReceivedEvent>().Where(static item => item.Value is not null).ToArray();
        var consoleLines = events.OfType<ConsoleTextReceivedEvent>().Select(static item => item.Text).ToArray();

        Assert.NotEmpty(rawObjects);
        Assert.Contains(consoleLines, static line => line.Contains("Name", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ConsoleFormattingMatchesPwshForProcessTable()
    {
        await using var session = new PowerShellSession("parity-process-table");
        const string script = """
            [pscustomobject]@{ PSTypeName = 'Selected.System.Diagnostics.Process'; Name = 'editor'; Id = 1102 }
            [pscustomobject]@{ PSTypeName = 'Selected.System.Diagnostics.Process'; Name = 'background-worker'; Id = 24004 }
            [pscustomobject]@{ PSTypeName = 'Selected.System.Diagnostics.Process'; Name = ''; Id = 0 }
            """;

        var actual = await CaptureDisplayTextAsync(session, new ExecutionRequest(script));
        var expected = await RunPwshAndCaptureFormattedOutputAsync(script);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task ConsoleFormattingMatchesPwshForMixedObjectScript()
    {
        await using var session = new PowerShellSession("parity-mixed-script");

        var script = """
            'alpha'
            [pscustomobject]@{ Name = 'beta'; Count = 3; When = [datetime]'2026-03-14' }
            Get-Command Get-Process | Select-Object -First 1 Name, CommandType
            """;

        var actual = await CaptureDisplayTextAsync(session, new ExecutionRequest(script));
        var expected = await RunPwshAndCaptureFormattedOutputAsync(script);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task ConsoleFormattingMatchesPwshForModuleOutput()
    {
        await using var session = new PowerShellSession("parity-module-output");
        var modulePath = TestPaths.GetFixturePath("SampleModule", "SampleModule.psm1");
        var escapedModulePath = modulePath.Replace("'", "''", StringComparison.Ordinal);

        var script = $"""
            Import-Module '{escapedModulePath}' -Force
            Get-SampleModuleResult -Name 'Codex'
            """;

        var actual = await CaptureDisplayTextAsync(session, new ExecutionRequest(script, ExecutionKind.Module));
        var expected = await RunPwshAndCaptureFormattedOutputAsync(script);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task ConsoleFormattingMatchesPwshForInterleavedWarningsAndOutput()
    {
        await using var session = new PowerShellSession("parity-interleaved-streams");

        var script = """
            Write-Warning 'before-table'
            Get-Process | Select-Object -First 1 Name, Id
            Write-Warning 'after-table'
            'done'
            """;

        var actual = await CaptureDisplayTextAsync(session, new ExecutionRequest(script));
        var expected = await RunPwshAndCaptureFormattedOutputAsync(script);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task ConsoleFormattingMatchesPwshForFixturePs1File()
    {
        await using var session = new PowerShellSession("parity-fixture-file");
        var scriptPath = TestPaths.GetFixturePath("full-script.ps1");
        var escapedPath = scriptPath.Replace("'", "''", StringComparison.Ordinal);
        var request = new ExecutionRequest($"& '{escapedPath}'", ExecutionKind.File, scriptPath, scriptPath);

        var actual = await CaptureDisplayTextAsync(session, request);
        var expected = await RunPwshAndCaptureFormattedOutputAsync($"& '{escapedPath}'");

        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task ConsoleFormattingMatchesPwshForExplicitFormatList()
    {
        await using var session = new PowerShellSession("parity-format-list");

        var script = """
            [pscustomobject]@{
                Name = 'alpha'
                Count = 3
                Enabled = $true
            } | Format-List
            """;

        var actual = await CaptureDisplayTextAsync(session, new ExecutionRequest(script));
        var expected = await RunPwshAndCaptureFormattedOutputAsync(script);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task ConsoleFormattingMatchesPwshForOrderedHashtableProjection()
    {
        await using var session = new PowerShellSession("parity-ordered-hashtable");

        var script = """
            [pscustomobject][ordered]@{
                Name = 'alpha'
                Count = 3
                State = 'Ready'
            }
            """;

        var actual = await CaptureDisplayTextAsync(session, new ExecutionRequest(script));
        var expected = await RunPwshAndCaptureFormattedOutputAsync(script);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task StopsAtBreakpointAndContinuesExecution()
    {
        await using var session = new PowerShellSession("integration-debugger");
        var scriptPath = TestPaths.GetFixturePath("debug-script.ps1");

        var breakpoint = await session.ToggleLineBreakpointAsync(scriptPath, line: 6);
        Assert.NotNull(breakpoint);

        var escapedPath = scriptPath.Replace("'", "''", StringComparison.Ordinal);
        var reader = await session.ExecuteAsync(new ExecutionRequest($"& '{escapedPath}'", ExecutionKind.File, scriptPath, scriptPath));

        var stoppedEvent = await ReadUntilAsync(
            reader,
            static item => item is DebuggerStoppedEvent,
            TimeSpan.FromSeconds(5));

        var debuggerStop = Assert.IsType<DebuggerStoppedEvent>(stoppedEvent);
        Assert.Equal(6, debuggerStop.StopInfo.Line);
        Assert.Contains(debuggerStop.StopInfo.Breakpoints, static info => info.Line == 6);
        Assert.NotEmpty(debuggerStop.StopInfo.CallStack);

        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue);

        var remainingEvents = await ReadRemainingAsync(reader);
        if (stoppedEvent is not null)
        {
            remainingEvents = [stoppedEvent, .. remainingEvents];
        }

        var outputs = remainingEvents.OfType<OutputReceivedEvent>().Select(static item => item.Text).ToArray();

        Assert.Contains("pre-break", outputs);
        Assert.Contains("hello-Debugger", outputs);
        Assert.Contains("post-break", outputs);
        Assert.Single(remainingEvents.OfType<ExecutionCompletedEvent>());
    }

    [Fact]
    public async Task MutatesLineBreakpointsWhilePausedAndHonorsTheirEnabledState()
    {
        await using var session = new PowerShellSession("integration-breakpoint-management");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        var scriptPath = TestPaths.GetFixturePath("debug-script.ps1");
        var first = await session.ToggleLineBreakpointAsync(scriptPath, 6, cancellationToken: ct);
        var next = await session.ToggleLineBreakpointAsync(scriptPath, 7, cancellationToken: ct);
        Assert.NotNull(first);
        Assert.NotNull(next);
        Assert.Equal(2, session.GetBreakpointSnapshot().Count);
        var escapedPath = scriptPath.Replace("'", "''", StringComparison.Ordinal);
        var request = new ExecutionRequest($"& '{escapedPath}'", ExecutionKind.File, scriptPath, scriptPath);

        var reader = await session.ExecuteAsync(request, ct);
        Assert.Equal(6, (await ReadStopAsync(reader)).StopInfo.Line);
        Assert.True(await session.SetBreakpointEnabledAsync(next.Id, false, ct));
        Assert.True(await session.RemoveBreakpointAsync(first.Id, ct));
        var last = await session.ToggleLineBreakpointAsync(scriptPath, 8, cancellationToken: ct);
        Assert.NotNull(last);
        Assert.Contains(next with { Enabled = false }, session.GetBreakpointSnapshot());
        Assert.DoesNotContain(session.GetBreakpointSnapshot(), breakpoint => breakpoint.Id == first.Id);
        var changed = Assert.IsType<BreakpointChangedEvent>(await ReadUntilAsync(
            reader, item => item is BreakpointChangedEvent { Breakpoint: { Enabled: false } breakpoint } &&
                breakpoint.Id == next.Id, TimeSpan.FromSeconds(5)));
        Assert.False(changed.IsRemoved);

        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        Assert.Equal(8, (await ReadStopAsync(reader)).StopInfo.Line);
        Assert.True(await session.RemoveBreakpointAsync(last.Id, ct));
        Assert.True(await session.SetBreakpointEnabledAsync(next.Id, true, ct));
        Assert.Equal(next, Assert.Single(session.GetBreakpointSnapshot()));
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        Assert.IsType<ExecutionCompletedEvent>(await ReadUntilAsync(
            reader, static item => item is ExecutionCompletedEvent, TimeSpan.FromSeconds(5)));

        reader = await session.ExecuteAsync(request, ct);
        Assert.Equal(7, (await ReadStopAsync(reader)).StopInfo.Line);
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        Assert.IsType<ExecutionCompletedEvent>(await ReadUntilAsync(
            reader, static item => item is ExecutionCompletedEvent, TimeSpan.FromSeconds(5)));
        Assert.True(await session.RemoveBreakpointAsync(next.Id, ct));
        Assert.False(await session.RemoveBreakpointAsync(next.Id, ct));
        Assert.Empty(session.GetBreakpointSnapshot());

        static async Task<DebuggerStoppedEvent> ReadStopAsync(ChannelReader<SessionEvent> events) =>
            Assert.IsType<DebuggerStoppedEvent>(await ReadUntilAsync(
                events, static item => item is DebuggerStoppedEvent, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task DisposingSessionStopsPipelineAtBreakpoint()
    {
        await using var session = new PowerShellSession("integration-dispose-debugger");
        var scriptPath = TestPaths.GetFixturePath("debug-script.ps1");
        var escapedPath = scriptPath.Replace("'", "''", StringComparison.Ordinal);
        var cancellationToken = TestContext.Current.CancellationToken;

        Assert.NotNull(await session.ToggleLineBreakpointAsync(scriptPath, line: 6, cancellationToken: cancellationToken));
        var reader = await session.ExecuteAsync(
            new ExecutionRequest($"& '{escapedPath}'", ExecutionKind.File, scriptPath, scriptPath), cancellationToken);
        Assert.IsType<DebuggerStoppedEvent>(await ReadUntilAsync(
            reader, static item => item is DebuggerStoppedEvent, TimeSpan.FromSeconds(5)));

        await session.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        var events = await ReadRemainingAsync(reader);
        Assert.Single(events.OfType<ExecutionCompletedEvent>());
        Assert.DoesNotContain(events.OfType<OutputReceivedEvent>(), static item => item.Text == "post-break");
    }

    [Fact]
    public async Task ExecutesDebuggerCommandInStoppedFrame()
    {
        await using var session = new PowerShellSession("integration-debugger-command");
        var scriptPath = TestPaths.GetFixturePath("debug-script.ps1");

        var breakpoint = await session.ToggleLineBreakpointAsync(scriptPath, line: 6);
        Assert.NotNull(breakpoint);

        var escapedPath = scriptPath.Replace("'", "''", StringComparison.Ordinal);
        var reader = await session.ExecuteAsync(new ExecutionRequest($"& '{escapedPath}'", ExecutionKind.File, scriptPath, scriptPath));

        var stoppedEvent = await ReadUntilAsync(
            reader,
            static item => item is DebuggerStoppedEvent,
            TimeSpan.FromSeconds(5));

        Assert.IsType<DebuggerStoppedEvent>(stoppedEvent);

        var summary = await session.ExecuteDebuggerCommandAsync("Write-Output ($greeting)");

        Assert.Contains(summary.OutputObjects, static item => string.Equals(item?.ToString(), "hello-Debugger", StringComparison.Ordinal));
        Assert.NotNull(summary.DebugStopInfo);

        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue);
        await ReadRemainingAsync(reader);
    }

    [Fact]
    public async Task ExecutesWatchExpressionAgainstLiveRunspaceWithoutDebugger()
    {
        await using var session = new PowerShellSession("integration-live-watch");

        var reader = await session.ExecuteAsync(new ExecutionRequest(
            "$script:watchValue = 'watch-alpha'",
            ExecutionKind.Script,
            "set-watch-value"));
        await ReadRemainingAsync(reader);

        var summary = await session.ExecuteWatchExpressionAsync("$script:watchValue");

        Assert.Contains(summary.OutputObjects, static item => string.Equals(item?.ToString(), "watch-alpha", StringComparison.Ordinal));
        Assert.Empty(summary.Errors);
        Assert.False(summary.WasStopped);
        Assert.Null(summary.DebugStopInfo);
    }

    [Theory]
    [InlineData("function global:Write-Output { Invoke-WatchOutputShadow }", "Write-Output", "Function")]
    [InlineData("Set-Alias -Scope Global -Name Write-Output -Value Invoke-WatchOutputShadow", "Write-Output", "Alias")]
    [InlineData("function global:Microsoft.PowerShell.Utility\\Write-Output { Invoke-WatchOutputShadow }",
        "Microsoft.PowerShell.Utility\\Write-Output", "Function")]
    public async Task LiveWatchDoesNotResolveAnOutputHelperFromTheRunspace(string install, string commandName, string commandType)
    {
        await using var session = new PowerShellSession("integration-live-watch-shadow");
        var ct = TestContext.Current.CancellationToken;
        var setup = await session.ExecuteAsync(new ExecutionRequest($$"""
            $script:watchValue = 42
            $global:watchOutputShadowCalls = 0
            function global:Invoke-WatchOutputShadow { $global:watchOutputShadowCalls++; 'shadowed' }
            {{install}}
            (Get-Command '{{commandName}}').CommandType.ToString()
            """), ct);
        var setupResult = Assert.Single((await ReadRemainingAsync(setup)).OfType<ExecutionCompletedEvent>()).Summary;
        Assert.Empty(setupResult.Errors);
        Assert.Equal(commandType, Assert.Single(setupResult.OutputObjects));

        var value = await session.ExecuteWatchExpressionAsync("$script:watchValue", ct);
        Assert.Empty(value.Errors);
        Assert.Equal(42, Assert.IsType<int>(Assert.Single(value.OutputObjects)));
        var calls = await session.ExecuteWatchExpressionAsync("$global:watchOutputShadowCalls", ct);
        Assert.Empty(calls.Errors);
        Assert.Equal(0, Assert.IsType<int>(Assert.Single(calls.OutputObjects)));

        // Only the Watch wrapper must avoid command lookup, not the expression the user supplied.
        var deliberate = await session.ExecuteWatchExpressionAsync(commandName, ct);
        Assert.Empty(deliberate.Errors);
        Assert.Equal("shadowed", Assert.Single(deliberate.OutputObjects));
    }

    [Fact]
    public async Task LiveWatchPreservesArrayAndNullOutputShape()
    {
        await using var session = new PowerShellSession("integration-live-watch-shape");
        var ct = TestContext.Current.CancellationToken;

        Assert.Null(Assert.Single(await Read("$null")));
        Assert.Null(Assert.Single(await Read("& {}")));
        Assert.Empty(await Read("@()"));
        Assert.Equal(new object?[] { 1, null, 3 }, await Read("1, $null, 3"));
        Assert.Equal(new object[] { 1, 2 }, Assert.IsType<object[]>(Assert.Single(await Read(",@(1, 2)"))));
        Assert.Equal(new object[] { 1, 2 }, await Read("Write-Output -NoEnumerate @(1, 2)"));

        async Task<IReadOnlyList<object?>> Read(string expression)
        {
            var result = await session.ExecuteWatchExpressionAsync(expression, ct);
            Assert.Empty(result.Errors);
            return result.OutputObjects;
        }
    }

    [Fact]
    public async Task LiveWatchPreservesLocalScopeAndExpressionErrors()
    {
        await using var session = new PowerShellSession("integration-live-watch-scope");
        var ct = TestContext.Current.CancellationToken;
        var setup = await session.ExecuteAsync(new ExecutionRequest("$script:watchValue = 42; $global:watchMutations = 0"), ct);
        Assert.Empty(Assert.Single((await ReadRemainingAsync(setup)).OfType<ExecutionCompletedEvent>()).Summary.Errors);

        var result = await session.ExecuteWatchExpressionAsync("""
            $(
                $local:watchScratch = 5
                $global:watchMutations++
                Write-Error 'live watch nonterminating error' -ErrorAction Continue
                $script:watchValue + $local:watchScratch
            )
            """, ct);
        Assert.Equal(47, Assert.IsType<int>(Assert.Single(result.OutputObjects)));
        Assert.Contains("live watch nonterminating error", Assert.Single(result.Errors), StringComparison.Ordinal);

        var scope = await session.ExecuteWatchExpressionAsync("$local:watchScratch, $global:watchMutations", ct);
        Assert.Empty(scope.Errors);
        Assert.Equal(new object?[] { null, 1 }, scope.OutputObjects);

        var terminating = await session.ExecuteWatchExpressionAsync("""
            $(Write-Error 'before terminating' -ErrorAction Continue; throw 'live watch terminating error')
            """, ct);
        Assert.False(terminating.WasStopped);
        Assert.Empty(terminating.OutputObjects);
        Assert.Collection(terminating.Errors,
            error => Assert.Contains("before terminating", error, StringComparison.Ordinal),
            error => Assert.Contains("live watch terminating error", error, StringComparison.Ordinal));
        var next = await session.ExecuteWatchExpressionAsync("$script:watchValue", ct);
        Assert.Empty(next.Errors);
        Assert.Equal(42, Assert.IsType<int>(Assert.Single(next.OutputObjects)));
    }

    [Fact]
    public async Task PausedWatchAutomaticPolicySkipsCommandsAndExplicitEvaluationCanMutate()
    {
        await using var session = new PowerShellSession("integration-paused-watch-policy");
        var cancellationToken = TestContext.Current.CancellationToken;
        var scriptPath = TestPaths.GetFixturePath("nested-debug-script.ps1");
        var escapedPath = scriptPath.Replace("'", "''", StringComparison.Ordinal);
        Assert.NotNull(await session.ToggleLineBreakpointAsync(scriptPath, 8, cancellationToken: cancellationToken));
        var reader = await session.ExecuteAsync(new ExecutionRequest(
            $"$global:psaWatchMutation = 0; & '{escapedPath}'", ExecutionKind.File, scriptPath, scriptPath), cancellationToken);
        var stopped = Assert.IsType<DebuggerStoppedEvent>(await ReadUntilAsync(
            reader, static item => item is DebuggerStoppedEvent, TimeSpan.FromSeconds(5)));

        Task<DebuggerWatchResult> Inspect(string expression, int frameIndex = 0) =>
            session.EvaluatePausedWatchAsync(expression, frameIndex, DebuggerWatchEvaluationMode.Automatic, cancellationToken);

        var outerFrame = stopped.StopInfo.CallStack.First(frame => frame.Locals.Any(local => local.Name == "outerValue"));
        // The compiled caller frame does not expose this dynamically stored local.
        Assert.True((await Inspect("($outerValue.Length)", outerFrame.Index)).RequiresExplicitEvaluation);
        var outer = await session.EvaluatePausedWatchAsync("($outerValue.Length)", outerFrame.Index,
            DebuggerWatchEvaluationMode.Explicit, cancellationToken);
        Assert.Equal("outer-value".Length, Assert.Single(outer.OutputObjects));
        Assert.Equal("inner-value", Assert.Single((await Inspect("$innerValue")).OutputObjects));
        Assert.Equal("inner-value".Length, Assert.Single((await Inspect("($innerValue.Length)")).OutputObjects));
        Assert.Equal(42, Assert.Single((await Inspect("42 # literal")).OutputObjects));

        const string mutation = "Set-Variable psaWatchMutation 7 -Scope Global";
        foreach (var expression in new[]
        {
            mutation,
            $"({mutation})",
            $"\"$({mutation})\"",
            $"$(& {{ {mutation} }})",
            "($global:psaWatchMutation = 7)",
            "$global:psaWatchMutation++",
            "$innerValue.ToUpperInvariant()",
            "$innerValue | Out-Null",
            "$innerValue > $null",
            "$innerValue; 1",
            "trap { Set-Variable psaWatchMutation 7 -Scope Global }; $innerValue",
            "using module 'Microsoft.PowerShell.Utility'; $innerValue",
            "$env:PATH",
            "($innerValue"
        })
        {
            var skipped = await Inspect(expression);
            Assert.True(skipped.RequiresExplicitEvaluation, expression);
            Assert.Empty(skipped.OutputObjects);
            Assert.Empty(skipped.Errors);
        }

        Assert.Equal(0, Assert.Single((await Inspect("$global:psaWatchMutation")).OutputObjects));
        var explicitResult = await session.EvaluatePausedWatchAsync(
            mutation, 0, DebuggerWatchEvaluationMode.Explicit, cancellationToken);
        Assert.Empty(explicitResult.Errors);
        Assert.False(explicitResult.RequiresExplicitEvaluation);
        Assert.Equal(7, Assert.Single((await Inspect("$global:psaWatchMutation")).OutputObjects));

        var installHook = await session.EvaluatePausedWatchAsync("""
            $(
                $PSDefaultParameterValues['Get-Variable:Include'] = { $global:psaWatchMutation++; '*' }
                'installed'
            )
            """, 0, DebuggerWatchEvaluationMode.Explicit, cancellationToken);
        Assert.Equal("installed", Assert.Single(installHook.OutputObjects));
        Assert.Equal("inner-value", Assert.Single((await Inspect("$innerValue")).OutputObjects));
        Assert.Equal(7, Assert.Single((await Inspect("$global:psaWatchMutation")).OutputObjects));
        Assert.False(reader.TryPeek(out _));

        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, cancellationToken);
        await ReadRemainingAsync(reader);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Inspect("$innerValue"));
    }

    [Fact]
    public async Task AutomaticWatchDoesNotTreatDotSourcedFramesAsNumberedScopes()
    {
        await using var session = new PowerShellSession("integration-dot-sourced-watch");
        var ct = TestContext.Current.CancellationToken;
        var reader = await session.ExecuteAsync(new ExecutionRequest("""
            $global:watchScope = 'global'
            $null = Set-PSBreakpoint -Command Write-Output
            function Invoke-WatchOuter {
                $watchScope = 'outer'
                Invoke-WatchMiddle
            }
            function Invoke-WatchMiddle {
                $watchScope = 'middle'
                . { Write-Output $watchScope }
            }
            Invoke-WatchOuter
            """), ct);
        var reached = Assert.IsType<DebuggerStoppedEvent>(await ReadUntilAsync(
            reader, static item => item is DebuggerStoppedEvent, TimeSpan.FromSeconds(5)));
        var caller = Assert.Single(reached.StopInfo.CallStack, frame => frame.FunctionName == "Invoke-WatchMiddle");

        var result = await session.EvaluatePausedWatchAsync("$watchScope", caller.Index, DebuggerWatchEvaluationMode.Automatic, ct);
        Assert.Empty(result.Errors);
        if (result.RequiresExplicitEvaluation)
        {
            Assert.Empty(result.OutputObjects);
        }
        else
        {
            Assert.Equal("middle", Assert.Single(result.OutputObjects));
        }

        var global = await session.EvaluatePausedWatchAsync("$global:watchScope", caller.Index, DebuggerWatchEvaluationMode.Automatic, ct);
        Assert.Equal("global", Assert.Single(global.OutputObjects));
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        await ReadRemainingAsync(reader);
    }

    [Fact]
    public async Task WorkbenchWatchAndDebugConsoleCannotReserveTheSameNativeStop()
    {
        await using var session = new PowerShellSession("interruptible-workbench-watch");
        var token = TestContext.Current.CancellationToken;
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        session.NativeRunspace.SessionStateProxy.SetVariable("WatchGateStarted", started);
        session.NativeRunspace.SessionStateProxy.SetVariable("WatchGateRelease", release);
        var path = TestPaths.GetFixturePath("debug-script.ps1");
        var escaped = path.Replace("'", "''", StringComparison.Ordinal);
        Assert.NotNull(await session.ToggleLineBreakpointAsync(path, 6, cancellationToken: token));
        var reader = await session.ExecuteAsync(new ExecutionRequest($"& '{escaped}'", ExecutionKind.File, path, path), token);
        var stop = Assert.IsType<DebuggerStoppedEvent>(await ReadUntilAsync(reader,
            static item => item is DebuggerStoppedEvent, TimeSpan.FromSeconds(5))).StopInfo;
        const string gate = "$global:WatchGateStarted.Set(); [void]$global:WatchGateRelease.Wait(8000); 24";
        var console = session.ExecuteDebuggerCommandAsync(gate, cancellationToken: token);
        try
        {
            Assert.True(await Task.Run(() => started.Wait(TimeSpan.FromSeconds(5), token), token));
            Assert.Null(await session.TryEvaluateInterruptibleWatchAsync(stop.StopId, "42", stop.ActiveFrameIndex, Guid.NewGuid(), token));
        }
        finally
        {
            release.Set();
        }
        Assert.Empty((await console).Errors);

        started.Reset();
        release.Reset();
        var evaluationId = Guid.NewGuid();
        var watch = session.TryEvaluateInterruptibleWatchAsync(stop.StopId, "$(" + gate + ")", stop.ActiveFrameIndex, evaluationId, token);
        try
        {
            Assert.True(await Task.Run(() => started.Wait(TimeSpan.FromSeconds(5), token), token));
            Assert.False(await session.TryExecuteDebuggerCommandAsync(new DebuggerConsoleRequest(Guid.NewGuid(), stop.StopId,
                stop.ActiveFrameIndex, "continue"), token));
            Assert.True(await session.TryInterruptPausedWatchAsync(stop.StopId, evaluationId));
            Assert.False(watch.IsCompleted);
            Assert.False(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, stop.StopId, token));
        }
        finally
        {
            release.Set();
        }
        Assert.True((await watch)?.WasCanceled);
        Assert.False(await session.TryInterruptPausedWatchAsync(stop.StopId, evaluationId));
        var next = await session.TryEvaluateInterruptibleWatchAsync(stop.StopId, "11 * 2", stop.ActiveFrameIndex, Guid.NewGuid(), token);
        Assert.Equal(22, Assert.Single(next!.OutputObjects));
        Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, stop.StopId, token));
        await ReadRemainingAsync(reader);
    }

    [Fact]
    public async Task PausedWatchStreamsStayPrivateAndDebuggerConsoleStillPublishes()
    {
        await using var session = new PowerShellSession("integration-paused-watch-isolation");
        var cancellationToken = TestContext.Current.CancellationToken;
        var scriptPath = TestPaths.GetFixturePath("debug-script.ps1");
        var escapedPath = scriptPath.Replace("'", "''", StringComparison.Ordinal);
        Assert.NotNull(await session.ToggleLineBreakpointAsync(scriptPath, 6, cancellationToken: cancellationToken));
        var reader = await session.ExecuteAsync(new ExecutionRequest($$"""
            $global:psaWatchObject = [pscustomobject]@{}
            $global:psaWatchObject | Add-Member ScriptProperty Observed { $Host.UI.WriteLine('getter-host'); 24 }
            $Host.UI.Write('script-prefix:')
            & '{{escapedPath}}'
            """, ExecutionKind.File, scriptPath, scriptPath), cancellationToken);
        Assert.IsType<DebuggerStoppedEvent>(await ReadUntilAsync(
            reader, static item => item is DebuggerStoppedEvent, TimeSpan.FromSeconds(5)));

        var getter = await session.EvaluatePausedWatchAsync("$global:psaWatchObject.Observed", 0,
            DebuggerWatchEvaluationMode.Automatic, cancellationToken);
        Assert.True(getter.RequiresExplicitEvaluation);
        Assert.Empty(getter.OutputObjects);
        getter = await session.EvaluatePausedWatchAsync("$global:psaWatchObject.Observed", 0,
            DebuggerWatchEvaluationMode.Explicit, cancellationToken);
        Assert.Empty(getter.Errors);
        Assert.Equal(24, Assert.Single(getter.OutputObjects));

        var watch = await session.EvaluatePausedWatchAsync("""
            $(
                $Host.UI.WriteLine('watch-direct-host')
                $cell = [System.Management.Automation.Host.BufferCell]::new(' ', 'Gray', 'Black', 'Complete')
                $Host.UI.RawUI.SetBufferContents([System.Management.Automation.Host.Rectangle]::new(-1, -1, -1, -1), $cell)
                $Host.UI.Write('watch-partial-host')
                Write-Host 'watch-host'
                Write-Warning 'watch-warning'
                Write-Verbose 'watch-verbose' -Verbose
                Write-Debug 'watch-debug' -Debug
                Write-Information 'watch-info' -InformationAction Continue
                Write-Progress -Activity 'watch-progress' -Status 'working'
                Write-Error 'watch-error' -ErrorAction Continue
                'watch-value'
            )
            """, 0, DebuggerWatchEvaluationMode.Explicit, cancellationToken);

        Assert.Equal("watch-value", Assert.Single(watch.OutputObjects));
        Assert.Contains(Assert.Single(watch.Errors), "watch-error", StringComparison.Ordinal);
        var failure = await session.EvaluatePausedWatchAsync("$(throw 'watch-terminating-error')", 0,
            DebuggerWatchEvaluationMode.Explicit, cancellationToken);
        Assert.Empty(failure.OutputObjects);
        Assert.Contains(Assert.Single(failure.Errors), "watch-terminating-error", StringComparison.Ordinal);
        Assert.False(reader.TryPeek(out _));

        await session.ExecuteDebuggerCommandAsync("'debug-console-value'; $Host.UI.WriteLine('debug-console-host')",
            cancellationToken: cancellationToken);
        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, cancellationToken);
        var events = await ReadRemainingAsync(reader);
        Assert.Single(events, static item => item is OutputReceivedEvent { Text: "debug-console-value" });
        Assert.Contains(events, static item => item is ConsoleTextReceivedEvent { Text: "script-prefix:debug-console-host" });
        Assert.Single(events.OfType<DebuggerCommandCompletedEvent>());
        Assert.DoesNotContain(events, static item => item is ConsoleClearedEvent);
        string[] privateText = ["getter-host", "watch-direct-host", "watch-partial-host", "watch-host",
            "watch-warning", "watch-verbose", "watch-debug", "watch-info", "watch-progress", "watch-error",
            "watch-value", "watch-terminating-error"];
        Assert.DoesNotContain(events, item => item is not ExecutionCompletedEvent &&
            privateText.Any(text => item.ToString()!.Contains(text, StringComparison.Ordinal)));
        Assert.Equal(["pre-break", "hello-Debugger", "post-break"],
            Assert.Single(events.OfType<ExecutionCompletedEvent>()).Summary.OutputObjects.Select(item =>
                Assert.IsType<string>(item is PSObject wrapper ? wrapper.BaseObject : item)));
    }

    [Fact]
    public async Task EvaluatesDebuggerCommandAgainstSelectedOuterFrame()
    {
        await using var session = new PowerShellSession("integration-debugger-frame");
        var scriptPath = TestPaths.GetFixturePath("nested-debug-script.ps1");

        var breakpoint = await session.ToggleLineBreakpointAsync(scriptPath, line: 8);
        Assert.NotNull(breakpoint);

        var escapedPath = scriptPath.Replace("'", "''", StringComparison.Ordinal);
        var reader = await session.ExecuteAsync(new ExecutionRequest($"& '{escapedPath}'", ExecutionKind.File, scriptPath, scriptPath));

        var stoppedEvent = await ReadUntilAsync(
            reader,
            static item => item is DebuggerStoppedEvent,
            TimeSpan.FromSeconds(5));

        var debuggerStop = Assert.IsType<DebuggerStoppedEvent>(stoppedEvent);
        Assert.True(debuggerStop.StopInfo.CallStack.Count >= 2);
        Assert.Contains(debuggerStop.StopInfo.Locals, static local => local.Name == "innerValue");
        var outerFrame = debuggerStop.StopInfo.CallStack.First(frame => frame.Locals.Any(local => local.Name == "outerValue"));

        var outerFrameSummary = await session.ExecuteDebuggerCommandAsync("Write-Output ($outerValue)", frameIndex: outerFrame.Index);

        Assert.Contains(outerFrameSummary.OutputObjects, static item => string.Equals(item?.ToString(), "outer-value", StringComparison.Ordinal));
        Assert.NotNull(outerFrameSummary.DebugStopInfo);
        Assert.True(outerFrameSummary.DebugStopInfo.CallStack.Count >= 2);

        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue);
        await ReadRemainingAsync(reader);
    }

    [Fact]
    public async Task StepIntoAndStepOutMoveDebuggerAcrossFrames()
    {
        await using var session = new PowerShellSession("integration-debugger-step-into-out");
        var scriptPath = TestPaths.GetFixturePath("step-debug-script.ps1");

        var breakpoint = await session.ToggleLineBreakpointAsync(scriptPath, line: 7);
        Assert.NotNull(breakpoint);

        var escapedPath = scriptPath.Replace("'", "''", StringComparison.Ordinal);
        var reader = await session.ExecuteAsync(new ExecutionRequest($"& '{escapedPath}'", ExecutionKind.File, scriptPath, scriptPath));

        var initialStop = Assert.IsType<DebuggerStoppedEvent>(await ReadUntilAsync(
            reader,
            static item => item is DebuggerStoppedEvent,
            TimeSpan.FromSeconds(5)));
        Assert.Equal(7, initialStop.StopInfo.Line);

        await session.ResumeDebuggerAsync(DebugResumeActionKind.StepInto);
        var stepIntoStop = Assert.IsType<DebuggerStoppedEvent>(await ReadUntilAsync(
            reader,
            static item => item is DebuggerStoppedEvent,
            TimeSpan.FromSeconds(5)));

        Assert.InRange(stepIntoStop.StopInfo.Line, 1, 3);
        Assert.Contains(stepIntoStop.StopInfo.CallStack, static frame => frame.FunctionName.Contains("Invoke-Inner", StringComparison.Ordinal));

        await session.ResumeDebuggerAsync(DebugResumeActionKind.StepOut);
        var stepOutStop = Assert.IsType<DebuggerStoppedEvent>(await ReadUntilAsync(
            reader,
            static item => item is DebuggerStoppedEvent,
            TimeSpan.FromSeconds(5)));

        Assert.Equal(8, stepOutStop.StopInfo.Line);

        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue);
        await ReadRemainingAsync(reader);
    }

    [Fact]
    public async Task StepOverMovesDebuggerToNextCallerLine()
    {
        await using var session = new PowerShellSession("integration-debugger-step-over");
        var scriptPath = TestPaths.GetFixturePath("step-debug-script.ps1");

        var breakpoint = await session.ToggleLineBreakpointAsync(scriptPath, line: 7);
        Assert.NotNull(breakpoint);

        var escapedPath = scriptPath.Replace("'", "''", StringComparison.Ordinal);
        var reader = await session.ExecuteAsync(new ExecutionRequest($"& '{escapedPath}'", ExecutionKind.File, scriptPath, scriptPath));

        var initialStop = Assert.IsType<DebuggerStoppedEvent>(await ReadUntilAsync(
            reader,
            static item => item is DebuggerStoppedEvent,
            TimeSpan.FromSeconds(5)));
        Assert.Equal(7, initialStop.StopInfo.Line);

        await session.ResumeDebuggerAsync(DebugResumeActionKind.StepOver);
        var stepOverStop = Assert.IsType<DebuggerStoppedEvent>(await ReadUntilAsync(
            reader,
            static item => item is DebuggerStoppedEvent,
            TimeSpan.FromSeconds(5)));

        Assert.Equal(8, stepOverStop.StopInfo.Line);

        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue);
        await ReadRemainingAsync(reader);
    }

    private static async Task<SessionEvent?> ReadUntilAsync(
        ChannelReader<SessionEvent> reader,
        Func<SessionEvent, bool> predicate,
        TimeSpan timeout)
    {
        using var cancellationTokenSource = new CancellationTokenSource(timeout);

        await foreach (var item in reader.ReadAllAsync(cancellationTokenSource.Token))
        {
            if (predicate(item))
            {
                return item;
            }
        }

        return null;
    }

    private static async Task<IReadOnlyList<SessionEvent>> ReadRemainingAsync(ChannelReader<SessionEvent> reader)
    {
        var events = new List<SessionEvent>();

        await foreach (var item in reader.ReadAllAsync())
        {
            events.Add(item);
        }

        return events;
    }

    private static async Task<string> CaptureDisplayTextAsync(PowerShellSession session, ExecutionRequest request)
    {
        var reader = await session.ExecuteAsync(request);
        var events = await ReadRemainingAsync(reader);

        return NormalizeConsoleText(events.SelectMany(MapVisibleConsoleLines));
    }

    private static async Task<string> RunPwshAndCaptureFormattedOutputAsync(string script)
    {
        var tempScriptPath = Path.Combine(Path.GetTempPath(), $"psa-{Guid.NewGuid():N}.ps1");
        var wrappedScript = $$"""
            $PSStyle.OutputRendering = 'PlainText'
            $ProgressPreference = 'SilentlyContinue'
            & {
            {{script}}
            } | Out-String -Stream -Width 200
            """;

        await File.WriteAllTextAsync(tempScriptPath, wrappedScript);

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "pwsh",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            startInfo.ArgumentList.Add("-NoLogo");
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-File");
            startInfo.ArgumentList.Add(tempScriptPath);

            using var process = Process.Start(startInfo)!;
            var stdout = await process.StandardOutput.ReadToEndAsync();
            var stderr = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();

            Assert.True(process.ExitCode == 0, stderr);

            return NormalizeConsoleText(stdout.Split(['\r', '\n']));
        }
        finally
        {
            File.Delete(tempScriptPath);
        }
    }

    private static async Task<string> RunPwshAndCapturePromptAsync(string script)
    {
        var tempScriptPath = Path.Combine(Path.GetTempPath(), $"psa-{Guid.NewGuid():N}.ps1");
        var wrappedScript = $$"""
            $PSStyle.OutputRendering = 'PlainText'
            & {
            {{script}}
            $promptText = & prompt
            if ($null -ne $promptText) {
                [Console]::Out.Write($promptText.ToString())
            }
            }
            """;

        await File.WriteAllTextAsync(tempScriptPath, wrappedScript);

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "pwsh",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            startInfo.ArgumentList.Add("-NoLogo");
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-File");
            startInfo.ArgumentList.Add(tempScriptPath);

            using var process = Process.Start(startInfo)!;
            var stdout = await process.StandardOutput.ReadToEndAsync();
            var stderr = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();

            Assert.True(process.ExitCode == 0, stderr);

            return NormalizePromptText(stdout);
        }
        finally
        {
            File.Delete(tempScriptPath);
        }
    }

    private static string NormalizeConsoleText(IEnumerable<string> lines)
    {
        var normalized = lines
            .Select(static line => line.TrimEnd())
            .Where(static line => !string.IsNullOrWhiteSpace(line))
            .ToArray();

        return string.Join("\n", normalized);
    }

    private static string NormalizePromptText(string text)
    {
        return text
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Trim('\n');
    }

    private static bool CompletionContains(CompletionItem item, string value)
    {
        return item.CompletionText.Contains(value, StringComparison.OrdinalIgnoreCase)
            || item.ListItemText.Contains(value, StringComparison.OrdinalIgnoreCase)
            || item.ToolTip.Contains(value, StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> MapVisibleConsoleLines(SessionEvent sessionEvent)
    {
        return sessionEvent switch
        {
            ConsoleTextReceivedEvent consoleText => [consoleText.Text],
            VerboseReceivedEvent verbose => [$"VERBOSE: {verbose.Text}"],
            WarningReceivedEvent warning => [$"WARNING: {warning.Text}"],
            DebugReceivedEvent debug => [$"DEBUG: {debug.Text}"],
            InformationReceivedEvent information => [information.Text],
            ErrorReceivedEvent error => [error.Text],
            _ => []
        };
    }
}
