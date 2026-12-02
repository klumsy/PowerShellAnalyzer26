using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.PowerShell;

namespace PowerShellAnalyzer.Tests;

public sealed class PipelineOutputHistoryTests
{
    [Fact]
    public void CaptureFreezesNestedStoredValuesAndDoesNotOpenDeferredMembers()
    {
        var item = new PSObject();
        var collection = new[] { 19, 22 };
        using var secret = new System.Security.SecureString();
        secret.AppendChar('x');
        item.Properties.Add(new PSNoteProperty("Samples", collection));
        item.Properties.Add(new PSNoteProperty("Secret", secret));
        item.Properties.Add(new PSScriptProperty("Deferred", ScriptBlock.Create("throw 'must not run'")));
        var recorder = new PipelineOutputRecorder();
        recorder.Add(item);
        collection[0] = 99;
        var snapshot = Assert.IsType<PipelineOutputCapture>(recorder.Finish());
        recorder.Clear();

        var row = Assert.Single(snapshot.Objects);
        Assert.Equal("PowerShell property bag", row.Preview);
        var samples = Assert.Single(row.Members, member => member.Name == "Samples");
        Assert.Equal(new[] { "19", "22" }, samples.Children.Select(member => member.Value));
        var capture = Assert.Single(row.Members, member => member.Name == "Secret");
        Assert.Equal("<secure value>", capture.Value);
        Assert.Empty(capture.Children);
        Assert.Equal("Not read", Assert.Single(row.Members, member => member.Name == "Deferred").Value);
        var comparable = Assert.IsType<CapturedOutputShape>(row.ComparableShape);
        Assert.Equal(new[] { "Samples", "Secret", "Deferred" }, comparable.Fields.Select(field => field.Name));
        Assert.All(comparable.Fields, field => Assert.Null(field.Scalar));
    }

    [Fact]
    public void ScalarEvidenceUsesExactBoundedTextWithoutDependingOnThePreview()
    {
        var item = new PSObject();
        item.Properties.Add(new PSNoteProperty("Exact", "first\r\nsecond"));
        item.Properties.Add(new PSNoteProperty("Before", (decimal)1.00));
        item.Properties.Add(new PSNoteProperty("Long", new string('x', 321)));
        var recorder = new PipelineOutputRecorder();
        recorder.Add(item);
        var row = Assert.Single(recorder.Finish()!.Objects);
        var fields = row.ComparableShape!.Fields;
        Assert.Equal(new CapturedOutputScalar("System.String", "first\r\nsecond"), fields[0].Scalar);
        Assert.Equal(new CapturedOutputScalar("System.Decimal", "1"), fields[1].Scalar);
        Assert.Null(fields[2].Scalar);
    }

    [Fact]
    public async Task RealEventsKeepTheFullPipelineAndCapOnlyTheArchive()
    {
        await using var session = new PowerShellSession("output-history-test");
        var token = TestContext.Current.CancellationToken;
        var beforeClear = await ExecuteAsync("0..199", true);
        Assert.Equal(200, beforeClear.OutputObjects.Count);
        var capture = Assert.IsType<PipelineOutputCapture>(beforeClear.CapturedOutput);
        Assert.Equal(200, capture.TotalOutputs);
        Assert.Equal(PipelineOutputRecorder.MaximumRows, capture.Objects.Count);
        Assert.Equal("127", capture.Objects[^1].Preview);

        var cleared = await ExecuteAsync("'before clear'; Clear-Host; 'after clear'", true);
        Assert.Equal(2, cleared.OutputObjects.Count);
        Assert.Equal("after clear", Assert.Single(cleared.CapturedOutput!.Objects).Preview);
        Assert.Null((await ExecuteAsync("'direct caller did not opt in'", false)).CapturedOutput);

        async Task<ExecutionSummary> ExecuteAsync(string script, bool capture)
        {
            var events = await session.ExecuteAsync(new ExecutionRequest(script, ExecutionKind.SingleLine)
                { CaptureOutputHistory = capture }, token);
            ExecutionSummary? summary = null;
            await foreach (var item in events.ReadAllAsync(token))
                if (item is ExecutionCompletedEvent finished) summary = finished.Summary;
            return Assert.IsType<ExecutionSummary>(summary);
        }
    }
}
