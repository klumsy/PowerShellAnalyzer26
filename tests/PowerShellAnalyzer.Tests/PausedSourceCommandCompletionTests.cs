using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class PausedSourceCommandCompletionTests
{
    internal const int StopLine = 5;
    internal const string CallerName = "Invoke-PsaInspectCaller";
    internal const string LeafLine = "ReadProbe -InternalId 42 # executing statement";
    internal const string CallerLine = "ReadProbe -StationId 'North' # suspended invocation";
    internal const string Source = $$"""
        function Invoke-PsaInspectLeaf {
            param([string]$StationId, [switch]$Brief)
            function Get-PsaInnerReading { [CmdletBinding()] param([Parameter(ParameterSetName='ById')][int]$InternalId, [Parameter(ParameterSetName='ByLabel')][string]$Label, [switch]$Detailed) "leaf:$InternalId/$Detailed" }
            Set-Alias ReadProbe Get-PsaInnerReading
            {{LeafLine}}
            "caller:$StationId/$Brief"
        }
        function {{CallerName}} {
            Set-Alias ReadProbe Invoke-PsaInspectLeaf
            {{CallerLine}}
        }
        {{CallerName}}
        """;

    [Fact]
    public async Task CompletesLoadedBindingsAtTheExactStoppedAndCallerSourceWithoutRunningCompleters()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var token = deadline.Token;
        using var file = new ScriptFile();
        await using var session = new PowerShellSession("paused-source-command");
        var setup = await session.ExecuteAsync(new("""
            $global:psaSourceCommandExpansions = 0
            function global:TabExpansion2 { $global:psaSourceCommandExpansions++; throw 'Do not run this for paused command metadata.' }
            """), token);
        Assert.Empty((await ReadAsync<ExecutionCompletedEvent>(setup, token)).Summary.Errors);
        Assert.NotNull(await session.ToggleLineBreakpointAsync(file.Path, StopLine, cancellationToken: token));
        var events = await session.ExecuteAsync(new($"& '{file.Path.Replace("'", "''", StringComparison.Ordinal)}'", ExecutionKind.File,
            SourcePath: file.Path), token);
        var stopped = (await ReadAsync<DebuggerStoppedEvent>(events, token)).StopInfo;
        var caller = Assert.Single(stopped.CallStack, frame => frame.FunctionName == CallerName);
        Assert.True(caller.HasVerifiedLocalScope);

        var leafStart = Source.IndexOf(LeafLine, StringComparison.Ordinal);
        var command = Source.Remove(leafStart, "ReadProbe".Length).Insert(leafStart, "ReadPr");
        Assert.Contains(await Active(command, leafStart + 6), row =>
            row is { CompletionText: "ReadProbe", Kind: CompletionKind.Command, ReplacementLength: 6 } && row.ReplacementIndex == leafStart);
        Assert.Empty(await Active(command + "\n# unrelated change", leafStart + 6));

        var activeParameter = leafStart + "ReadProbe ".Length;
        var editedLeaf = Source.Remove(activeParameter, "-InternalId".Length).Insert(activeParameter, "-IntUnknown");
        CheckParameter(Assert.Single(await Active(editedLeaf, activeParameter + 4)), "-InternalId", activeParameter, "-IntUnknown".Length);
        var differentSet = Source.Remove(activeParameter, "-InternalId".Length).Insert(activeParameter, "-La");
        CheckParameter(Assert.Single(await Active(differentSet, activeParameter + 3)), "-Label", activeParameter, 3);
        var callerStart = Source.IndexOf(CallerLine, StringComparison.Ordinal);
        var callerParameter = callerStart + "ReadProbe ".Length;
        var editedCaller = Source.Remove(callerParameter, "-StationId".Length).Insert(callerParameter, "-Sta");
        CheckParameter(Assert.Single(await Caller(editedCaller, callerParameter + 4)), "-StationId", callerParameter, 4);
        Assert.Empty(await Active(editedCaller, callerParameter + 4));
        Assert.Empty(await Caller(editedLeaf, activeParameter + 4));
        Assert.Empty(await session.CompletePausedCallerAsync(stopped, caller with { }, editedCaller, callerParameter + 4, file.Path, token));

        var append = callerStart + "ReadProbe -StationId 'North'".Length;
        var appended = Source.Insert(append, " -Bri");
        CheckParameter(Assert.Single(await Caller(appended, append + 5)), "-Brief", append + 1, 4);
        Assert.Empty(await Caller(Source.Insert(append, " -Bri 42"), append + 5));
        Assert.False(events.TryPeek(out _));
        Assert.Equal(Source, await File.ReadAllTextAsync(file.Path, token));

        Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, stopped.StopId, token));
        Assert.Equal(new object[] { "leaf:42/False", "caller:North/False" },
            (await ReadAsync<ExecutionCompletedEvent>(events, token)).Summary.OutputObjects);
        Assert.Empty(await Active(editedLeaf, activeParameter + 4));
        Assert.Empty(await Caller(appended, append + 5));
        var witness = await session.ExecuteAsync(new("$global:psaSourceCommandExpansions"), token);
        Assert.Equal(0, Assert.Single((await ReadAsync<ExecutionCompletedEvent>(witness, token)).Summary.OutputObjects));

        Task<IReadOnlyList<CompletionItem>> Active(string text, int caret) => session.CompletePausedEditorAsync(stopped, file.Path, text, caret, token);
        Task<IReadOnlyList<CompletionItem>> Caller(string text, int caret) => session.CompletePausedCallerAsync(stopped, caller, text, caret, file.Path, token);
    }

    private static void CheckParameter(CompletionItem item, string name, int start, int length) =>
        Assert.Equal((name, CompletionKind.ParameterName, start, length),
            (item.CompletionText, item.Kind, item.ReplacementIndex, item.ReplacementLength));

    private static async Task<T> ReadAsync<T>(ChannelReader<SessionEvent> events, CancellationToken token) where T : SessionEvent
    {
        await foreach (var item in events.ReadAllAsync(token))
            if (item is T match) return match;
        throw new InvalidOperationException($"The run did not emit {typeof(T).Name}.");
    }

    internal sealed class ScriptFile : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("psa-paused-source-command-");
        public ScriptFile()
        {
            Path = System.IO.Path.Combine(_directory.FullName, "Station inspection.ps1");
            File.WriteAllText(Path, Source);
        }
        public string Path { get; }
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
