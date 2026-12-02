namespace PowerShellAnalyzer.App.ViewModels;

public sealed partial class RunspaceTabViewModel
{
    private readonly List<string> _providerVisits = [];
    private int _providerVisit = -1;
    private string _providerAddress = string.Empty;
    private string? _providerAddressError;
    private CancellationTokenSource? _providerAddressRequest;
    private bool _providerRootsReady;

    internal ProviderItemViewModel? ProviderAddressRoot { get; set; }
    internal bool IsApplyingProviderVisit { get; set; }

    internal void NotifyProviderRootsReady()
    {
        _providerRootsReady = true;
        NotifyProviderNavigation();
    }

    public string ProviderAddress
    {
        get => _providerAddress;
        set
        {
            if (!SetProperty(ref _providerAddress, value ?? string.Empty)) return;
            CancelProviderAddress();
            ProviderAddressError = null;
            OnPropertyChanged(nameof(CanGoToProviderAddress));
        }
    }

    public string? ProviderAddressError
    {
        get => _providerAddressError;
        internal set
        {
            if (SetProperty(ref _providerAddressError, value)) OnPropertyChanged(nameof(ProviderAddressNotice));
        }
    }

    public string? ProviderAddressNotice => _providerAddressRequest is not null ? "Resolving provider path..." : ProviderAddressError;

    internal CancellationTokenSource? ProviderAddressRequest
    {
        get => _providerAddressRequest;
        set
        {
            if (SetProperty(ref _providerAddressRequest, value))
            {
                NotifyProviderNavigation();
                OnPropertyChanged(nameof(ProviderAddressNotice));
            }
        }
    }

    public bool CanBrowseProviderAddress => SelectedWorkspaceTab == RunspaceWorkspaceTab.ProviderExplorer &&
        _providerRootsReady && !IsRetired && !IsBusy && !IsDebuggerStopped && !IsStartingProfile && _providerAddressRequest is null;
    public bool CanGoToProviderAddress => CanBrowseProviderAddress && !string.IsNullOrWhiteSpace(ProviderAddress);
    public bool CanGoBackProviderAddress => CanBrowseProviderAddress && _providerVisit > 0;
    public bool CanGoForwardProviderAddress => CanBrowseProviderAddress && _providerVisit + 1 < _providerVisits.Count;
    public bool CanGoUpProviderAddress => CanBrowseProviderAddress && SelectedProvider?.ParentLocationPath is { Length: > 0 };

    internal (int Index, string Path)? GetProviderVisit(int offset)
    {
        var index = _providerVisit + offset;
        return index >= 0 && index < _providerVisits.Count ? (index, _providerVisits[index]) : null;
    }

    internal void RecordProviderVisit(ProviderItemViewModel item, int? index = null)
    {
        if (AddressOf(item) is not { Length: > 0 } address) return;
        if (index is >= 0 && index < _providerVisits.Count)
        {
            _providerVisit = index.Value;
            _providerVisits[_providerVisit] = address;
        }
        else if (address != GetProviderVisit(0)?.Path)
        {
            _providerVisits.RemoveRange(_providerVisit + 1, _providerVisits.Count - _providerVisit - 1);
            _providerVisits.Add(address);
            if (_providerVisits.Count > 64) _providerVisits.RemoveAt(0);
            _providerVisit = _providerVisits.Count - 1;
        }
        SetProperty(ref _providerAddress, DisplayAddressOf(item) ?? address, nameof(ProviderAddress));
        ProviderAddressError = null;
        NotifyProviderNavigation();
    }

    internal void CancelProviderAddress()
    {
        if (ProviderAddressRequest is not { } request) return;
        ProviderAddressRequest = null;
        request.Cancel();
    }

    internal void ResetProviderAddressDraft()
    {
        CancelProviderAddress();
        ProviderAddress = DisplayAddressOf(SelectedProvider) ?? string.Empty;
        ProviderAddressError = null;
    }

    internal void NotifyProviderNavigation()
    {
        OnPropertyChanged(nameof(CanBrowseProviderAddress));
        OnPropertyChanged(nameof(CanGoToProviderAddress));
        OnPropertyChanged(nameof(CanGoBackProviderAddress));
        OnPropertyChanged(nameof(CanGoForwardProviderAddress));
        OnPropertyChanged(nameof(CanGoUpProviderAddress));
    }

    internal static string? AddressOf(ProviderItemViewModel? item) => item?.LocationPath ?? item?.LiteralProviderPath;

    internal string ProviderAddressToBrowse => ProviderAddress == DisplayAddressOf(SelectedProvider)
        ? AddressOf(SelectedProvider) ?? ProviderAddress : ProviderAddress;

    internal static string? DisplayAddressOf(ProviderItemViewModel? item)
    {
        var address = AddressOf(item);
        return item is { ProviderName: "FileSystem" } && Path.IsPathFullyQualified(item.DisplayPath) &&
            address?.StartsWith("Microsoft.PowerShell.Core\\FileSystem::", StringComparison.OrdinalIgnoreCase) == true
            ? item.DisplayPath : address;
    }
}
