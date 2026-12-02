# Snippets

Use **Edit > Insert Snippet** in a script tab. **ReadingFunction** starts with the function name selected. If you rename it, the call is updated as well. The parameter name is linked across the declaration, function body, and call. Tab moves forward, Shift+Tab moves back, and Enter or a final Tab leaves the caret after the inserted code. Esc ends field editing without restoring the defaults. Ordinary completion with Ctrl+Space also ends field editing.

Snippet JSON belongs in the `snippets` directory alongside the app content. The app loads the catalog at startup. `ScriptText` is ordinary PowerShell and can be used unchanged. `EditableFields` is optional; its strings match exact, case-sensitive text in the snippet. Each string's first occurrence is editable, later occurrences follow it, and Tab follows source order. Choose distinctive defaults and don't include adjacent, overlapping, or multiline field values. If the field list cannot be applied, the app inserts `ScriptText` normally.

See [the ReadingFunction definition](../snippets/function-reading.json) or [a plain insertion](../snippets/get-process-grid.json).

## Move Snippets Between Editors

Open **Edit > Snippet Library > Import** and choose a VS Code PowerShell snippet file (JSON or JSON with comments), or a global `.code-snippets` file. The review lists eligible templates, shows their expanded PowerShell, and explains why an entry cannot be imported. Uncheck any templates you don't want. Confirming adds personal snippets without replacing any name already in the library. Nothing executes or changes the current draft.

Choose **Export Personal** to write all personal snippets to a new `.code-snippets` file. It will not overwrite an existing file. Put the export in VS Code's user snippets directory or a project's `.vscode` directory. The export is scoped to PowerShell. It preserves names, descriptions, saved search prefixes, linked fields, and final cursor positions. Exact-text fields from older snippets are converted to numbered fields.

## Numbered Fields

Check **Use numbered tab stops** when editing a personal snippet. For example:

```text
Write-Output '${2:North}: ${1:Open}'
Write-Output 'Depot $2'
Write-Output '\$literal'
$0# Continue here
```

Tab visits field 1 before field 2, regardless of source order. Every use of `$2` follows the same value; fields with the same default text but different numbers are independent. `$0` places the final caret. In a numbered template, write `\$` for a literal PowerShell dollar sign. In a JSON file the backslash itself must be JSON-escaped.

The supported subset is plain text, numbered tab stops (including empty ones), literal defaults, and mirrors. Separate editable occurrences with literal text. Templates using nested fields, editor variables, choice lists, transformations, and whole-file replacements are reported as unsupported rather than silently converted. For reference, see [VS Code snippet syntax](https://code.visualstudio.com/docs/editing/userdefinedsnippets#_snippet-syntax).
