using System.Collections.ObjectModel;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class FileExplorerItemViewModel : ViewModelBase
{
    public FileExplorerItemViewModel(string name, string fullPath, bool isDirectory, bool hasChildren)
    {
        Name = name;
        FullPath = fullPath;
        IsDirectory = isDirectory;
        HasChildren = hasChildren;

        if (isDirectory && hasChildren)
        {
            Children.Add(new FileExplorerItemViewModel("<loading>", string.Empty, false, false) { IsPlaceholder = true });
        }
    }

    public string Name { get; }

    public string FullPath { get; }

    public bool IsDirectory { get; }

    public bool HasChildren { get; }

    public ObservableCollection<FileExplorerItemViewModel> Children { get; } = [];

    public bool IsPlaceholder { get; init; }

    private bool _childrenLoaded;

    public bool ChildrenLoaded
    {
        get => _childrenLoaded;
        set => SetProperty(ref _childrenLoaded, value);
    }

    private bool _isExpanded;

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    private bool _isDirty;

    public bool IsDirty
    {
        get => _isDirty;
        set
        {
            if (SetProperty(ref _isDirty, value))
            {
                OnPropertyChanged(nameof(DisplayName));
            }
        }
    }

    public string ItemGlyph => IsDirectory ? ">" : "-";

    public string DisplayName => IsDirty ? $"{Name} *" : Name;
}
