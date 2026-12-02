namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    internal const int MarkedResultLimit = 1_024;
    private readonly SortedSet<int> _markedResultIndexes = [];

    public int MarkedResultCount => _markedResultIndexes.Count;
    public bool HasMarkedResults => MarkedResultCount > 0;
    internal IEnumerable<int> MarkedResultIndexes => _markedResultIndexes;
    internal long ResultMarkRevision { get; private set; }

    internal bool IsResultMarked(int index) => _markedResultIndexes.Contains(index);

    internal bool SetResultMarked(int index, bool marked)
    {
        var changed = marked
            ? MarkedResultCount < MarkedResultLimit && _markedResultIndexes.Add(index)
            : _markedResultIndexes.Remove(index);
        if (changed) NotifyMarksChanged();
        return changed;
    }

    internal void ClearResultMarks()
    {
        if (_markedResultIndexes.Count == 0) return;
        _markedResultIndexes.Clear();
        NotifyMarksChanged();
    }

    private void NotifyMarksChanged()
    {
        ResultMarkRevision++;
        OnPropertyChanged(nameof(MarkedResultCount));
        OnPropertyChanged(nameof(HasMarkedResults));
    }
}
