$proc = Get-Process | Sort-Object CPU -Descending | Select-Object -First 1

[pscustomobject]@{
    Snapshot = [datetime]::UtcNow
    Process = $proc
    Machine = [pscustomobject]@{
        Name = [Environment]::MachineName
        OS = [System.Runtime.InteropServices.RuntimeInformation]::OSDescription
        Framework = [System.Runtime.InteropServices.RuntimeInformation]::FrameworkDescription
    }
    Release = [pscustomobject]@{
        Name = "PowerShell Analyzer 2026"
        Build = 20260315
        IsPreview = $true
    }
    Tags = @("property-grid", "nested-object", "demo")
}
