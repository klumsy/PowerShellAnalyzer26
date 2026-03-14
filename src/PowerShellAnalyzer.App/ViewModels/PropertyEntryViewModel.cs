namespace PowerShellAnalyzer.App.ViewModels;

public sealed class PropertyEntryViewModel
{
    public PropertyEntryViewModel(string name, string value)
    {
        Name = name;
        Value = value;
    }

    public string Name { get; }

    public string Value { get; }
}
