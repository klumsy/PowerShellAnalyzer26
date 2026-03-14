using System.Collections.ObjectModel;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class ResultGroupViewModel : ViewModelBase
{
    public ResultGroupViewModel(string name)
    {
        Name = name;
        Items.CollectionChanged += (_, _) => OnPropertyChanged(nameof(DisplayName));
    }

    public string Name { get; }

    public ObservableCollection<object?> Items { get; } = [];

    public string DisplayName => $"{Name} ({Items.Count})";
}
