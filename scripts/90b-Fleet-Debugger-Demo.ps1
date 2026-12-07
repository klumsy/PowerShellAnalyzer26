# Fleet health | track a rollout decision through two function calls
# Set a breakpoint with F9 on "$status = ...", then start with F5.

function Test-ServiceBudget {
    param([string]$Service, [int]$P95Ms, [int]$BudgetMs)

    $overByMs = $P95Ms - $BudgetMs
    $withinBudget = $overByMs -le 0
    $status = if ($withinBudget) { 'Ready' } else { 'Hold' }

    [pscustomobject]@{
        Service = $Service
        P95Ms   = $P95Ms
        Budget  = $BudgetMs
        Status  = $status
    }
}

function Invoke-RolloutCheck {
    param([string]$Wave)

    Write-Output "Checking rollout $Wave"
    Test-ServiceBudget -Service 'Checkout' -P95Ms 184 -BudgetMs 150
}

Invoke-RolloutCheck -Wave 'wave-07'
