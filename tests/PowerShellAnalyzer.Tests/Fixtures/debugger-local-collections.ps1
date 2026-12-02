function Edit-LocalCollections {
    $samples = [int[]]@(12, 17, 21)
    $arrayAlias = $samples
    $settings = [ordered]@{ Mode = 'draft'; Level = 3 }
    $mapAlias = $settings
    [ValidateNotNull()]$validated = [int[]]@(1, 2)
    Set-Variable -Name frozen -Value ([int[]]@(6)) -Option ReadOnly
    $tooLarge = [int[]](1..21)
    $nested = @{ Pending = @(1, 2) }
    $queue = @('review', 7, $true)
    $queueAlias = $queue
    $sentinel = 'break here'
    "$($samples.GetType().Name):$($samples -join ',')"
    "$($arrayAlias.GetType().Name):$($arrayAlias -join ',')"
    "$($settings.GetType().Name):$($settings.Keys -join ','):$($settings.Values -join ',')"
    "$($mapAlias.GetType().Name):$($mapAlias.Keys -join ','):$($mapAlias.Values -join ',')"
    "$($queue.GetType().Name):$($queue -join ',')"
    "$($queueAlias.GetType().Name):$($queueAlias -join ',')"
}
function Invoke-CollectionCaller {
    $settings = @{ Mode = 'caller' }
    Edit-LocalCollections
    $settings.Mode
}
Invoke-CollectionCaller
