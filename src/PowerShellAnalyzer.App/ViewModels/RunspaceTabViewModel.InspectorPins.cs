namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    private readonly Dictionary<string, HashSet<string>> _inspectorPropertyPins = new(StringComparer.Ordinal);

    public bool HasInspectorPropertyPins => _inspectorPropertyPins.Count != 0;

    internal long InspectorPropertyPinRevision { get; private set; }

    internal bool SetInspectorPropertyPinned(PropertyEntryViewModel entry, bool pinned)
    {
        if (CurrentInspectorSnapshot is not { IsPreview: false, TypeName.Length: > 0 } snapshot ||
            !CapturedInspectorEntries.Contains(entry) || entry.IsPinned == pinned || entry.IsEditing || entry.IsCommitting)
        {
            return false;
        }

        if (pinned)
        {
            if (!_inspectorPropertyPins.TryGetValue(snapshot.TypeName, out var paths))
            {
                _inspectorPropertyPins.Add(snapshot.TypeName, paths = new(StringComparer.Ordinal));
            }
            if (!paths.Add(entry.CapturedPath))
            {
                return false;
            }
        }
        else
        {
            if (!_inspectorPropertyPins.TryGetValue(snapshot.TypeName, out var paths) || !paths.Remove(entry.CapturedPath))
            {
                return false;
            }
            if (paths.Count == 0)
            {
                _inspectorPropertyPins.Remove(snapshot.TypeName);
            }
        }

        NotifyInspectorPropertyPins();
        return true;
    }

    internal bool ClearInspectorPropertyPins()
    {
        if (!HasInspectorPropertyPins)
        {
            return false;
        }

        _inspectorPropertyPins.Clear();
        NotifyInspectorPropertyPins();
        return true;
    }

    internal void UpdateInspectorPinFlags()
    {
        var paths = CurrentInspectorSnapshot is { TypeName: { } type } ? _inspectorPropertyPins.GetValueOrDefault(type) : null;
        foreach (var entry in CapturedInspectorEntries)
        {
            entry.IsPinned = paths?.Contains(entry.CapturedPath) == true;
        }
    }

    private void NotifyInspectorPropertyPins()
    {
        InspectorPropertyPinRevision++;
        OnPropertyChanged(nameof(HasInspectorPropertyPins));
    }
}
