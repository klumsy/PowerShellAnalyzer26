using System.Threading.Channels;
using PowerShellAnalyzer.Application.Abstractions;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class PausedEditorCompletionIntegrationTests
{
    private const string Receiver = "$frameVar.";
    private const string Prefix = "In";
    private const string DraftPrefix = "InnerF";
    private const string Fragment = Receiver + Prefix;
    private const int StopLine = 3;
    private const string Source = """
        function Invoke-PsaEditorLeaf($value) {
            $frameVar = $value
            $null = $frameVar.In; $null = $frameVar.In; 'leaf continued' # $frameVar.In
        }

        function Invoke-PsaEditorCaller {
            $frameVar = [pscustomobject]@{ InnerCaller = 0 }
            Invoke-PsaEditorLeaf ([pscustomobject]@{ InnerFirst = 1 })
            Invoke-PsaEditorLeaf ([pscustomobject]@{ InnerSecond = 2 })
        }

        Invoke-PsaEditorCaller
        """;

    private static readonly int MemberIndex = Source.IndexOf(Fragment, StringComparison.Ordinal) + Receiver.Length;
    private static readonly int Caret = MemberIndex + Prefix.Length;

    [Fact]
    public async Task CompletesOnlyExactSavedSourceInTheCurrentNativeLeafStop()
    {
        using var timeout = CreateTimeout();
        var token = timeout.Token;
        using var file = new SavedScript();
        await using IPowerShellSession session = new PowerShellSession("paused-editor-native");
        var reader = await StartAsync(session, file.Path, token);
        var savedBytes = await File.ReadAllBytesAsync(file.Path, token);
        var otherPath = Path.ChangeExtension(file.Path, ".copy.ps1");
        File.Copy(file.Path, otherPath);

        var first = await ReadStopAsync(reader, file.Path, token);
        AssertProperty("InnerFirst", await session.CompletePausedEditorAsync(first, file.Path, Source, Caret, token));
        var draft = Source.Remove(MemberIndex, Prefix.Length).Insert(MemberIndex, DraftPrefix);
        AssertProperty("InnerFirst",
            await session.CompletePausedEditorAsync(first, file.Path, draft, MemberIndex + DraftPrefix.Length, token),
            DraftPrefix.Length);
        var empty = Source.Remove(MemberIndex, Prefix.Length);
        var emptyItems = await session.CompletePausedEditorAsync(first, file.Path, empty, MemberIndex, token);
        AssertProperty("InnerFirst", emptyItems.Where(item => item.CompletionText == "InnerFirst").ToArray(), 0);
        Assert.DoesNotContain(emptyItems, item => item.CompletionText == "InnerCaller");
        Assert.Empty(await session.CompletePausedEditorAsync(first, otherPath, Source, Caret, token));
        Assert.Empty(await session.CompletePausedEditorAsync(first, file.Path, Source + "\n# unsaved", Caret, token));
        Assert.Equal(savedBytes, await File.ReadAllBytesAsync(file.Path, token));
        Assert.False(reader.TryPeek(out _));
        Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, first.StopId, token));

        var second = await ReadStopAsync(reader, file.Path, token);
        Assert.Equal(first.Column, second.Column);
        Assert.NotEqual(first.StopId, second.StopId);
        Assert.Empty(await session.CompletePausedEditorAsync(first, file.Path, Source, Caret, token));
        AssertProperty("InnerSecond", await session.CompletePausedEditorAsync(second, file.Path, Source, Caret, token));
        Assert.False(reader.TryPeek(out _));
        Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, second.StopId, token));
        await AssertCompletedAsync(reader, token);
        Assert.Empty(await session.CompletePausedEditorAsync(second, file.Path, Source, Caret, token));
    }

    [Fact]
    public async Task TabExpansionReceivesOnlyTheStoppedMemberAndCannotReplaceOutsideIt()
    {
        using var timeout = CreateTimeout();
        var token = timeout.Token;
        using var file = new SavedScript();
        await using IPowerShellSession session = new PowerShellSession("paused-editor-expansion-hook");
        await CompleteExecutionAsync(await session.ExecuteAsync(new ExecutionRequest("""
            $global:psaEditorExpansionInputs = [Collections.Generic.List[string]]::new()
            function global:TabExpansion2 {
                param([string]$InputScript, [int]$CursorColumn)
                $ErrorActionPreference = 'Stop'
                $index = $InputScript.LastIndexOf('.') + 1
                $length = $InputScript.Length - $index
                switch ($global:psaEditorExpansionInputs.Count + 1) {
                    2 { $index = -1 }
                    3 { $index = 0; $length = $CursorColumn }
                    4 { $length = 1 }
                    5 { $length = 3 }
                }
                $rows = [Collections.ObjectModel.Collection[System.Management.Automation.CompletionResult]]::new()
                $rows.Add([System.Management.Automation.CompletionResult]::new('InnerHook', 'InnerHook', 'Property', 'hook'))
                $completion = [System.Management.Automation.CommandCompletion]::new($rows, -1, $index, $length)
                $global:psaEditorExpansionInputs.Add("$($completion.ReplacementIndex):$($completion.ReplacementLength)|$CursorColumn|$InputScript")
                $completion
            }
            """), token), token);

        var reader = await StartAsync(session, file.Path, token);
        var stop = await ReadStopAsync(reader, file.Path, token);
        AssertProperty("InnerHook", await session.CompletePausedEditorAsync(stop, file.Path, Source, Caret, token));
        // Negative index, receiver overwrite, gap before the caret, and overrun into trailing source.
        for (var i = 0; i < 4; i++)
        {
            Assert.Empty(await session.CompletePausedEditorAsync(stop, file.Path, Source, Caret, token));
        }

        var laterStatementCaret = Source.IndexOf(Fragment, Caret, StringComparison.Ordinal) + Fragment.Length;
        var commentCaret = Source.LastIndexOf(Fragment, StringComparison.Ordinal) + Fragment.Length;
        Assert.Empty(await session.CompletePausedEditorAsync(stop, file.Path, Source, laterStatementCaret, token));
        Assert.Empty(await session.CompletePausedEditorAsync(stop, file.Path, Source, commentCaret, token));
        var draft = Source.Remove(MemberIndex, Prefix.Length).Insert(MemberIndex, DraftPrefix);
        Assert.Empty(await session.CompletePausedEditorAsync(stop, file.Path, draft + "\n# unrelated",
            MemberIndex + DraftPrefix.Length, token));
        AssertProperty("InnerHook",
            await session.CompletePausedEditorAsync(stop, file.Path, draft, MemberIndex + DraftPrefix.Length, token),
            DraftPrefix.Length);
        var empty = Source.Remove(MemberIndex, Prefix.Length);
        AssertProperty("InnerHook", await session.CompletePausedEditorAsync(stop, file.Path, empty, MemberIndex, token), 0);
        Assert.False(reader.TryPeek(out _));
        Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, stop.StopId, token));
        var second = await ReadStopAsync(reader, file.Path, token);
        Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, second.StopId, token));
        await AssertCompletedAsync(reader, token);

        var captures = await CompleteExecutionAsync(await session.ExecuteAsync(
            new ExecutionRequest("$global:psaEditorExpansionInputs"), token), token);
        (int Index, int Length)[] expectedSpans =
            [(Receiver.Length, 2), (-1, 2), (0, Fragment.Length), (Receiver.Length, 1), (Receiver.Length, 3)];
        var expected = expectedSpans.Select(span => $"{span.Index}:{span.Length}|{Fragment.Length}|{Fragment}")
            .Append($"{Receiver.Length}:{DraftPrefix.Length}|{Receiver.Length + DraftPrefix.Length}|{Receiver}{DraftPrefix}")
            .Append($"{Receiver.Length}:0|{Receiver.Length}|{Receiver}");
        Assert.Equal(expected, captures.OutputObjects.Cast<string>());
    }

    [Theory]
    [InlineData("[object[]]@()", "[0]")]
    [InlineData("[object[]]@([pscustomobject]@{ InnerFirst = 1 })", "[-2]")]
    [InlineData("[object[]]@($null)", "[0]")]
    [InlineData("[System.Collections.ArrayList]::new()", "[0]")]
    [InlineData("$global:psaIndexedTrap", "[0]")]
    [InlineData("[object[,]]::new(1, 1)", "[0]")]
    [InlineData("[object[]]@($null)", "[0][0]")]
    public async Task UnavailableArrayReceiverDoesNotCallTabExpansion(string initializer, string indexes)
    {
        using var timeout = CreateTimeout();
        var token = timeout.Token;
        using var file = new SavedScript();
        await using IPowerShellSession session = new PowerShellSession("paused-editor-array-guard");
        await CompleteExecutionAsync(await session.ExecuteAsync(new ExecutionRequest("""
            $global:psaIndexedCompletionCalls = 0
            $global:psaIndexedTrap = [PowerShellAnalyzer.Tests.PausedEditorIndexerTrap]::new()
            function global:TabExpansion2 {
                $global:psaIndexedCompletionCalls++
                throw 'This receiver must not reach the completer.'
            }
            """), token), token);

        var source = Source.Replace("$frameVar = $value", "$frameVar = " + initializer, StringComparison.Ordinal)
            .Replace(Fragment, "$frameVar" + indexes + ".In", StringComparison.Ordinal);
        var reader = await StartAsync(session, file.Path, token, source);
        var stop = await ReadStopAsync(reader, file.Path, token, source);
        var caret = source.IndexOf("$frameVar" + indexes + ".In", StringComparison.Ordinal) +
            ("$frameVar" + indexes + ".In").Length;
        Assert.Empty(await session.CompletePausedEditorAsync(stop, file.Path, source, caret, token));
        Assert.False(reader.TryPeek(out _));
        Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Stop, stop.StopId, token));
        ExecutionCompletedEvent? stopped = null;
        await foreach (var item in reader.ReadAllAsync(token))
        {
            if (item is ExecutionCompletedEvent complete)
            {
                stopped = complete;
            }
        }
        Assert.True(Assert.IsType<ExecutionCompletedEvent>(stopped).Summary.WasStopped);
        var witness = await CompleteExecutionAsync(await session.ExecuteAsync(
            new ExecutionRequest("$global:psaIndexedCompletionCalls; $global:psaIndexedTrap.Calls"), token), token);
        Assert.Equal(new object?[] { 0, 0 }, witness.OutputObjects);
    }

    [Theory]
    [InlineData("$value", "Deferred")]
    [InlineData("$value", "'Deferred'")]
    [InlineData("$value", "Forwarded")]
    [InlineData("$value", "Missing")]
    [InlineData("$value", "Empty")]
    [InlineData("$global:psaAdaptedTrap", "Adapted")]
    [InlineData("@{ Status = $value }", "Status")]
    public async Task UnavailableMemberReceiverDoesNotCallTabExpansionOrPropertyGetter(string initializer, string hop)
    {
        using var timeout = CreateTimeout();
        var token = timeout.Token;
        using var file = new SavedScript();
        await using IPowerShellSession session = new PowerShellSession("paused-editor-member-guard");
        await CompleteExecutionAsync(await session.ExecuteAsync(new ExecutionRequest("""
            $global:psaMemberCompletionCalls = 0
            $global:psaMemberGetterCalls = 0
            $global:psaAdaptedTrap = [PowerShellAnalyzer.Tests.PausedEditorIndexerTrap]::new()
            function global:TabExpansion2 {
                param([string]$InputScript, [int]$CursorColumn, [hashtable]$Options)
                $global:psaMemberCompletionCalls++
                [System.Management.Automation.CommandCompletion]::CompleteInput($InputScript, $CursorColumn, $Options)
            }
            """), token), token);
        var nested = "$frameVar." + hop + ".In";
        var prepareReceiver = "$value | Add-Member -NotePropertyName Empty -NotePropertyValue $null; " +
            "$value | Add-Member -MemberType ScriptProperty -Name Deferred -Value { " +
            "$global:psaMemberGetterCalls++; [pscustomobject]@{ InnerGetter = 1 } }; " +
            "$value | Add-Member -MemberType AliasProperty -Name Forwarded -Value Deferred; $frameVar = " + initializer;
        var source = Source.Replace("$frameVar = $value", prepareReceiver, StringComparison.Ordinal)
            .Replace(Fragment, nested, StringComparison.Ordinal);
        var reader = await StartAsync(session, file.Path, token, source);
        var stop = await ReadStopAsync(reader, file.Path, token, source);
        var caret = source.IndexOf(nested, StringComparison.Ordinal) + nested.Length;
        Assert.Empty(await session.CompletePausedEditorAsync(stop, file.Path, source, caret, token));
        Assert.False(reader.TryPeek(out _));
        Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Stop, stop.StopId, token));
        ExecutionCompletedEvent? stopped = null;
        await foreach (var item in reader.ReadAllAsync(token))
        {
            if (item is ExecutionCompletedEvent complete)
            {
                stopped = complete;
            }
        }
        Assert.True(Assert.IsType<ExecutionCompletedEvent>(stopped).Summary.WasStopped);
        var witness = await CompleteExecutionAsync(await session.ExecuteAsync(
            new ExecutionRequest("$global:psaMemberCompletionCalls; $global:psaMemberGetterCalls; $global:psaAdaptedTrap.Calls"), token), token);
        Assert.Equal(new object?[] { 0, 0, 0 }, witness.OutputObjects);
    }

    private static CancellationTokenSource CreateTimeout()
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        return timeout;
    }

    private static async Task<ChannelReader<SessionEvent>> StartAsync(IPowerShellSession session, string path,
        CancellationToken token, string source = Source)
    {
        await File.WriteAllTextAsync(path, source, token);
        await session.AddLineBreakpointAsync(path, StopLine, cancellationToken: token);
        return await session.ExecuteAsync(new ExecutionRequest($"& '{path.Replace("'", "''", StringComparison.Ordinal)}'",
            ExecutionKind.File, SourcePath: path, StartInDebugger: true, ExpectedSavedFileText: source), token);
    }

    private static async Task<DebugStopInfo> ReadStopAsync(ChannelReader<SessionEvent> reader, string path,
        CancellationToken token, string source = Source)
    {
        await foreach (var item in reader.ReadAllAsync(token))
        {
            Assert.IsNotType<ErrorReceivedEvent>(item);
            Assert.IsNotType<ExecutionCompletedEvent>(item);
            if (item is DebuggerStoppedEvent stopped)
            {
                var stop = stopped.StopInfo;
                Assert.True(stop.StopId > 0);
                Assert.Equal((path, StopLine, 5), (stop.ScriptPath, stop.Line, stop.Column));
                Assert.Equal(0, stop.ActiveFrameIndex);
                var leaf = stop.CallStack[0];
                Assert.Equal("Invoke-PsaEditorLeaf", leaf.FunctionName);
                Assert.True(leaf.HasVerifiedLocalScope);
                Assert.Equal(source, leaf.DataTips?.SourceText);
                return stop;
            }
        }

        throw new InvalidOperationException("The saved script did not reach its line breakpoint.");
    }

    private static void AssertProperty(string name, IReadOnlyList<CompletionItem> items, int? length = null)
    {
        var item = Assert.Single(items);
        Assert.Equal((name, CompletionKind.Property, MemberIndex, length ?? Prefix.Length),
            (item.CompletionText, item.Kind, item.ReplacementIndex, item.ReplacementLength));
    }

    private static async Task AssertCompletedAsync(ChannelReader<SessionEvent> reader, CancellationToken token)
    {
        var summary = await CompleteExecutionAsync(reader, token);
        Assert.Equal(new object?[] { "leaf continued", "leaf continued" }, summary.OutputObjects);
    }

    private static async Task<ExecutionSummary> CompleteExecutionAsync(ChannelReader<SessionEvent> reader, CancellationToken token)
    {
        ExecutionSummary? summary = null;
        await foreach (var item in reader.ReadAllAsync(token))
        {
            Assert.IsNotType<DebuggerStoppedEvent>(item);
            if (item is ExecutionCompletedEvent completed)
            {
                Assert.Null(summary);
                summary = completed.Summary;
            }
        }
        Assert.NotNull(summary);
        Assert.Empty(summary.Errors);
        Assert.Null(summary.DebugSourceError);
        Assert.False(summary.WasStopped);
        return summary;
    }

    private sealed class SavedScript : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-paused-editor-engine-");
        public string Path => System.IO.Path.Combine(_directory.FullName, "verified.ps1");
        public void Dispose() => _directory.Delete(recursive: true);
    }
}

public sealed class PausedEditorIndexerTrap
{
    public int Calls { get; private set; }

    public object Adapted => this[0];

    public object this[int index]
    {
        get
        {
            Calls++;
            return new { InnerIndex = index };
        }
    }
}
