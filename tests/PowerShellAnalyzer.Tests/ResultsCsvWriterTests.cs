using System.Collections;
using System.Globalization;
using System.Management.Automation;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;
using PowerShellAnalyzer.Infrastructure;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultsCsvWriterTests
{
    [Fact]
    public void QuotesFieldsAndNeutralizesFormulaLikeTextWithoutChangingTypedNumbers()
    {
        var value = new PSObject();
        value.Properties.Add(new PSNoteProperty("=Name", "Harbor, \"North\"\nRelay"));
        value.Properties.Add(new PSNoteProperty("Signed", -17));
        value.Properties.Add(new PSNoteProperty("Text", "-17"));
        value.Properties.Add(new PSNoteProperty("Control", "\tfirst"));
        value.Properties.Add(new PSNoteProperty("FullWidth", " \uFF1D1+1"));
        value.Properties.Add(new PSNoteProperty("Semicolon", "caf\u00E9;east"));
        var projection = new ResultTableProjectionService().Project([value]);
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        ResultsCsvWriter.Write(writer, ["=Name", "Signed", "Text", "Control", "FullWidth", "Semicolon", "Missing"], projection.Rows,
            TestContext.Current.CancellationToken);
        Assert.Equal("\"'=Name\",Signed,Text,Control,FullWidth,Semicolon,Missing\r\n" +
            "\"Harbor, \"\"North\"\"\nRelay\",-17,\"'-17\",\"'\tfirst\",\"' \uFF1D1+1\",\"caf\u00E9;east\",\r\n", writer.ToString());
    }

    [Fact]
    public async Task PublishesCompleteUtf8AndNeverReplacesAnExistingDestination()
    {
        var root = Directory.CreateTempSubdirectory("psa-results-csv-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var path = Path.Combine(root.FullName, "export.csv");
            var row = new ResultTableRow(new NeverRead(), new Dictionary<string, string> { ["Name"] = "caf\u00E9" }, 0);
            var service = new WorkspaceFileService();
            await service.WriteNewResultsCsvAsync(path, ["Name"], [row], token);
            var original = await File.ReadAllBytesAsync(path, token);
            Assert.True(original.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }));
            Assert.Equal("Name\r\ncaf\u00E9\r\n", await File.ReadAllTextAsync(path, token));
            await Assert.ThrowsAsync<IOException>(() => service.WriteNewResultsCsvAsync(path, ["Other"], [row], token));
            Assert.Equal(original, await File.ReadAllBytesAsync(path, token));
            Assert.Equal("export.csv", Assert.Single(root.EnumerateFiles()).Name);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task MidWriteCancellationDoesNotPublishOrRetainAStagedFile()
    {
        var root = Directory.CreateTempSubdirectory("psa-results-csv-");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        try
        {
            var path = Path.Combine(root.FullName, "export.csv");
            var row = new ResultTableRow(null, new Dictionary<string, string> { ["Name"] = new string('x', 12_000) }, 0);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new WorkspaceFileService().WriteNewResultsCsvAsync(
                path, ["Name"], new CancelingRows(row, cancellation), cancellation.Token));
            Assert.Empty(root.EnumerateFileSystemInfos());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private sealed class NeverRead
    {
        public string Name => throw new InvalidOperationException("Do not read the object.");
        public override string ToString() => throw new InvalidOperationException("Do not format the object.");
    }

    private sealed class CancelingRows(ResultTableRow row, CancellationTokenSource cancellation) : IReadOnlyList<ResultTableRow>
    {
        public int Count => 2;
        public ResultTableRow this[int index] => row;
        public IEnumerator<ResultTableRow> GetEnumerator()
        {
            yield return row;
            cancellation.Cancel();
            yield return row;
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
