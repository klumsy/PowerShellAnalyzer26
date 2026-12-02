# Select a dispatch plan by station name or numeric route ID.
[CmdletBinding(DefaultParameterSetName = 'ByStation')]
param(
    [Parameter(Mandatory, ParameterSetName = 'ByStation')]
    [Alias('Site')]
    [ValidateSet('North Dock', 'North Ridge', 'South Lab')]
    [string] $Station,

    [Parameter(Mandatory, ParameterSetName = 'ByRoute')]
    [int] $RouteId,

    [switch] $IncludeMap
)

[pscustomobject]@{
    SelectedBy = $PSCmdlet.ParameterSetName
    Station = $Station
    RouteId = if ($PSBoundParameters.ContainsKey('RouteId')) { $RouteId } else { $null }
    IncludeMap = [bool] $IncludeMap
}
