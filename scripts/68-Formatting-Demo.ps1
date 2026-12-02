# This script deliberately has uneven whitespace. Try Edit > Format Document.
# To try Format Selection, select any part of the $row assignment first.

#region @1 Station survey
function Get-RelayReport{
 param([int]$Limit=2)
$row=@{Station='North Pier';Signal=($Limit+3)}
  if($Limit -gt 0){[pscustomobject]$row}else{'Not sampled'}
}
Get-RelayReport|Select-Object Station,Signal
#endregion
