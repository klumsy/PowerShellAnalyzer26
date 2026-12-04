using module './RelayExportLists/RelayExportLists.psd1'

# Ctrl+Space after "North" offers the alias target's literal Station choices.
# Ctrl+Shift+Space shows the signature. Alt+F12 opens the defining helper.
# Ctrl+- returns to the exact call. None of those actions runs this script.
$sample = @(RelayExportLists\Get-PSARelaySample -Station 'North Lab' -Batch 8)
$sample
