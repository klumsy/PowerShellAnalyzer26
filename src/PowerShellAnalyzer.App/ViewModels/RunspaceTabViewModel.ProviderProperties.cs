namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    private IReadOnlyList<PropertyEntryViewModel> _providerProperties = [];

    public IReadOnlyList<PropertyEntryViewModel> ProviderProperties
    {
        get => _providerProperties;
        internal set => SetProperty(ref _providerProperties, value);
    }

    internal ProviderItemViewModel? ProviderPropertiesItem { get; set; }
    internal CancellationTokenSource? ProviderPropertiesRequest { get; set; }
}
