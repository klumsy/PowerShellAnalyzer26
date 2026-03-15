# Demo Scripts

These scripts are meant to show off the main PowerShell Analyzer surfaces from the file explorer.

- `00-RegionHotkeys-Demo.ps1`: one file with `#region @n` blocks for hotkey execution.
- `10-Results-Explorer-Demo.ps1`: wide object output for the results grid.
- `20-Property-Grid-Demo.ps1`: nested objects and rich scalar values for the property pane.
- `30-Html-Report-Demo.ps1`: HTML document output through `Out-PSAhtml`.
- `40-Xml-Demo.ps1`: formatted XML output.
- `50-Chart-Demo.ps1`: chart-friendly data for `Out-PSAchart`.
- `60-Help-And-Html-Demo.ps1`: rich help HTML through `Get-HelpAsHtml`.
- `70-Provider-And-Files-Demo.ps1`: filesystem/provider-focused objects.

Recommended first file:

```powershell
scripts/00-RegionHotkeys-Demo.ps1
```

Then use:

- `Ctrl+1` for `Results`
- `Ctrl+2` for `Properties`
- `Ctrl+3` for `HTML`
- `Ctrl+4` for `XML`
- `Ctrl+5` for `Chart`
- `Ctrl+6` for `Help HTML`
