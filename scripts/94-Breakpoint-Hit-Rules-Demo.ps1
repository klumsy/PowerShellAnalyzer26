# Set a breakpoint on the $reading output line with F9.
# In Debug > Breakpoints > Stop Rules, choose Every Nth hit with N = 2
# and enter $reading.Signal -gt 75 as the condition. F5 will stop at sample 4.

#region @1 Build five sample readings
foreach ($sample in 1..5) {
    $reading = [pscustomobject]@{
        Station = 'North Ridge'
        Sample  = $sample
        Signal  = 70 + $sample * 2
    }
    $reading
}
#endregion
