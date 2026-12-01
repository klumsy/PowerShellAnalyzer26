using System.Management.Automation;
using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class DebuggerArrayPreviewIntegrationTests
{
    private const string BoundedPreview = "[1, 2, 3, 4, 5, 6, 7, 8, ...] (10 items)";

    [Fact]
    public async Task OrdinaryDebuggerPreviewsArraysWithoutComparingSummariesAsExactValues()
    {
        using var deadline = Deadline();
        var ct = deadline.Token;
        using var script = new PreviewScript();
        await using var session = new PowerShellSession("debugger-array-preview");
        foreach (var line in PreviewScript.StopLines)
        {
            Assert.NotNull(await session.ToggleLineBreakpointAsync(script.Path, line, cancellationToken: ct));
        }

        var escapedPath = script.Path.Replace("'", "''", StringComparison.Ordinal);
        var events = await session.ExecuteAsync(new ExecutionRequest($"& '{escapedPath}'", ExecutionKind.File,
            SourcePath: script.Path), ct);
        var first = await ReadPreviewStopAsync(events, script, PreviewScript.StopLines[0], ct);
        AssertPreviews(first.Locals);
        var bounded = Assert.IsType<int[]>(Unwrap(Local(first.Locals, "bounded").RawValue));
        Assert.Equal(Enumerable.Range(1, 10), bounded);
        Assert.IsType<PSObject>(Local(first.Locals, "wrapped").RawValue);

        var watch = await session.EvaluatePausedWatchAsync("$bounded", first.ActiveFrameIndex,
            DebuggerWatchEvaluationMode.Automatic, ct);
        Assert.Empty(watch.Errors);
        Assert.False(watch.RequiresExplicitEvaluation);
        Assert.Equal(BoundedPreview, watch.DisplayValue);
        Assert.Same(bounded, Unwrap(Assert.Single(watch.OutputObjects)));
        var trap = Assert.IsType<DebuggerDataTipTrap>(Unwrap(Local(first.Locals, "trap").RawValue));
        Assert.Equal(0, trap.Calls);

        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        var tailChanged = await ReadPreviewStopAsync(events, script, PreviewScript.StopLines[1], ct);
        Assert.Equal(BoundedPreview, Local(tailChanged.Locals, "bounded").DisplayValue);
        Assert.Null(Local(tailChanged.Locals, "bounded").Change);
        Assert.Equal(new DebugVariableChange("System.Int32", "17"), Local(tailChanged.Locals, "scalar").Change);
        var tail = await session.EvaluatePausedWatchAsync("$bounded[-1]", tailChanged.ActiveFrameIndex,
            DebuggerWatchEvaluationMode.Explicit, ct);
        Assert.Empty(tail.Errors);
        Assert.Equal(99, Assert.IsType<int>(Unwrap(Assert.Single(tail.OutputObjects))));

        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        var prefixChanged = await ReadPreviewStopAsync(events, script, PreviewScript.StopLines[2], ct);
        var preview = Local(prefixChanged.Locals, "bounded");
        Assert.Equal("[101, 2, 3, 4, 5, 6, 7, 8, ...] (10 items)", preview.DisplayValue);
        Assert.True(preview.IsSummary);
        Assert.Null(preview.Change);
        Assert.Equal(new DebugVariableChange("System.Int32", "18"), Local(prefixChanged.Locals, "scalar").Change);

        await session.ResumeDebuggerAsync(DebugResumeActionKind.Continue, ct);
        await AssertCompletedAsync(events, ct);
        Assert.Equal(0, trap.Calls);
    }

    [Fact]
    public async Task OwnedDebuggerPublishesPreviewTextWithoutRetainingRawArraysOrWrappers()
    {
        using var deadline = Deadline();
        var ct = deadline.Token;
        using var script = new PreviewScript();
        var line = PreviewScript.StopLines[0];
        await using var invocation = await new OwnedScriptDebugLauncher(new ObjectInspectionService())
            .LaunchAsync(script.Path, PreviewScript.Source, [], ct);

        var stop = await ReadPreviewStopAsync(invocation.Events, script, 1, ct);
        for (var nextLine = 2; nextLine <= line; nextLine++)
        {
            Assert.True(await invocation.TryResumeAsync(stop.StopId, DebugResumeActionKind.StepOver).WaitAsync(ct));
            stop = await ReadPreviewStopAsync(invocation.Events, script, nextLine, ct);
        }
        var active = Assert.Single(stop.CallStack, frame => frame.Index == stop.ActiveFrameIndex);
        foreach (var locals in new[] { stop.Locals, active.Locals })
        {
            AssertPreviews(locals);
            Assert.Equal(17, Assert.IsType<int>(Local(locals, "scalar").RawValue));
            Assert.Null(Local(locals, "wrapped").RawValue);
            Assert.Equal("10 items", Local(locals, "bounded").CapturedStructure?.Summary);
            Assert.Equal("10", Local(locals, "bounded").CapturedStructure?.Members[9].Value);
            Assert.Null(Local(locals, "secrets").CapturedStructure);
            Assert.Null(Local(locals, "credentials").CapturedStructure);
            Assert.Null(Local(locals, "matrix").CapturedStructure);
        }
        Assert.All(stop.Locals.Concat(stop.CallStack.SelectMany(frame => frame.Locals)), local =>
        {
            if (local.IsSummary || local.IsTypeOnly)
            {
                Assert.Null(local.RawValue);
            }
            Assert.False(local.RawValue is Array or PSObject, $"Owned local '{local.Name}' retained a raw value.");
        });

        Assert.True(await invocation.TryResumeAsync(stop.StopId, DebugResumeActionKind.Continue).WaitAsync(ct));
        await AssertCompletedAsync(invocation.Events, ct);
    }

    private static void AssertPreviews(IReadOnlyList<DebugVariableInfo> locals)
    {
        Assert.Equal(BoundedPreview, Summary("bounded", "System.Int32[]"));
        Assert.Equal("[] (0 items)", Summary("empty", "System.Int32[]"));
        Assert.Equal("[42, \"label\", <null>, <type only>, <type only>, <secure value>, <credential>] (7 items)",
            Summary("mixed", "System.Object[]"));

        var strings = Summary("strings", "System.String[]");
        Assert.StartsWith("[\"plain\", ", strings, StringComparison.Ordinal);
        Assert.Contains("\"two\\nlines\"", strings, StringComparison.Ordinal);
        Assert.Contains("a\\\"b\\\\c", strings, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', strings);
        Assert.Contains("start-", strings, StringComparison.Ordinal);
        Assert.DoesNotContain("-unshown", strings, StringComparison.Ordinal);
        Assert.True(strings.Length < 512, "A single long array item produced an unbounded preview.");
        Assert.EndsWith("] (4 items)", strings, StringComparison.Ordinal);

        AssertTypeOnly("secrets", "System.Security.SecureString[]");
        AssertTypeOnly("credentials", "System.Management.Automation.PSCredential[]");
        AssertTypeOnly("custom", $"{typeof(DebuggerDataTipTrap).FullName}[]");
        AssertTypeOnly("matrix", "System.Int32[,]");
        AssertTypeOnly("wrapped", "System.Management.Automation.PSCustomObject");

        string Summary(string name, string typeName)
        {
            var local = Local(locals, name);
            Assert.Equal(typeName, local.TypeName);
            Assert.True(local.IsSummary);
            Assert.False(local.IsTypeOnly);
            return local.DisplayValue;
        }

        void AssertTypeOnly(string name, string typeName)
        {
            var local = Local(locals, name);
            Assert.Equal((typeName, "<type only>", true, false),
                (local.TypeName, local.DisplayValue, local.IsTypeOnly, local.IsSummary));
        }
    }

    private static object? Unwrap(object? value) => value is PSObject wrapper ? wrapper.BaseObject : value;

    private static DebugVariableInfo Local(IReadOnlyList<DebugVariableInfo> locals, string name) =>
        Assert.Single(locals, local => local.Name == name);

    private static async Task<DebugStopInfo> ReadPreviewStopAsync(ChannelReader<SessionEvent> events,
        PreviewScript script, int line, CancellationToken ct)
    {
        await foreach (var item in events.ReadAllAsync(ct))
        {
            Assert.False(item is ErrorReceivedEvent, $"Unexpected debuggee error: {item}");
            if (item is DebuggerStoppedEvent stopped)
            {
                Assert.Equal((script.Path, line), (stopped.StopInfo.ScriptPath, stopped.StopInfo.Line));
                return stopped.StopInfo;
            }
            if (item is ExecutionCompletedEvent completed)
            {
                throw new InvalidOperationException($"Execution completed before the expected stop on line {line}. "
                    + completed.Summary.DebugSourceError + string.Join("; ", completed.Summary.Errors));
            }
        }
        throw new InvalidOperationException($"Execution ended before the expected stop on line {line}.");
    }

    private static async Task AssertCompletedAsync(ChannelReader<SessionEvent> events, CancellationToken ct)
    {
        var remaining = new List<SessionEvent>();
        await foreach (var item in events.ReadAllAsync(ct))
        {
            remaining.Add(item);
        }
        Assert.DoesNotContain(remaining, item => item is ErrorReceivedEvent or DebuggerStoppedEvent);
        var summary = Assert.Single(remaining.OfType<ExecutionCompletedEvent>()).Summary;
        Assert.False(summary.WasStopped);
        Assert.Null(summary.DebugSourceError);
        Assert.Empty(summary.Errors);
        Assert.Equal(new object[] { 17, 18, 19, 0 }, summary.OutputObjects);
    }

    private static CancellationTokenSource Deadline()
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        return deadline;
    }

    private sealed class PreviewScript : IDisposable
    {
        public const string Source = """
            [int[]]$bounded = 1..10
            [int[]]$empty = @()
            [string[]]$strings = 'plain', "two`nlines", 'a"b\c', ('start-' + ('x' * 4096) + '-unshown')
            $trap = [PowerShellAnalyzer.Tests.DebuggerDataTipTrap]::new()
            $custom = [PowerShellAnalyzer.Tests.DebuggerDataTipTrap[]]::new(1)
            $custom[0] = $trap
            $matrix = [int[,]]::new(1, 1)
            $nested = [int[]]@(555)
            $secret = [System.Security.SecureString]::new()
            $secret.AppendChar('x')
            $credential = [pscredential]::new('preview-fixture-user', $secret)
            [System.Security.SecureString[]]$secrets = ,$secret
            [pscredential[]]$credentials = ,$credential
            [object[]]$mixed = 42, 'label', $null, $nested, $trap, $secret, $credential
            $wrapped = [pscustomobject]@{ Payload = $bounded }
            $scalar = 17
            $scalar # preview stop
            $bounded[9] = 99
            $scalar = 18
            $scalar # preview stop
            $bounded[0] = 101
            $scalar = 19
            $scalar # preview stop
            $secret.Dispose()
            $trap.Calls
            """;

        public static readonly int[] StopLines = Source.Split('\n').Select((text, index) => (text, line: index + 1))
            .Where(entry => entry.text.TrimEnd().EndsWith("# preview stop", StringComparison.Ordinal))
            .Select(entry => entry.line).ToArray();

        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-debugger-array-preview-");

        public PreviewScript()
        {
            Path = System.IO.Path.Combine(_directory.FullName, "array preview.ps1");
            File.WriteAllText(Path, Source);
        }

        public string Path { get; }

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
