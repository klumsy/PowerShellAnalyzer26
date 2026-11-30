# Go to a dot-sourced definition

Open a workspace folder, then open both scripts in editor tabs. In a saved-path caller, put a dot-source directive first and the call you want to navigate second:

```powershell
. "$PSScriptRoot/Helpers.ps1"
Get-WorkspaceWidget -Name demo
```

Put the caret on the call's name and press **Alt+F12**, or right-click its name and choose **Go to Dot-Sourced Definition**. The editor jumps to the function name in the open sibling tab, including unsaved edits. Plain **F12** remains reserved for Developer Tools.

This first version accepts one literal sibling filename, also with `${PSScriptRoot}`. Conditional or nested sourcing, the call operator, working-directory-relative paths, computed paths, intervening statements, and helpers with executable top-level code are not supported. Duplicate declarations and exact live aliases, functions, or cmdlets suppress the jump.

The feature does not evaluate PowerShell, search `PATH`, open closed tabs, or read script contents from disk. Workspace path metadata is checked without following links. Unsafe parser input is declined and inherited dynamic-keyword callbacks are isolated. A response is discarded if its document, path, workspace, or runspace changes before navigation.
