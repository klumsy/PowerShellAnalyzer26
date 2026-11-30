namespace PowerShellAnalyzer.App.ViewModels;

public sealed class ResultGroupViewModel(string name, int count)
{
    public string Name { get; } = name;
    public int Count { get; } = count;
    public string ItemCountLabel => $"{Count} item{(Count == 1 ? string.Empty : "s")}";
    public string DisplayName => $"{Name} ({Count})";
}
