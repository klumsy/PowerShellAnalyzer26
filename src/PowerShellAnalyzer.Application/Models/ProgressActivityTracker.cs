namespace PowerShellAnalyzer.Application.Models;

public sealed class ProgressActivityTracker
{
    public const int MaximumTracked = 128;
    public const int MaximumShown = 32;
    private readonly Dictionary<int, LinkedListNode<Activity>> _activities = [];
    private readonly LinkedList<Activity> _recency = [];
    private long _nextOrdinal;
    private bool _limitReached;

    public ProgressUpdate? Current => _recency.Last?.Value.Update;
    public int Count => _activities.Count;

    public bool Apply(ProgressUpdate progress)
    {
        if (_activities.TryGetValue(progress.ActivityId, out var existing))
        {
            if (!progress.IsCompleted && ReferenceEquals(existing, _recency.Last) && existing.Value.Update == progress)
                return false;
            _recency.Remove(existing);
            if (progress.IsCompleted) _activities.Remove(progress.ActivityId);
            else
            {
                existing.Value = existing.Value with { Update = progress };
                _recency.AddLast(existing);
            }
            return true;
        }

        if (progress.IsCompleted) return false;
        if (_activities.Count == MaximumTracked && _recency.First is { } oldest)
        {
            _activities.Remove(oldest.Value.Update.ActivityId);
            _recency.RemoveFirst();
            _limitReached = true;
        }
        _activities.Add(progress.ActivityId, _recency.AddLast(new Activity(progress, ++_nextOrdinal)));
        return true;
    }

    public ProgressActivitySnapshot Capture()
    {
        var ordered = _recency.OrderBy(activity => activity.Ordinal).Select(activity => activity.Update).ToArray();
        var parents = new Dictionary<int, ProgressUpdate>();
        foreach (var update in ordered)
            if (FindParent(update) is { } parent) parents.Add(update.ActivityId, parent);

        var children = ordered.Where(update => parents.ContainsKey(update.ActivityId))
            .ToLookup(update => parents[update.ActivityId].ActivityId);
        var rows = new List<ProgressActivityRow>(Math.Min(Count, MaximumShown));
        foreach (var root in ordered.Where(update => !parents.ContainsKey(update.ActivityId)))
            AddRow(root, 0, null);
        return new(rows.AsReadOnly(), Count, _limitReached);

        void AddRow(ProgressUpdate update, int depth, ProgressUpdate? parent)
        {
            if (rows.Count >= MaximumShown) return;
            rows.Add(new(update, depth, parent?.Activity));
            foreach (var child in children[update.ActivityId]) AddRow(child, depth + 1, update);
        }

        ProgressUpdate? FindParent(ProgressUpdate update)
        {
            if (update.ParentActivityId < 0 || !_activities.TryGetValue(update.ParentActivityId, out var parent)) return null;
            // Follow at most the number of live entries. A malformed cycle cannot own a tree branch.
            var cursor = parent;
            for (var i = 0; i < Count; i++)
            {
                if (cursor.Value.Update.ActivityId == update.ActivityId) return null;
                if (cursor.Value.Update.ParentActivityId < 0 || !_activities.TryGetValue(cursor.Value.Update.ParentActivityId, out var next))
                    return parent.Value.Update;
                cursor = next;
            }
            return null;
        }
    }

    public void Clear()
    {
        _recency.Clear();
        _activities.Clear();
        _nextOrdinal = 0;
        _limitReached = false;
    }

    private sealed record Activity(ProgressUpdate Update, long Ordinal);
}

public sealed record ProgressActivitySnapshot(IReadOnlyList<ProgressActivityRow> Rows, int TrackedCount, bool HasEvictedActivities);

public sealed record ProgressActivityRow(ProgressUpdate Update, int Depth, string? ParentActivity);
