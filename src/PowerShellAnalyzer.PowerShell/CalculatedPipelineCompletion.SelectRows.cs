using System.Management.Automation.Language;

namespace PowerShellAnalyzer.PowerShell;

internal static partial class CalculatedPipelineCompletion
{
    private static int[]? ReadSelectIndexes(ExpressionAst argument)
    {
        if (argument is ConstantExpressionAst { Value: int and >= 0 and var index }) return [index];
        if (argument is not ArrayLiteralAst { Elements.Count: > 0 and <= 128 } list) return null;
        var result = new SortedSet<int>();
        foreach (var element in list.Elements)
        {
            if (element is not ConstantExpressionAst { Value: int and >= 0 and var value }) return null;
            result.Add(value);
        }
        return result.ToArray();
    }

    internal readonly record struct SelectRows(int? First, int? Last, int Skip, int SkipLast,
        int[]? Include, int[]? Exclude, bool Unique, bool Wait)
    {
        internal bool CanStopUpstream => !Wait && (First.HasValue || Include is not null);
        internal bool ChangesMembership => First.HasValue || Last.HasValue || Skip != 0 || SkipLast != 0 ||
            Include is not null || Exclude is not null || Unique;

        internal int Maximum(int count)
        {
            if (Include is { } included) return included.Count(index => index < count);
            if (Exclude is { } excluded) return count - excluded.Count(index => index < count);
            var (start, end, head, tail) = Window(count);
            return (head - start) + (end - tail);
        }

        internal IEnumerable<int> SelectIndexes(int count)
        {
            if (Include is { } include) return include.TakeWhile(index => index < count);
            if (Exclude is { } exclude) return Enumerable.Range(0, count).Except(exclude);
            var (start, end, head, tail) = Window(count);
            return Enumerable.Range(start, head - start).Concat(Enumerable.Range(tail, end - tail));
        }

        private (int Start, int End, int Head, int Tail) Window(int count)
        {
            // A trailing-only selection applies Skip to the end. With a nonzero First, Skip is a prefix.
            var after = First.GetValueOrDefault() == 0 && Last.GetValueOrDefault() > 0 ? Skip : SkipLast;
            var before = First.GetValueOrDefault() == 0 && Last.GetValueOrDefault() > 0 ? 0 : Skip;
            var start = Math.Min(count, before);
            var end = Math.Max(start, count - after);
            if (First is null && Last is null) return (start, end, end, end);
            var head = start + Math.Min(end - start, First.GetValueOrDefault());
            var tail = Math.Max(head, end - Last.GetValueOrDefault());
            return (start, end, head, tail);
        }
    }
}
