using PowerShellAnalyzer.Application.Models;

namespace PowerShellAnalyzer.App.ViewModels;

internal sealed class HostChoiceSearchRow(HostPromptChoice choice) : ViewModelBase
{
    private bool _isPicked;

    public int Index => choice.Index;
    public string Label => choice.Label;
    public string Help => choice.Help;
    public string Description => string.IsNullOrWhiteSpace(Help) ? Label : $"{Label}\n{Help}";
    public bool IsPicked { get => _isPicked; set => SetProperty(ref _isPicked, value); }
}
