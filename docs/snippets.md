# Snippets

Use **Edit > Insert Snippet** in a script tab. **ReadingFunction** starts with the function name selected. If you rename it, the call is updated as well. The parameter name is linked across the declaration, function body, and call. Tab moves forward, Shift+Tab moves back, and Enter or a final Tab leaves the caret after the inserted code. Esc ends field editing without restoring the defaults. Ordinary completion with Ctrl+Space also ends field editing.

Snippet JSON belongs in the `snippets` directory alongside the app content. The app loads the catalog at startup. `ScriptText` is ordinary PowerShell and can be used unchanged. `EditableFields` is optional; its strings match exact, case-sensitive text in the snippet. Each string's first occurrence is editable, later occurrences follow it, and Tab follows source order. Choose distinctive defaults and don't include adjacent, overlapping, or multiline field values. If the field list cannot be applied, the app inserts `ScriptText` normally.

See [the ReadingFunction definition](../snippets/function-reading.json) or [a plain insertion](../snippets/get-process-grid.json).
