using System.Globalization;
using System.Management.Automation;
using System.Numerics;
using PowerShellAnalyzer.Application.Models;
using PowerShellAnalyzer.Application.Services;

namespace PowerShellAnalyzer.Tests;

public sealed class ResultTableSortingTests
{
    [Fact]
    public void ScalarNumbersSortByValueAndTiesByOccurrenceInBothDirections()
    {
        var projection = new ResultTableProjectionService().Project([10, 2, (short)2, "10", null]);
        Assert.Equal(new[] { "10", "2", "2", "10", "<null>" }, projection.Rows.Select(row => row["Value"]));
        Assert.Equal(new[] { 1, 2, 0, 3, 4 }, Order(projection, "Value"));
        Assert.Equal(new[] { 3, 0, 1, 2, 4 }, Order(projection, "Value", descending: true));
    }

    [Fact]
    public void MixedNumericRepresentationsKeepFullPrecisionAndASingleTotalOrder()
    {
        object[] values =
        [
            9_007_199_254_740_993L, 9_007_199_254_740_992d, ulong.MaxValue, 9_007_199_254_740_992m,
            -0.5m, -0.5f, double.PositiveInfinity, double.NaN, double.NegativeInfinity, -double.Epsilon,
            -0.0d, double.Epsilon, 1e-28m, 0.1m, 0.1d, -0.1m, -0.1d, BigInteger.One << 64, BigInteger.One << 1024
        ];
        var projection = new ResultTableProjectionService().Project(values.Select(value => new Dictionary<string, object>
        {
            ["Metric"] = value
        }));

        Assert.Equal(new[] { 7, 8, 4, 5, 16, 15, 9, 10, 11, 12, 13, 14, 1, 3, 0, 2, 17, 18, 6 }, Order(projection, "Metric"));
    }

    [Fact]
    public void GroupKeysUseExactCapturedRatiosAndInstantsRatherThanTheirDisplay()
    {
        var moment = new DateTimeOffset(2025, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var values = new object[] { 0.50m, 0.5d, 0.1m, 0.1d, "0.5", moment, moment.ToOffset(TimeSpan.FromHours(3)),
            moment.AddTicks(1), true, "True" };
        var probes = values.Select(value => new CountedProperty(value)).ToArray();
        var rows = new ResultTableProjectionService().Project(probes).Rows;
        var keys = rows.Select(row => row.GetGroupingKey("Metric")).ToArray();

        Assert.Equal(keys[0], keys[1]);
        Assert.Equal(keys[0].GetHashCode(), keys[1].GetHashCode());
        Assert.NotEqual(keys[0], keys[4]);
        Assert.NotEqual(keys[2], keys[3]);
        Assert.Equal(keys[5], keys[6]);
        Assert.NotEqual(keys[5], keys[7]);
        Assert.NotEqual(keys[8], keys[9]);
        Assert.Equal(8, keys.Distinct().Count());
        Assert.All(probes, item => Assert.Equal(1, item.ReadCount()));
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("tr-TR")]
    public void SortUsesCapturedDatesAndOrdinalDisplayInAnyCulture(string cultureName)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            object[] dates =
            [
                new DateTime(2025, 1, 1), new DateTime(2024, 12, 2),
                new DateTimeOffset(2024, 12, 1, 22, 0, 0, TimeSpan.FromHours(-4)),
                new DateTimeOffset(2024, 12, 2, 1, 0, 0, TimeSpan.FromHours(2)),
                new DateOnly(2024, 12, 2)
            ];
            var labels = new[] { "zeta", "BETA", "beta", "alpha", "Iota" };
            var projection = new ResultTableProjectionService().Project(dates.Select((date, index) => new
            {
                When = PSObject.AsPSObject(date),
                Name = labels[index]
            }));

            Assert.Equal(dates.Select(date => date.ToString()), projection.Rows.Select(row => row["When"]));
            Assert.Equal(new[] { 3, 1, 4, 2, 0 }, Order(projection, "When"));
            Assert.Equal(new[] { 0, 2, 1, 4, 3 }, Order(projection, "When", descending: true));
            Assert.Equal(new[] { 3, 1, 2, 4, 0 }, Order(projection, "Name"));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void AppendsAndResortsNeverRereadFormatOrCompareUserObjects()
    {
        var service = new ResultTableProjectionService();
        var textZ = new DisplayOnly("zulu");
        var textA = new DisplayOnly("alpha");
        var first = new CountedProperty(textZ);
        var second = new CountedProperty(2);
        var third = new CountedProperty(textA);
        var deferred = new PSObject();
        deferred.Properties.Add(new PSScriptProperty("Metric", ScriptBlock.Create("throw 'may not be read'")));

        var initial = service.Project([first, new { Name = "missing" }, new { Metric = (object?)null }, deferred]);
        var projection = service.Append(initial, [second, third, new ThrowingProperty()]);

        Assert.Same(initial.Rows[0], projection.Rows[0]);
        Assert.Equal("zulu", projection.Rows[0]["Metric"]);
        Assert.Equal("<null>", projection.Rows[2]["Metric"]);
        Assert.Equal(ResultPropertyReadPolicy.DeferredValue, projection.Rows[3]["Metric"]);
        Assert.StartsWith("<error:", projection.Rows[6]["Metric"]);
        Assert.Equal(ResultGroupingKind.Blank, projection.Rows[1].GetGroupingKey("Metric").Kind);
        Assert.Equal(ResultGroupingKind.Blank, projection.Rows[2].GetGroupingKey("Metric").Kind);
        Assert.Equal(ResultGroupingKind.Deferred, projection.Rows[3].GetGroupingKey("Metric").Kind);
        Assert.Equal(ResultGroupingKind.ReadError, projection.Rows[6].GetGroupingKey("Metric").Kind);
        Assert.Equal(new[] { 4, 5, 0, 1, 2, 3, 6 }, Order(projection, "Metric"));
        Assert.Equal(new[] { 0, 5, 4, 1, 2, 3, 6 }, Order(projection, "Metric", descending: true));
        Assert.All(new[] { first, second, third }, item => Assert.Equal(1, item.ReadCount()));
        Assert.All(new[] { textA, textZ }, item => Assert.Equal(1, item.FormatCount));
    }

    private static int[] Order(ResultTableProjection projection, string column, bool descending = false) =>
        ResultTableSorting.Sort(projection.Rows, column, descending).Select(row => row.OutputIndex).ToArray();

    private sealed class CountedProperty(object value)
    {
        private int _reads;

        public object Metric
        {
            get
            {
                _reads++;
                return value;
            }
        }

        public int ReadCount() => _reads;
    }

    private sealed class ThrowingProperty
    {
        public object Metric => throw new InvalidOperationException("unavailable");
    }

    private sealed class DisplayOnly(string label) : IComparable
    {
        public int FormatCount { get; private set; }

        public override string ToString()
        {
            FormatCount++;
            return label;
        }

        public int CompareTo(object? other) => throw new InvalidOperationException("User comparison must not run.");
    }
}
