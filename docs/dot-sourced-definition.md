# Go to a dot-sourced definition

Open a workspace folder, then open both scripts in editor tabs. In a saved-path caller, put a dot-source directive first and the call you want to navigate second:

```powershell
. "$PSScriptRoot/Helpers.ps1"
Get-WorkspaceWidget -Name demo
```

Put the caret on the call's name and press **Alt+F12**, or right-click its name and choose **Go to Dot-Sourced Definition**. The editor jumps to the function name in the open sibling tab, including unsaved edits. Plain **F12** remains reserved for Developer Tools.

This first version accepts one literal sibling filename, also with `${PSScriptRoot}`. Conditional or nested sourcing, the call operator, working-directory-relative paths, computed paths, intervening statements, and helpers with executable top-level code are not supported. Duplicate declarations and exact live aliases, functions, or cmdlets suppress the jump.

Definition navigation does not evaluate PowerShell, search `PATH`, open closed tabs, or read script contents from disk. Workspace path metadata is checked without following links. Unsafe parser input is declined and inherited dynamic-keyword callbacks are isolated. A response is discarded if its document, path, workspace, or runspace changes before navigation.

## Editor completion

The same leading dot-source can also supply command names and safe, explicitly declared parameter names to editor completion. Type a command or parameter prefix or request completion with **Ctrl+Space**. An open sibling tab is authoritative, including unsaved edits. If it isn't open, the editor can inspect an ordinary unlinked sibling file up to 128 KiB in UTF-8. Ordinary local function declarations may appear between the import and call for completion; they take precedence over a same-name sibling function.

SDK and current-document suggestions keep their existing order and replacement spans. A sibling suggestion is appended only if the span is compatible and a same-name live command or current-document declaration does not take priority. The sibling is inspected as guarded source, not registered as a live command or executed. Unrelated workspace files, ambiguous declarations, parameter values, and dynamic parameter metadata are not supported. The command bar is unchanged.
