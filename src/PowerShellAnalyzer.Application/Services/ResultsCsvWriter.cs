using System.Globalization;
using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.Application.Services;

public static class ResultsCsvWriter
{
    public static void Write(TextWriter writer, IReadOnlyList<string> columns, IEnumerable<ResultTableRow> rows,
        CancellationToken cancellationToken = default) => WriteDelimited(writer, columns, rows, ',', cancellationToken);

    public static void WriteTabSeparated(TextWriter writer, IReadOnlyList<string> columns, IEnumerable<ResultTableRow> rows,
        CancellationToken cancellationToken = default) => WriteDelimited(writer, columns, rows, '\t', cancellationToken);

    private static void WriteDelimited(TextWriter writer, IReadOnlyList<string> columns, IEnumerable<ResultTableRow> rows,
        char separator, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        for (var index = 0; index < columns.Count; index++)
        {
            if (index != 0) writer.Write(separator);
            WriteField(writer, ResultTableColumn.Label(columns[index]), isNumber: false);
        }
        writer.Write("\r\n");
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var index = 0; index < columns.Count; index++)
            {
                if (index != 0) writer.Write(separator);
                var key = columns[index];
                WriteField(writer, row[key], row.GetSortKey(key).IsNumber);
            }
            writer.Write("\r\n");
        }
    }

    public static void WriteSummary(TextWriter writer, IEnumerable<(string Group, CapturedResultStatistics Statistics)> rows,
        string? measure, CancellationToken token = default)
    {
        writer.Write("Group,Rows");
        if (measure is not null) writer.Write(",Column,Numbers,Sum,Average,Minimum,Maximum,Rounded");
        writer.Write("\r\n");
        foreach (var (group, statistics) in rows)
        {
            token.ThrowIfCancellationRequested();
            WriteField(writer, group, isNumber: false);
            writer.Write(',');
            writer.Write(statistics.Rows.ToString(CultureInfo.InvariantCulture));
            if (measure is not null)
            {
                writer.Write(',');
                WriteField(writer, measure, isNumber: false);
                writer.Write(',');
                writer.Write(statistics.Numbers.ToString(CultureInfo.InvariantCulture));
                ResultStatistic?[] values = [statistics.Sum, statistics.Average, statistics.Minimum, statistics.Maximum];
                foreach (var value in values)
                {
                    writer.Write(',');
                    // Calculated fields are known invariant numeric literals, including integers beyond Double's range.
                    writer.Write(value?.Text);
                }
                writer.Write(values.Any(value => value?.IsRounded == true) ? ",true" : ",false");
            }
            writer.Write("\r\n");
        }
    }

    private static void WriteField(TextWriter writer, string text, bool isNumber)
    {
        var span = text.AsSpan();
        var normalized = span.TrimStart();
        var neutralize = span is ['\t' or '\r' or '\n', ..] ||
            normalized is ['=' or '+' or '-' or '@' or '\uFF1D' or '\uFF0B' or '\uFF0D' or '\uFF20', ..] &&
            (!isNumber || !double.TryParse(span, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number));
        if (!neutralize && !span.ContainsAny(",;\"\r\n\t"))
        {
            writer.Write(span);
            return;
        }

        writer.Write('"');
        if (neutralize)
        {
            writer.Write('\'');
        }
        while (span.IndexOf('"') is >= 0 and var quote)
        {
            writer.Write(span[..quote]);
            writer.Write("\"\"");
            span = span[(quote + 1)..];
        }
        writer.Write(span);
        writer.Write('"');
    }
}
