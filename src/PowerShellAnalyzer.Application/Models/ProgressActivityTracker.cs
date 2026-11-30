namespace PowerShellAnalyzer.Application.Models;

// The most recently updated live activity is visible; completing it reveals its predecessor.
public sealed class ProgressActivityTracker
{
    private readonly List<ProgressUpdate> _activities = [];

    public ProgressUpdate? Current => _activities.LastOrDefault();

    public void Apply(ProgressUpdate progress)
    {
        _activities.RemoveAll(activity => activity.ActivityId == progress.ActivityId);
        if (!progress.IsCompleted)
        {
            _activities.Add(progress);
        }
    }

    public void Clear() => _activities.Clear();
}
