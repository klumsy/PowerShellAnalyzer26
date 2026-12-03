using System.Threading.Channels;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class CallerCommandCompletionTests
{
    internal const int StopLine = 5;
    internal const string Source = """
        function Invoke-PsaCallee {
            function Invoke-PsaReading { param([int]$InternalId) "callee:$InternalId" }
            function Get-CalleeOnly { 'bad' }
            Set-Alias ReadProbe Invoke-PsaReading
            'stop'
            ReadProbe -InternalId 42
        }
        function Invoke-PsaCaller {
            function Invoke-PsaReading { param([string]$StationId, [switch]$Brief) "caller:$StationId" }
            function Get-CallerOnly { 'ready' }
            Set-Alias ReadProbe Invoke-PsaReading
            Invoke-PsaCallee
        }
        Invoke-PsaCaller
        """;

    [Fact]
    public async Task WorkbenchCallerCommandCompletionDoesNotBorrowTheActiveFramesCommandBindings()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var token = deadline.Token;
        var directory = Directory.CreateTempSubdirectory("psa-caller-command-");
        try
        {
            var path = Path.Combine(directory.FullName, "scope.ps1");
            await File.WriteAllTextAsync(path, Source, token);
            await using var session = new PowerShellSession("caller-command-workbench");
            Assert.NotNull(await session.ToggleLineBreakpointAsync(path, StopLine, cancellationToken: token));
            var events = await session.ExecuteAsync(new($"& '{path.Replace("'", "''", StringComparison.Ordinal)}'", ExecutionKind.File,
                SourcePath: path), token);
            var stop = (await ReadAsync<DebuggerStoppedEvent>(events, token)).StopInfo;
            var caller = Assert.Single(stop.CallStack, frame => frame.FunctionName == "Invoke-PsaCaller");
            Assert.True(caller.HasVerifiedLocalScope);
            await CheckItems((text, caret) => session.CompletePausedCallerAsync(stop, caller, text, caret, cancellationToken: token));
            Assert.Empty(await session.CompletePausedCallerAsync(stop, caller with { }, "Get-Call", 8, cancellationToken: token));
            var signature = await session.GetPausedCallerSignatureHelpAsync(stop, caller, "ReadProbe -Sta", 14, false, token);
            CheckSignature(signature);
            var watch = Assert.IsType<DebuggerWatchResult>(await session.TryEvaluatePausedWatchAsync(stop.StopId,
                "$(ReadProbe -StationId Watch)", caller.Index, DebuggerWatchEvaluationMode.Explicit, token));
            Assert.Empty(watch.Errors);
            Assert.Equal("caller:Watch", Assert.Single(watch.OutputObjects));
            var request = new DebuggerConsoleRequest(Guid.NewGuid(), stop.StopId, caller.Index, "ReadProbe -StationId Coast");
            Assert.True(await session.TryExecuteDebuggerCommandAsync(request, token));
            var command = await ReadAsync<DebuggerCommandCompletedEvent>(events, token);
            Assert.Empty(command.Summary!.Errors);
            Assert.Equal("caller:Coast", Assert.Single(command.Summary.OutputObjects));
            Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.StepOver, stop.StopId, token));
            var next = (await ReadAsync<DebuggerStoppedEvent>(events, token)).StopInfo;
            Assert.Empty(await session.CompletePausedCallerAsync(stop, caller, "Get-Call", 8, cancellationToken: token));
            Assert.True(await session.TryResumeDebuggerAsync(DebugResumeActionKind.Continue, next.StopId, token));
            var completed = await ReadAsync<ExecutionCompletedEvent>(events, token);
            Assert.Equal(new object[] { "stop", "callee:42" }, completed.Summary.OutputObjects);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    internal static void CheckSignature(CommandSignatureHelp? help)
    {
        var signature = Assert.IsType<CommandSignatureHelp>(help);
        Assert.Equal(("Invoke-PsaReading", "ReadProbe", CommandSignatureSource.DebuggerCaller),
            (signature.CommandName, signature.InvocationName, signature.Source));
        Assert.Contains(signature.Signatures, set => set.ActiveParameter == "StationId");
        Assert.DoesNotContain(signature.Signatures.SelectMany(set => set.Parameters), item => item.Name == "InternalId");
    }

    internal static async Task CheckItems(Func<string, int, Task<IReadOnlyList<CompletionItem>>> complete)
    {
        var names = await complete("Get-Call", 8);
        Assert.Contains(names, item => item is { CompletionText: "Get-CallerOnly", ReplacementIndex: 0, ReplacementLength: 8 });
        Assert.DoesNotContain(names, item => item.CompletionText == "Get-CalleeOnly");
        Assert.Contains(await complete("ReadPr", 6), item => item is { CompletionText: "ReadProbe", Kind: CompletionKind.Command });
        Assert.Contains(await complete("Select-Obj", 10), item => item.CompletionText == "Select-Object");
        const string qualified = "Microsoft.PowerShell.Utility\\Select-Obj";
        Assert.Contains(await complete(qualified, qualified.Length), item => item.CompletionText == "Microsoft.PowerShell.Utility\\Select-Object");

        const string draft = "ReadProbe -StatOld 'North'";
        var parameter = Assert.Single(await complete(draft, "ReadProbe -Stat".Length));
        Assert.Equal(("-StationId", CompletionKind.ParameterName, 10, 8),
            (parameter.CompletionText, parameter.Kind, parameter.ReplacementIndex, parameter.ReplacementLength));
        Assert.Empty(await complete("ReadProbe -Intern", 17));
        Assert.Empty(await complete("ReadProbe -- -Stat", 18));
        Assert.Empty(await complete("# Get-Call", 10));
    }

    private static async Task<T> ReadAsync<T>(ChannelReader<SessionEvent> events, CancellationToken token) where T : SessionEvent
    {
        await foreach (var item in events.ReadAllAsync(token))
            if (item is T match) return match;
        throw new InvalidOperationException($"The run did not emit {typeof(T).Name}.");
    }
}
