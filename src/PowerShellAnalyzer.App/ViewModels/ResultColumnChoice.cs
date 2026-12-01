using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

public sealed class ResultColumnChoice(string key, bool shown) : ViewModelBase
{
    private bool _shown = shown;
    private bool _canToggle = true;

    internal string Key { get; } = key;
    public string Label { get; } = ResultTableColumn.Label(key);
    public bool Shown
    {
        get => _shown;
        internal set => SetProperty(ref _shown, value);
    }

    public bool CanToggle
    {
        get => _canToggle;
        internal set => SetProperty(ref _canToggle, value);
    }
}
