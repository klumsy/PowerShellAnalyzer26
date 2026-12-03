# Snippets

Use **Edit > Insert Snippet** in a script tab. **ReadingFunction** starts with the function name selected. If you rename it, the call is updated as well. The parameter name is linked across the declaration, function body, and call. Tab moves forward, Shift+Tab moves back, and Enter or a final Tab leaves the caret after the inserted code. Esc ends field editing without restoring the defaults. Ordinary completion with Ctrl+Space also ends field editing.

Snippet JSON belongs in the `snippets` directory alongside the app content. The app loads the catalog at startup. `ScriptText` is ordinary PowerShell and can be used unchanged. `EditableFields` is optional; its strings match exact, case-sensitive text in the snippet. Each string's first occurrence is editable, later occurrences follow it, and Tab follows source order. Choose distinctive defaults and don't include adjacent, overlapping, or multiline field values. If the field list cannot be applied, the app inserts `ScriptText` normally.

See [the ReadingFunction definition](../snippets/function-reading.json) or [a plain insertion](../snippets/get-process-grid.json).

## Move Snippets Between Editors

Open **Edit > Snippet Library > Import** and choose a VS Code PowerShell snippet file (JSON or JSON with comments), or a global `.code-snippets` file. The review shows the first option in each choice list and placeholders such as `<selection>` for editor variables. Uncheck any templates you don't want. Confirming adds personal snippets without replacing any name already in the library. Nothing executes or changes the current draft.

Choose **Export Personal** to write all personal snippets to a new `.code-snippets` file. It will not overwrite an existing file. Put the export in VS Code's user snippets directory or a project's `.vscode` directory. The export preserves names, descriptions, search prefixes, linked fields, choices, and variable expressions. It never exports the text that filled an editor variable. Exact-text fields from older snippets are converted to numbered fields.

## Numbered Fields

Check **Use numbered tab stops** when editing a personal snippet. For example:

```text
Write-Output '${2:North}: ${1:Open}'
Write-Output 'Depot $2'
Write-Output '\$literal'
$0# Continue here
```

Tab visits field 1 before field 2, regardless of source order. Every use of `$2` follows the same value; fields with the same default text but different numbers are independent. `$0` places the final caret. In a numbered template, write `\$` for a literal PowerShell dollar sign. In a JSON file the backslash itself must be JSON-escaped.

## Choices and Editor Context

`${1|Survey,Audit,Report|}` starts with `Survey` and opens the list when you enter field 1. Use Up/Down and Enter to choose, click a row, or press Tab to choose and advance. Esc closes the picker without changing the field; you can type your own value or use Alt+Down to reopen it. Later `$1` occurrences stay linked. Inside a choice, escape commas and pipes with a backslash.

`$TM_SELECTED_TEXT` (or `$SELECTION`) inserts the highlighted code. A selection placed on its own indented line is reindented to fit the template; review here-strings and other whitespace-sensitive text before running. `$TM_FILENAME`, `$TM_FILENAME_BASE`, `$TM_DIRECTORY`, and `$TM_FILEPATH` read the destination document context. For unsaved documents, the filename uses the tab title and the file path and directory are empty. Use `${TM_SELECTED_TEXT:Write-Output 'Ready'}` to provide literal text when there is no selection. Variables expand only at insertion, not at import or export. Try [Survey.code-snippets](../scripts/Survey.code-snippets): select two lines of PowerShell, insert **Survey region**, and choose the hotkey and label.

Separate adjacent editable fields with literal text. Nested tab stops, transforms, other editor variables (including clipboard), and whole-file replacement templates are not supported. See [VS Code snippet syntax](https://code.visualstudio.com/docs/editing/userdefinedsnippets#_snippet-syntax) for the full grammar.
