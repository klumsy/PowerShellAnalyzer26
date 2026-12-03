using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class PausedSourceCommandCompletionTests
{
    internal const int StopLine = 5;
    internal const string CallerName = "Invoke-PsaInspectCaller";
    internal const string LeafLine = "ReadProbe -InternalId 42 -Marker 'Amber' # executing statement";
    internal const string CallerLine = "ReadProbe -StationId 'North' # suspended invocation";
    internal const string Source = $$"""
        function Invoke-PsaInspectLeaf {
            param([ValidateSet('North','Coast relay','East $radio',"O'Brien")][string]$StationId, [ValidateSet('Short','Full')][string]$Detail, [switch]$Brief)
            function Get-PsaInnerReading { [CmdletBinding()] param([Parameter(ParameterSetName='ById')][int]$InternalId, [Parameter(ParameterSetName='ByLabel')][string]$Label, [ValidateSet('Amber','Clear sky')][string]$Marker, [switch]$Detailed) "leaf:$InternalId/$Detailed" }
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
            Register-ArgumentCompleter -CommandName ReadProbe -ParameterName StationId -ScriptBlock { $global:psaSourceCommandExpansions++; throw 'Do not run this for paused literal choices.' }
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

        var marker = Source.IndexOf("'Amber'", leafStart, StringComparison.Ordinal);
        var markerDraft = Source.Remove(marker, 7).Insert(marker, "ClUnused");
        var markerChoice = Assert.Single(await Active(markerDraft, marker + 2));
        Assert.Equal(("'Clear sky'", CompletionKind.ParameterValue, marker, 8),
            (markerChoice.CompletionText, markerChoice.Kind, markerChoice.ReplacementIndex, markerChoice.ReplacementLength));
        Assert.Empty(await Caller(markerDraft, marker + 2));
        var oldStation = Source.IndexOf("'North'", callerStart, StringComparison.Ordinal);
        var callerValue = Source.Remove(oldStation, 7).Insert(oldStation, "\"EaOld\"");
        var east = Assert.Single(await Caller(callerValue, oldStation + 3));
        Assert.Equal(("\"East `$radio\"", CompletionKind.ParameterValue, oldStation, 7),
            (east.CompletionText, east.Kind, east.ReplacementIndex, east.ReplacementLength));
        var apostrophe = Source.Remove(oldStation, 7).Insert(oldStation, "O");
        Assert.Equal("'O''Brien'", Assert.Single(await Caller(apostrophe, oldStation + 1)).CompletionText);
        Assert.Empty(await Active(callerValue, oldStation + 3));
        Assert.Empty(await Caller(callerValue + "\n# unrelated edit", oldStation + 3));
        const string newArgument = " -Detail Sh";
        var detail = Assert.Single(await Caller(Source.Insert(append, newArgument), append + newArgument.Length));
        Assert.Equal(("Short", CompletionKind.ParameterValue, append + " -Detail ".Length, 2),
            (detail.CompletionText, detail.Kind, detail.ReplacementIndex, detail.ReplacementLength));
        Assert.Empty(await Caller(Source.Insert(append, " -Brief; ReadProbe -Detail Sh"), append + " -Brief; ReadProbe -Detail Sh".Length));
        Assert.False(events.TryPeek(out _));
        Assert.Equal(Source, await File.ReadAllTextAsync(file.Path, token));

        Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, stopped.StopId, token));
        Assert.Equal(new object[] { "leaf:42/False", "caller:North/False" },
            (await ReadAsync<ExecutionCompletedEvent>(events, token)).Summary.OutputObjects);
        Assert.Empty(await Active(editedLeaf, activeParameter + 4));
        Assert.Empty(await Caller(appended, append + 5));
        Assert.Empty(await Caller(callerValue, oldStation + 3));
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
