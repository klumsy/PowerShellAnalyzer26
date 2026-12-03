# Breakpoint sets

Use **Debug > Breakpoints > Sets** to reuse a debugger setup in another idle runspace or working copy.

1. Open the workspace folder. For a sample, open `scripts/96-Breakpoints-Demo.ps1`, set a line breakpoint with **F9**, and add a command or variable breakpoint.
2. Choose **Export Set**. It exports selected rows, or all rows if none is selected. Choose a new filename; export never replaces an existing file.
3. In the destination runspace, open the matching workspace folder and choose **Import Set**. Review the file paths, targets, and rules. The review explains why a point was skipped.
4. Choose **Import Disabled**. Review the imported rules and enable only the points you intend to use.

Sets contain app-owned definitions, not hit counts, captured values, or runspace names. Source targets are stored as workspace-relative paths. Conditions, trace messages, capture paths, and whether message placeholders are enabled are exported as configured. Check that text before sharing a set.

Script-scoped points require a matching saved file under the workspace folder. Changed or missing source, linked files, and existing targets are skipped. A change to a reviewed target before confirmation cancels the whole import. Console-authored actions and unverified or unsaved source bindings are not exported.
