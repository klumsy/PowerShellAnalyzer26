# PowerShell Analyzer 2026

**Our PowerShell workbench, rebuilt twenty years on. Explore the object pipeline directly from the REPL.**

[Download v1.0.0 for macOS, Windows, or Linux](https://github.com/klumsy/PowerShellAnalyzer26/releases/tag/v1.0.0). See the [release guide](docs/releases/v1.0.0.md) for launch instructions, dependencies, and signing status.

The release ZIPs bundle .NET and PowerShell. Extract the entire ZIP before launching. Installing a separate runtime will not fix files that are missing from the archive. The [v1.1 startup and dependency guide](docs/releases/v1.1.0.md) shows how to check the embedded runtime without opening a window and lists the OS and optional dependencies.

In 2006, when PowerShell was still known as Monad, our workbench took its cues from SQL Query Analyzer. PowerShell's pipeline carries rich objects with types, properties, and nested values, and Analyzer could bind those objects directly to a property grid. The same results could become grouped tables, expandable object trees, charts and graphs, or HTML reports. You could inspect a single value and then zoom back out to see patterns across the whole result set. It brought rich, mixed output to an interactive shell years before Jupyter notebooks made that style of working familiar to a wider audience. [Lee Holmes on the early Monad host](https://www.leeholmes.com/another-big-monad-blogger-splash/)

The original design brought the object pipeline into the REPL (read, evaluate, print, loop). Run a small piece of code, inspect what it returned, and decide what to try next while the result is still in front of you. The numbered shortcuts borrowed an idea from real-time strategy games, where players assign groups of units to number keys and recall them instantly. In Analyzer, the groups are sections of a script. Assign a section with `#region @1` through `#region @9` and run it with the matching shortcut whenever you need fresh feedback.

Use **Run Selection** (`Cmd+Enter` on macOS, `Ctrl+Enter` elsewhere) to submit only the highlighted text. **F7** runs a physical line; **F6** runs the surrounding paragraph. These actions use the active runspace's variables and location without saving the editor buffer. Try the [selection demo](scripts/67-Run-Selection-Demo.ps1).

Use **Edit > Select Paragraph** (`Ctrl+Shift+A`) to review the paragraph before running it. **Expand Selection** and **Shrink Selection** step through PowerShell syntax, from a token to an expression, pipeline, or region. Use `Ctrl+Cmd+Shift+Right/Left` on macOS or `Alt+Shift+Right/Left` on Windows and Linux. These commands affect only the focused editor pane and do not run or edit the script.

PowerShell Analyzer was an early fixture in the community's discussion of what a PowerShell IDE could be. Scott Hanselman was writing about it by June 2006, PowerShell architect Jeffrey Snover highlighted our feature walkthrough in January 2007, and the PowerShell Team included Analyzer in its first-six-months ecosystem roundup. [Hanselman, June 2006](https://www.hanselman.com/blog/free-powershell-ide) · [PowerShell Team, January 2007](https://devblogs.microsoft.com/powershell/powershell-analyzer-the-video/) · [PowerShell's first six months](https://devblogs.microsoft.com/powershell/powershell-hits-a-million-downloads-in-the-first-six-months/)

The original was a Windows Forms application from the .NET Framework 2.0 era. It hosted Windows PowerShell through `System.Management.Automation` and used commercial Actipro and Infragistics controls for editing and data views. The 2026 edition rebuilds that workflow on **.NET 11, PowerShell 7.7, and Avalonia 12**. It targets desktop Windows, macOS, and Linux. Desktop smoke checks include Apple Silicon macOS and the x64 package on Windows 11 ARM64 under emulation. See the [Windows release verification guide](docs/release-verification.md) for the separate x64 release gate.

## What you can do with it

- Edit and run PowerShell in a tabbed workspace with syntax highlighting, shell completions, [linked-field snippets](docs/snippets.md), and a file explorer. Fold multiline blocks, hashtables, and numbered regions.
- Right-click a document tab and choose **Pin Tab** to keep it on the left and protect it from **Close Other Files**. Drag to reorder within the pinned or unpinned group, or use **Cmd/Ctrl+Shift+Page Up/Page Down** on a focused tab. The workspace saves the tab order and pins on a normal quit and in crash checkpoints when recovery is enabled.
- Choose **Edit > Split Editor** or the split icon next to the document tabs to work in two parts of the same draft. Drag the divider to resize. Each pane has its own scroll position and caret, while text, undo, breakpoints, and saving are shared. Run Selection and Debug Selection use the active pane.
- The workspace restores Explorer and Inspector widths and visibility, the editor/output balance, and the split-editor layout after a normal quit. On narrow windows the second editor tucks away until it fits again. **File > Reset Layout** restores the defaults.
- Select several Explorer rows with **Cmd/Ctrl+click**, **Shift+click**, or **Shift+Up/Down**. **Enter** opens up to 24 selected text files without replacing existing drafts. Use **Cmd/Ctrl+Shift+C** to copy their paths, or the context menu to copy workspace-relative paths. Drag, rename, and **Move to Folder** are single-item actions.
- In Explorer, **Cmd/Ctrl+C** copies and **Cmd/Ctrl+X** cuts up to 24 selected files or folders. Paste with **Cmd/Ctrl+V** in the destination, or use the transfer bar for the workspace root. A selected folder includes its children only once. Paste never overwrites. Moves keep unsaved tabs and retarget workspace breakpoints. **Esc** cancels remaining items without undoing completed transfers.
- To bring files into the workspace, copy them in your desktop file manager and choose **Paste Files from Clipboard...** on an Explorer row, or **File > Paste Clipboard Files into Workspace...** for the root. **Cmd/Ctrl+V** on an Explorer row uses the system clipboard when no in-app transfer is staged. Confirm the destination before copying. Originals stay in place and imported files are not opened or run.
- To paste workspace files into your desktop file manager, use **Copy to System Clipboard** from the Explorer row menu or press **Cmd/Ctrl+Alt+C**. This copies file and folder references, not path text or unsaved editor contents, and leaves the workbench's staged cut or copy alone.
- Drag an Explorer file or folder onto another folder, or onto the workspace path to move it to the root. The destination is highlighted before you drop; press **Esc** to cancel. Moves preserve open edits and breakpoint definitions and never overwrite an existing entry.
- Drop local text files from your desktop file manager onto the editor or Explorer to open tabs. Include one folder to make it the workspace root without closing existing tabs. Desktop drops never move, copy, save, or run files.
- In Explorer, use **Move to Trash** or **Move Selected Items to Trash** from the row menu. The shortcut is `Cmd+Backspace` on macOS and `Delete` on Windows or Linux. Review up to 24 files or folders and their affected open tabs before confirming. A selected folder includes selected children only once. **Stop** keeps completed moves and leaves the rest in place. Drafts stay open; recover moved files from system Trash or use **Save As** for a missing original. There is no permanent-delete fallback.
- Explorer shows current parse-issue counts on open PowerShell files and their parent folders, beside the separate unsaved marker. Right-click a PowerShell file or folder and choose **Check Syntax** to scan that scope, including unopened files, without running scripts or importing dependencies. Select an issue and choose **Go to Issue** to open the verified location.
- Use **File > Publish Source** to review a syntax-highlighted snapshot of the current draft or a selection in the active editor pane. Copy as rich text, export standalone HTML or RTF, or open a local browser preview to print or save as PDF. Publishing does not save or run the script. Unsaved edits are visible in the review before anything is copied or written.
- Right-click a source line's gutter or press **Alt+F9** to add or edit its stop condition, hit count, or tracepoint. A stop and a tracepoint can share one line and can be disabled or removed independently. **F9** toggles the stop without removing the trace.
- Tracepoints can capture stored paths such as `$probe.Station` or `$samples[0]['west, spare']` without pausing or running getters. Check **Insert captures into message** to substitute `{0}`, `{1}`, and so on. Existing messages stay literal by default. Try the [tracepoint demo](scripts/97-Tracepoints-Demo.ps1).
- Use **Debug > Statement Breakpoint at Caret** (`Ctrl+Alt+F9`) to stop at a particular assignment or pipeline when multiple statements share a line. It marks the target token and only arms during editor Debug of the reviewed source. Edits leave the rule inactive; undo to the original text, or save and use **Rebind to Caret** in Breakpoints. Try the [statement breakpoint demo](scripts/99f-Statement-Breakpoint-Demo.ps1).
- Use **View > Maximize Editor** or **Maximize Runspace** to give that pane the full center area. **Show Editor and Runspace** restores the previous divider. A PowerShell input prompt automatically brings the runspace back into view.
- Open **Search > Document Outline** (`Cmd/Ctrl+Shift+U`) to navigate regions, functions, types, and methods in the current draft. The sidebar tracks the caret's scope. Enter or double-click reveals the declaration, and Back returns to the starting point.
- Open **Run > Command History** (`Cmd/Ctrl+Alt+R`) to search submitted commands in the selected runspace, including the Debug Console. Recall puts the exact command in the input without running it. Press Down past the newest entry to return to the unfinished draft.
- In an idle command line, press **Ctrl+R** (also **Cmd+R** on macOS), or choose **Run > Quick Command History**. Type to search the active runspace's Console commands, followed by any history you opted to save. **Ctrl+R** or **Up** goes to the next older match; **Down** goes newer. **Enter** recalls for editing, and **Esc** leaves your draft and selection unchanged.
- **Run > Command History Settings** optionally saves future Console commands in your local profile. Choose **Saved commands** in the history picker to search them after relaunch. Saved text is unencrypted. Start a command with a space to keep it out of the saved list, or clear the list in Settings. Editor runs, output, prompt responses, and Debug Console commands are not saved.
- Use **Run > Build Command** to turn a loaded command's parameter set into editable PowerShell. Try `Get-Process`, select `Id`, and enter a process ID under **Id**. Load the preview into an empty REPL input or open it as an untitled script. The builder reads static metadata and quotes literal values; it does not execute the command or overwrite an existing REPL draft.
- Use **Run > Build Script from History** to turn selected Console commands into an untitled PowerShell draft. Review the commands in their original order. Debug Console entries, prompts, and output aren't included. The app neither runs the draft nor writes a script file.
- In **Provider Explorer**, choose **Set Location** on a selected container, or right-click another row and choose **Set as Runspace Location**. The pane shows the owning runspace's actual working location. Other runspaces, the command draft, and results are unchanged.
- Choose **Draft Get-Item in REPL** from a provider row to fill an empty command entry with the exact literal path, without running it. **Copy Get-Item Command** leaves an existing draft untouched.
- Inspect a stored variable, alias target, or function definition from its row menu. Environment values stay hidden until you choose **Reveal Environment Value** for a specific row. These read-only captures do not run scripts or add to the transcript.
- Complete commands, parameters, and literal choices from verified local module files without importing them. Signature Help and Go to Definition use the same source, including local manifests with `NestedModules`, literal recursive loaders, and public file lists exported by `$Public.BaseName`. Try the [nested module demo](scripts/66b-Nested-Module-IntelliSense-Demo.ps1).
- `NestedModules` can also point to another local `.psd1`, including a relative module specification with a version constraint and optional GUID. Completion respects every manifest's export filters and jumps to the original defining file. Try the [nested manifest demo](scripts/66q-Nested-Manifest-IntelliSense-Demo.ps1).
- `Ctrl+Space` can suggest nested result properties shared by all verified records, even across simple `if`/`elseif`/`else` branches and early returns. It reads the source without running the producer. Try the [conditional record demo](scripts/66t-Conditional-Record-Completion-Demo.ps1).
- Type `(` or press **Ctrl+Shift+Space** for method overload help. Calls inside `$()` in double-quoted strings and here-strings are highlighted as code, and the card tracks the active argument without executing the call.
- Press **Alt+F12** on a full named argument, declared alias, or key in a verified single-use splat. Go to Definition jumps to the exact parameter in the draft, helper, module, or companion script without running it. Try the [parameter navigation demo](scripts/66j-Parameter-Definition-Demo.ps1).
- Press **Shift+F12** on one of those arguments to find other verified call sites for the same parameter, or right-click the parameter declaration and choose **Find Parameter Call Sites**. The results include declared aliases and verified splat keys, not positional arguments or inferred abbreviations.
- Put the caret before an obsolete suffix in a .NET member name and press **Ctrl+Space**. If native completion has no matches and the receiver type can be verified, both the editor and command input can replace the full member name without rewriting its arguments. This also works inside executable `$()` expansions.
- Use **Search > Find in Files** (`Cmd/Ctrl+Shift+F`) to search the open workspace, including unsaved changes to open files. Preview matches and jump to their exact line and column.
- Narrow **Find in Files**, **Find in Folder**, or **Replace in Files** with the optional **Files** field. For example, `*.ps1; !tests/**` matches scripts but skips the tests subtree. A bare pattern matches filenames at any depth; paths are relative to the current scope. Use semicolons between patterns, `**` across folders, and `!` for exclusions.
- Use **Search > Find References** (`Shift+F12`) on a function, filter, supported call, or source-local variable. For a variable, the list distinguishes assignments, reads, writes, and splats. **Go to Definition** (`Alt+F12`) jumps to its parameter, preceding direct assignment, or enclosing `foreach` binding. Variable lookup works at a debugger stop without evaluating code. Try the [variable navigation demo](scripts/66i-Variable-Navigation-Demo.ps1).
- Use **Rename Local Variable** from Search or the editor context menu on a variable initialized directly inside a function. You can open the menu from an interpolated use as well as from the assignment. Review the exact edits and apply them to the draft in one undoable step. This does not rename parameters or analyze callers outside the draft. Try the [rename demo](scripts/66l-Local-Variable-Rename-Demo.ps1).
- Use **Search > Call Hierarchy** to browse callers and callees, follow functions in either direction, or jump to an exact call site. The view distinguishes verified literal bindings from same-file source candidates whose runtime binding can differ. Try the [call hierarchy demo](scripts/66h-Call-Hierarchy-Demo.ps1).
- Use **Search > Rename Symbol** on a workspace script function, filter, or verified call. Preview the declaration and verified callers together, then apply them as one undoable draft edit. Module exports and dynamically constructed names are not rewritten.
- Use **Search > Replace in Files** (`Cmd/Ctrl+Shift+H`) to preview literal replacements and choose which files to edit. **Replace...** in **Find in Files** carries over the query, match-case setting, and file filter; you still review a fresh preview. Apply updates editor drafts only. Save or Save All writes them to disk; **Search > Undo Replace in Files** reverts the last batch while its drafts are unchanged and unsaved.
- Open tabs flag files changed or missing on disk without reloading your drafts. **File > External File Changes** checks all open files and takes you to the affected tab. Choose **Review** to compare or merge the disk version, or **Save As** to keep a draft whose original file is missing.
- Relaunch returns to the previous workspace, open documents, and Explorer selection and expanded folders. Restoring Explorer does not open or run the selected file. Missing, linked, and oversized branches are left collapsed.
- Use **Edit > Insert Function Help** (`Cmd/Ctrl+Shift+D` in the editor) to start [native comment-based help](docs/function-help-authoring.md) for the function at the caret.
- Use [live editor parse diagnostics](docs/screenshots/live-editor-diagnostics.png) to jump to syntax issues by line and column. Press `F8` to parse the current buffer without running it.
- Use **Edit > Format Document** (`Alt+Shift+F`) or **Format Selection** to fix PowerShell indentation and spacing. A selection formats only the lines it touches. Formatting preserves line breaks, literals and comments, and is one undoable draft edit. Try the [formatting demo](scripts/68-Formatting-Demo.ps1).
- Save reusable PowerShell with **Edit > Save Selection as Snippet**. **Edit > Snippet Library** lets you search, edit, duplicate, delete, and insert personal templates. List exact source text as optional linked fields, one per line, then press `Tab` to edit them after insertion. Personal snippets are stored locally, and insertion never runs the code.
- In **Snippet Library**, use **Import** to review PowerShell snippets from VS Code or **Export Personal** to write a new `.code-snippets` file. Numbered fields preserve their tab order and linked edits; conflicts and unsupported syntax are shown before importing. See [snippet formats and examples](docs/snippets.md).
- Hover over a loaded command to see its synopsis when local help is available. Use `F1` to open the full PowerShell help view. Try the [command hover demo](scripts/61-Command-Hover-Demo.ps1).
- Choose **Help > Browse PowerShell Help** or **Topics** in the Help tab to find cmdlets, functions, aliases, and concepts. Filter by name or module, press `Enter` to open the selected topic, or use **Refresh** after changing modules. Back and Forward keep separate history per runspace. Local help appears first; bundled systems without `about_Profiles` or `about_Pipelines` can display the Microsoft Learn reference in the native Help pane or open it with **Open Web Help**.
- Use **Sections** to jump to syntax, parameters, examples, or related links. Related PowerShell topics open in the Help tab, and Back restores where you were reading. Copy a code block or use **Open Draft** to review it in a separate unsaved editor without executing it.
- Complete commands, parameters, and literal choices from workspace modules before importing them. Local manifest dependencies declared in `RequiredModules` can supply their own exports, signature help, and source navigation. Try the [required-module demo](scripts/66d-Required-Module-IntelliSense-Demo.ps1).
- A saved workspace script can also declare local modules with `#requires -Modules`. Relative paths use the runspace's current FileSystem location, not the editor file's folder. Try the [script requirements demo](scripts/66e-Script-Requirements-IntelliSense-Demo.ps1) with your runspace at the repository root.
- Workspace modules on `PSModulePath` can be referenced by name as well as path. The editor resolves conventional versioned folders, literal version constraints, and manifest dependencies without importing the module. Try the [named-module demo](scripts/66f-Named-Module-IntelliSense-Demo.ps1).
- A verified named `using module` supplies classes and enums from the module's root script for type and member completion. Verified named or literal workspace paths also provide constructor and method signatures. Type `(` or press **Ctrl+Shift+Space** inside a call to browse overloads and see the current argument without running the module or its constructors. Try the [workspace module types demo](scripts/66g-Workspace-Module-Types-Demo.ps1).
- Complete parameters and literal choices in leading relative script calls like `& './jobs/Deploy.ps1'` and explicit module imports like `Import-Module './tools/Tools.psd1'`. These paths use the selected runspace's current FileSystem location, not the editor directory. Changing location invalidates open suggestions and source links. Try the [relative module demo](scripts/66h-Relative-Module-IntelliSense-Demo.ps1) from the workspace root.
- Press **Ctrl+Space** inside a literal splat hashtable to complete parameter keys or declared `ValidateSet` values for its verified workspace command. This works with local modules, dot-sourced helpers, and companion scripts. Try the [workspace splat demo](scripts/66i-Workspace-Splat-IntelliSense-Demo.ps1).
- Complete nested fields on literal `[pscustomobject]` records in the editor or command bar before running them. This includes quoted property names and fixed indexes into literal arrays. Try region 4 of the [Property Grid demo](scripts/20-Property-Grid-Demo.ps1).
- Complete result members and pipeline property names from a literal .NET `[OutputType]` without running the producer. In the current draft, the editor fills gaps such as correcting a member mid-token when native completion has no match. Verified modules, dot-sourced helpers, and literal companion-script calls also work. Try the [companion script demo](scripts/66o-Companion-Output-IntelliSense-Demo.ps1) or the [standalone draft demo](scripts/66n-Draft-Output-IntelliSense-Demo.ps1).
- Fill keys in a nested literal dictionary or fields in a record stored inside one before running the draft. Type `[` in the editor or press **Ctrl+Space** at a key in either input surface. Tab keeps the closing bracket and surrounding code. Try the [dictionary demo](scripts/66m-Draft-Dictionary-IntelliSense-Demo.ps1).
- Complete literal and calculated `Select-Object` fields and named fields from a `ForEach-Object` block that emits one `[pscustomobject]` record. Use them in downstream property arguments, a simple map initializer, or an indexed row from a draft assignment. The editor and command bar recheck the bindings before accepting a suggestion, without running the draft. Try region `@3` in the [pipeline shape demo](scripts/66p-Pipeline-Shape-IntelliSense-Demo.ps1).
- While paused, use **Ctrl+Space** on an argument in the stopped statement or a verified caller. The editor and both caller consoles can offer literal `ValidateSet` choices from loaded functions and enum values from built-in cmdlets without running custom completers. Tab updates the draft; the paused script is unchanged. Try the [paused completion demo](scripts/91-Paused-Editor-Completion-Demo.ps1).
- Keep several runspaces open. Each has its own console transcript, provider browser, help view, and results.
- Name runspaces by task using the tab menu or **File > Runspaces**. Close idle tabs with their close button, or reset a tab to start a fresh session without closing shared scripts. Stop or detach before closing or resetting a running tab.
- Use **File > Runspaces > Startup Profile** to set a personal prompt, aliases, or functions in fresh workbench runspaces. The profile is off by default and runs only after you enable it, then create or reset a runspace. Saving does not run it or change an existing session. Startup output and errors appear in Console; use **Stop** to cancel. Private debugger sessions do not load the profile.
- Answer `Read-Host`, `Get-Credential`, confirmations, and supported mandatory parameters in the requesting runspace. Forms support typed scalars, masked credentials, and ordered arrays, including paths with commas. The private debugger can ask for input before its first stop. Try the [workbench demo](scripts/62-Interactive-Input-Demo.ps1) or the [private debugger demo](scripts/93-Owned-Debugger-Input-Demo.ps1).
- Follow live pipeline, progress, and diagnostic output. Inspect the original objects in grouped or hierarchical grids and the property pane.
- Click the runspace header's progress bar to see parent and child activities, current operations, and ETAs reported by `Write-Progress`. The list belongs to the selected runspace and closes when its pipeline finishes. Try the [progress demo](scripts/12-Pipeline-Progress-Demo.ps1).
- In the Properties header menu, **Set Comparison Baseline**, then inspect later output and choose **Compare with Baseline**. See changes at captured nested paths, even when both arrays have the same length. Unread values and missing pages are not treated as changes. Try the [nested comparison demo](scripts/22-Compare-Nested-Properties-Demo.ps1).
- In **Properties**, expand an object, array, or map and choose the pencil (or press **Enter**) on an eligible scalar property. The private debugger offers **Set Value** in **Locals > View Value**. References to the same object see the change; a paused edit refreshes Watch without resuming or changing Stop History. Try the [nested inspector demo](scripts/73-Nested-Inspector-Edit-Demo.ps1).
- In **Properties**, use the pencil or **Ctrl/Cmd+Enter** on a supported array, built-in list, or string-key dictionary in a live result, including nested collections. **Edit Items** stages changes before replacing that property with the same CLR collection type. Other references to the original collection keep it. Try `Ctrl+6` in the [nested inspector demo](scripts/73-Nested-Inspector-Edit-Demo.ps1) for `List<T>` and `ArrayList`.
- Mixed collections keep existing objects by reference while you move array slots, rename dictionary keys, or edit neighboring literals. The editor previews stored members without evaluating getters. Try `Ctrl+5` in the same demo.
- Use **Run > Pause Console Scrolling** to read earlier output while the pipeline keeps running. **Follow latest** returns to the live tail. **Run > Save Console Transcript** writes the current runspace's retained text, including collapsed blocks, to a new UTF-8 file. Review it before sharing; displayed commands and output may contain secrets.
- Store a result or a filtered group in a runspace variable from Results Explorer. Reuse the live objects in the next command without rerunning the original pipeline.
- Press **Space** on individual output rows to mark them, then choose **Marked** to review, store the original objects in a variable, or export CSV. Marks follow the current runspace's outputs across sorting, filtering, and grouped or hierarchical views. The list uses original pipeline order and includes marked rows hidden by a filter. Try the [marked results demo](scripts/83-Mark-Pipeline-Results-Demo.ps1).
- Mark two outputs and choose **Marked > Compare** to compare their properties with the earlier output as the baseline. The read-only grid shows nested property, string-key and array-slot changes without rerunning the pipeline or touching the Properties selection. It reads the objects as they are now, not as they were when emitted. For live CLR objects, use `Select-Object` to emit the fields you want to compare.
- Sort, group, and inspect live pipeline output while a large results view updates in the background. The current grid stays usable until the next view is ready. Try the [50,000-row demo](scripts/81-Live-Grouped-Results-Demo.ps1).
- Use **Filter > Column filters** in grouped Results Explorer to keep selected captured values, including values from hidden columns. Choices in one column are alternatives; filters across columns and the ordinary text filter all have to match. Numeric `1` stays separate from text `"1"`. Try the [column filter demo](scripts/85-Filter-Captured-Columns-Demo.ps1).
- In Provider Explorer, press **Ctrl/Cmd+L** to browse a literal path such as `Env:` or a file in a named drive. **Up** (`Alt+Up`) opens the parent within that drive. Back and Forward are per runspace. Drive roots stay fixed, and browsing does not change PowerShell's working location.
- **Summarize Grouped Results** counts matching rows and calculates sums, averages, and ranges from a captured numeric column, even when the groups are collapsed. Open it from **File** or a group row, and copy the summary as CSV without rerunning PowerShell. Try region `@8` in the [grouping demo](scripts/80-Results-Grouping-And-Hierarchy-Demo.ps1).
- Use **Group keys > Group order** to rank sibling groups by matching row count, sum, or average. Groups without captured numbers come last when ranking by a measure. This does not change sorting inside groups. Try region `@9` in the [grouping demo](scripts/80-Results-Grouping-And-Hierarchy-Demo.ps1).
- Use **File > Export Grouped Results as CSV** to save the captured table after a run. The CSV follows the displayed column order and includes rows in collapsed groups. Existing files are never replaced.
- Use **File > Preview Grouped Results as HTML** or **Preview This Group as HTML** from a group row. The report uses captured values in grid order, including collapsed groups and the current column order. **Save HTML** creates a standalone report without overwriting a file. **Close Report** returns to the pipeline's HTML output. The report states how many rows and columns fit; use CSV for larger tables.
- Use **File > Results Layout** to save and reuse a grouped grid's column order, visibility, widths, grouping, group ranking, and row sort rules. When applying a `.psa-layout.json` file, review which columns match and which will be skipped. The file contains column names and settings, not row values or filters. Try the [layout demo](scripts/84-Reuse-Results-Layout-Demo.ps1).
- Use **File > Save Results Snapshot** to keep nested output from an idle runspace, including collapsed branches. **Open Results Snapshot** opens the `.psa-results.json` file as a separate read-only tree without running PowerShell or replacing live results. It preserves known collections and stored values, not live getters or credentials. Review any plain-text data before sharing. Try region `@2` in the [Results Explorer demo](scripts/80-Results-Grouping-And-Hierarchy-Demo.ps1).
- In a reopened snapshot, choose **Compare With...** to compare it with another saved file. Match reordered rows by a captured key such as `StationId` and see changed properties, dictionary entries, or array slots by path. This works after either runspace has closed. Unavailable values are not treated as equal, and missing nested data in a partial file does not prove removal. Try regions `@3` and `@4` in the [comparison demo](scripts/82-Compare-Pipeline-Runs-Demo.ps1).
- **Run > Output History > Compare Runs** shows which captured rows and scalar fields changed without rerunning a pipeline. Match by position or a typed field such as `StationId` to compare reordered rows. Duplicate keys and missing evidence are flagged rather than guessed. Try `Ctrl+1`, then `Ctrl+2`, in the [comparison demo](scripts/82-Compare-Pipeline-Runs-Demo.ps1).
- View formatted XML, render HTML with `Out-PSAhtml` or `ConvertTo-Html`, and plot numeric output with `Out-PSAchart`. Preview rendering runs in the background; the Console and Results Explorer keep the original pipeline output.
- Send a whole XML document or just a selected node to the XML tab. Fold branches in the gutter, or use **Elements** to find an element by name, path, or `id`/`name` attribute and jump to its source.
- In **XML > Elements**, switch to **XPath** for queries such as `//relay[@state='ready']`. Run the query, then select a match and press Enter to reveal the exact element. The picker supports child paths, a leading `//`, wildcards, positions, and simple attribute predicates. Namespace aliases are shown with the results; query `//*` to see them before writing a qualified path.
- Use **Search > Find in Console**, or **Ctrl/Cmd+F** from the Console transcript, to find text in commands and output from the current runspace. Enter and Shift+Enter move between highlighted hits, even in collapsed blocks. Find does not rerun commands or change the command draft.
- If a file changes outside the workbench, use **File > Merge Disk Changes**. It combines independent edits and lets you choose the editor or disk version for each overlapping change. Apply updates the draft only; **Save** writes it. Undo before saving restores the previous draft and its original save guard.
- Chart captured output without rerunning the pipeline. In grouped Results Explorer, use **File > Chart Grouped Results** for all filter matches or right-click a group and choose **Chart This Group**. Choose a label and up to four numeric columns. The chart uses the first 32 matching rows in grid order, including collapsed rows. Try `Ctrl+1` in the [fleet demo](scripts/90-Fleet-Briefing-Demo.ps1).
- Use **Chart actions** to toggle the legend, save the current plot as a 1440 × 900 PNG, or export its values as CSV. This works with pipeline output and charts from captured results, without rerunning the script.
- Debug with breakpoints, stepping, call-stack frames, locals, and pinned watches. **Debug > Pause** requests a stop at a PowerShell step rather than canceling the pipeline. It cannot interrupt a blocked native call, and PowerShell stepping can take precedence over a breakpoint on the same visit. Try the [sensor sweep demo](scripts/99-Debugger-Pause-Demo.ps1).
- While paused, press **Ctrl+Space** in Watch or Quick Watch to complete stored variables, object members, and dictionary keys from the selected frame. **Tab** or **Enter** inserts the suggestion without evaluating it. Press **Enter** again to submit the expression.
- Choose **Value History** in a Watch or pinned Watch row menu to review captured values after stepping or finishing a run. **Set Baseline** shows an older value beside another capture. Both debuggers keep up to 16 successful captures per expression in memory, without reevaluating the watch. Try the [Watch history demo](scripts/99i-Watch-Value-History-Demo.ps1).
- In **Debug > Debug Sessions**, select a paused session and open **Actions...** to inspect its read-only snapshot, continue, or step without changing the active runspace or editor. **Stop Execution...** confirms the exact paused local or private execution; it cannot stop an attached target or a newer stop. **Open Debugger** and **Show Statement** still navigate without resuming.
- Use **Debug > Debug Selection** (`Ctrl+F11`) to step through selected top-level statements, such as a numbered region, without running the rest of the script. Breakpoints and source markers stay on the original lines, and Restart repeats only the selection. Try the [debug selection demo](scripts/99c-Debug-Selection-Demo.ps1).
- Reuse breakpoint definitions across runspaces or matching checkouts with [Breakpoint Sets](docs/breakpoint-sets.md). Imports preserve existing breakpoints and add reviewed definitions disabled.
- **Copy Workspace Breakpoints** in the **Owned Script Debugger** includes enabled command and variable breakpoints scoped to that saved script, as well as verified line breakpoints. Hit counts start fresh in the private run; conditions need approval, and runspace-wide rules and custom console actions stay in the workbench. Try the [named breakpoint demo](scripts/99h-Owned-Named-Breakpoints-Demo.ps1).
- Use **Hits** at a breakpoint stop in either debugger to see which breakpoints PowerShell reported together. **Stop History** retains the captured hit counts and rules after you resume or edit the breakpoints.
- Stop History keeps the latest 32 captures in memory across runs in the same runspace or private debugger, including restarts. Filter by run or pin a recorded frame as a baseline to compare values from two runs without evaluating code or moving the live debugger.
- In a Stop History comparison, select a structured local and press Enter or choose **Compare Members**. See changes by property name, exact stored string key, or array position. Redacted, unread, or uncaptured data is marked rather than guessed. Escape returns to the local list.
- In **Stop History**, **Go to Source** opens a recorded statement when the editor buffer or workspace file still matches the capture, without changing the live debugger frame.
- Select a recorded local and choose **View Members** to browse stored properties, arrays, and dictionary entries after execution moves on. A partial capture shows only what was stored; the viewer cannot run getters or reopen live values.
- Enable **Debug > Break on Errors** for workbench launches in the selected runspace, or check **Break on Errors** before starting a saved script in the private debugger. Inspect locals at the error before continuing. Restart keeps the launch setting, scripts can override the error action, and ordinary Run or REPL commands are unaffected. Try the [error-stop demo](scripts/99b-Break-On-Errors-Demo.ps1).
- Open **Errors** on a transcript entry or in the private debugger's output header to inspect emitted PowerShell errors. The viewer shows the error ID, exception type, reported source and script stack. In the workbench, **Go to Source** requires the unchanged buffer or workspace file. The viewer does not evaluate expressions or infer which error caused a debugger stop.
- At a verified stop in a script or function, use **Locals > View Value > Set Value** for a supported scalar or **Edit Items** for an array or dictionary. Apply refreshes Watches without advancing execution. Collection edits replace the selected variable and leave other references to the original unchanged. Try the [script locals demo](scripts/99e-Edit-Script-Locals-Demo.ps1) or [paused collections demo](scripts/99d-Edit-Paused-Collections-Demo.ps1).
- **Run > Run with Arguments** and **Debug > Debug with Arguments** launch the current script with typed values and an optional PowerShell working directory. Save named profiles for a file-backed script, then explicitly load one to review or launch it after restarting the app. These profiles are local plain text, so don't save secrets. Debug Restart uses the settings of the active launch, not a later profile edit. Try the [script launch demo](scripts/93a-Script-Launch-Demo.ps1).
- The **Owned Script Debugger** uses **Launch Settings** to review those same saved profiles or enter one-off arguments. **Use Settings** configures the private invocation without running it. **Start** and **Restart** use the captured settings without changing the workbench runspace's location, command draft, or history.
- **Debug > Remember Watch Expressions** restores Watch lists and pins after restarting. Workbench lists belong to runspace slots; private lists belong to saved script paths. It saves only definitions and enabled states, not values, and never evaluates an expression on restore. Expressions are local plain text, so don't include secrets. **Stop Remembering** removes the saved definitions without changing live watches.
- Use **Debug > Local Runspaces** from an idle tab to attach to another local PowerShell process. Step, browse read-only Locals on the captured call stack, or explicitly evaluate code in the stopped frame using Debug Console. Select a local and press `Enter` to expand stored arrays, maps, and property bags. Detach leaves the external script running. The process must expose a PowerShell host pipe and be accessible to your account. Try the [attach demo](scripts/99a-External-Process-Attach-Demo.ps1).
- At a verified local stop, select a variable in **Locals** and press `Enter` to browse stored properties, arrays, and hashtables without running getters. Select a stored member and choose **Add to Watch** or **Pin** to track it through later stops. Try the [structured locals demo](scripts/92b-Debugger-Structured-Locals-Demo.ps1).
- At stops and on frame changes, Watch refreshes literals and supported stored values. Other expressions, including property getters, require explicit evaluation, which can change runspace state. Paused watch results stay in Watch, not the Debug Console or Results.
- Open **History** beside Call Stack in either debugger to review the executing frame or a captured caller. Pick a frame and choose **Set Baseline**, then select another recorded frame to compare locals side by side. Clipped or redacted values are marked **Not compared**. Review works after the script finishes and never rewinds or resumes it. Try the [caller history demo](scripts/99g-Debugger-Caller-History-Demo.ps1).

## See the workbench in action

All four screenshots use [the Fleet Briefing demo](scripts/90-Fleet-Briefing-Demo.ps1). Open it in the editor and press `Ctrl+1` to load the synthetic fleet objects. Then run the other numbered regions in the same runspace and switch to the matching output tab. [More demos](scripts/README.md)

![Grouped fleet objects above a syntax-highlighted PowerShell script, with the nested worker pool open in the property inspector](docs/screenshots/workbench-objects.jpg)

*`Ctrl+1`: Group the live results by tier and drill into a worker pool without leaving the REPL.*

![Syntax-highlighted rollout manifest above the PowerShell region that generated it](docs/screenshots/workbench-xml.jpg)

*`Ctrl+2`: Turn the same objects into a rollout manifest and inspect it in the XML tab.*

![Native column chart showing p95 latency for seven services above its PowerShell pipeline](docs/screenshots/workbench-chart.jpg)

*`Ctrl+3`: Pipe `Name` and `P95Ms` to `Out-PSAchart` to compare service latency.*

![Fleet rollout briefing rendered in the HTML tab with metric cards, capacity bars, and a watch list](docs/screenshots/workbench-html.jpg)

*`Ctrl+4`: Generate a deployment briefing with HTML and CSS, then render it in the workbench with `Out-PSAhtml`.*

## The original Windows workbench

These screenshots show where the rewrite's layout and object-first REPL came from: a console above the script editor, a property grid alongside it, and dedicated views for the same pipeline output.

![Original PowerShell Analyzer console, XML script, and property grid](docs/screenshots/original-console.png)

*The original REPL: script below, console above, and the live XML object's properties on the right.*

![Original PowerShell Analyzer hierarchical Results Explorer and Object Collection Editor](docs/screenshots/original-results.png)

*The original Results Explorer drilling into nested collections and hashtables.*

![Original PowerShell Analyzer 3D stacked chart and property inspector](docs/screenshots/original-chart.png)

*The original Chart tab, fed by piping process metrics to `Out-PSAchart`.*

## How it is put together

| Project | Responsibility |
| --- | --- |
| [App](src/PowerShellAnalyzer.App/) | Avalonia views and view models for the editor, debugger, inspector, and workbench. |
| [Application](src/PowerShellAnalyzer.Application/) | Session contracts and models, object projections, command editing, and presentation services. |
| [PowerShell](src/PowerShellAnalyzer.PowerShell/) | Embedded runspace host, execution and stream events, completion, help, providers, and debugging. |
| [Infrastructure](src/PowerShellAnalyzer.Infrastructure/) | File workspace and snippet storage services. |
| [Tests](tests/PowerShellAnalyzer.Tests/) | Unit tests, real-runspace integration tests, and headless Avalonia UI tests. |

Runspace work happens away from the UI thread. The host streams events to the workbench and retains live PowerShell objects for the inspector, grids, and charts. Dependency injection connects the desktop app to the host and services. The legacy source is a reference for behavior and is excluded from this repository. [Project specification](PowerShell26Spec.md)

## Build, run, and test

Install the [**.NET 11 SDK**](https://dotnet.microsoft.com/en-us/download/dotnet/11.0) for your machine's architecture. [global.json](global.json) sets the SDK baseline to **11.0.100**. NuGet restores the PowerShell engine and Avalonia packages. The app runs with the embedded engine; a separate PowerShell installation is only needed for tests that launch it and the optional rule analysis below.

```sh
git clone https://github.com/klumsy/PowerShellAnalyzer26.git
cd PowerShellAnalyzer26
dotnet restore PowerShellAnalyzer26.sln
dotnet build PowerShellAnalyzer26.sln --no-restore
dotnet run --project src/PowerShellAnalyzer.App --no-build
```

For the full suite, install [PowerShell 7.7](https://github.com/PowerShell/PowerShell/releases/tag/v7.7.0) and put it ahead of any older `pwsh` on `PATH`. The cross-process debugger tests launch that executable rather than the embedded SDK. Then run:

```sh
pwsh --version
dotnet test PowerShellAnalyzer26.sln -c Release
```

The starter snippets and test fixtures are included in the clone. The app writes scratch debug scripts, HTML previews, and chart exports to its `PowerShellAnalyzer26` directory in your local application data. Tests keep their local artifacts under `Agentworking/`, which Git ignores along with build outputs and test results.

To reproduce the binary ZIPs on macOS, install [`jq`](https://jqlang.org/download/) and the Xcode command-line tools, make sure the pinned .NET SDK is on `PATH`, and run `bash eng/package-release.sh`. It cross-publishes the three self-contained builds and writes the archives and SHA-256 checksums under `artifacts/releases/<version>/`. The macOS bundle is ad-hoc signed, not notarized.

See [desktop release verification](docs/release-verification.md) for the Windows checks, the native workbench smoke, and the isolated Linux keyboard replay.

### Optional ScriptAnalyzer rules

**Search > Problems > Analyze** can check open tabs or the workspace folder with selected built-in rules for aliases, unused parameters, empty catch blocks, null comparisons, and other common issues. The app uses a separate `pwsh` on its `PATH`, with profiles disabled. Install the trusted [PSScriptAnalyzer module](https://github.com/PowerShell/PSScriptAnalyzer) in that PowerShell:

```powershell
Install-Module -Name PSScriptAnalyzer -Scope CurrentUser
Get-Module -ListAvailable PSScriptAnalyzer
```

The app does not install anything, run the scripts being checked, load custom workspace rules, or apply fixes automatically. **Review Fix** shows the exact replacement for supported findings. Applying it changes only the unsaved draft and can be undone. Some dependency declarations are omitted and unsupported contexts are skipped. Syntax checking still works without the module. PSScriptAnalyzer is [MIT-licensed](https://github.com/PowerShell/PSScriptAnalyzer/blob/main/LICENSE) and is not bundled.

### Avalonia and optional Developer Tools

Avalonia supplies the desktop UI, themes, and native HTML viewer. Native HTML uses the system's WKWebView on macOS, WebView2 on Windows, or an available WebKit backend on Linux. The HTML tab has an inline fallback. See Avalonia's [supported platforms](https://docs.avaloniaui.net/docs/supported-platforms) and [native web prerequisites](https://docs.avaloniaui.net/docs/app-development/embedding-web-content#platform-prerequisites).

On minimal Linux installations, Skia also needs Fontconfig and an installed font, even for headless UI tests. On Debian or Ubuntu, install `libfontconfig1` and `fonts-dejavu-core`; on Fedora, install `fontconfig` and `dejavu-sans-fonts`.

The normal build and app launch require no Avalonia account, license key, or commercial controls. For optional live UI inspection, install DevTools matching the app's diagnostics bridge:

```sh
dotnet tool install --global AvaloniaUI.DeveloperTools --version 2.2.3
```

Make sure the global .NET tools directory is on `PATH` (`$HOME/.dotnet/tools` on macOS and Linux). Run the app and press `F12`, or start `avdt` first. Activate the DevTools window with your Avalonia Portal account and an eligible Community or paid license. The standalone tool and its MCP features have their own terms. [DevTools setup](https://docs.avaloniaui.net/tools/developer-tools/installation) · [Licensing FAQ](https://docs.avaloniaui.net/tools/faq) · [MCP licensing](https://docs.avaloniaui.net/tools/developer-tools/mcp)

## Dependencies and licenses

The **2026 rewrite** is licensed under the [MIT License](LICENSE). Third-party packages, the vendored grid, and the Avalonia template icon retain their own terms.

| Direct dependency | Version | License / terms |
| --- | --- | --- |
| [Microsoft.PowerShell.SDK](https://www.nuget.org/packages/Microsoft.PowerShell.SDK/7.7.0) | 7.7.0 | MIT |
| [Microsoft.Extensions.Hosting](https://www.nuget.org/packages/Microsoft.Extensions.Hosting/11.0.0) | 11.0.0 | MIT |
| [Avalonia](https://www.nuget.org/packages/Avalonia/12.2.0), [Desktop](https://www.nuget.org/packages/Avalonia.Desktop/12.2.0), [Fluent theme](https://www.nuget.org/packages/Avalonia.Themes.Fluent/12.2.0), [Inter package](https://www.nuget.org/packages/Avalonia.Fonts.Inter/12.2.0) | 12.2.0 | MIT for the packages. Inter font is SIL OFL 1.1. |
| [AvaloniaEdit](https://www.nuget.org/packages/Avalonia.AvaloniaEdit/12.0.0) | 12.0.0 | MIT |
| [Avalonia DataGrid](https://www.nuget.org/packages/Avalonia.Controls.DataGrid/12.1.2), [Avalonia WebView](https://www.nuget.org/packages/Avalonia.Controls.WebView/12.1.2) | 12.1.2 | MIT |
| [Vendored TreeDataGrid](vendor/Avalonia.Controls.TreeDataGrid/) | Source with local compatibility updates | [MIT notice](vendor/Avalonia.Controls.TreeDataGrid.LICENSE.md) |
| [AvaloniaUI.DiagnosticsSupport](https://www.nuget.org/packages/AvaloniaUI.DiagnosticsSupport/2.2.3) | 2.2.3 | Avalonia's diagnostics bridge. See the [vendor terms and build-use FAQ](https://docs.avaloniaui.net/tools/faq#can-everybody-build-project-referencing-avaloniauidiagnosticssupport-even-without-a-license). |
| [Avalonia PropertyGrid](https://www.nuget.org/packages/bodong.Avalonia.PropertyGrid/12.1.1.1) | 12.1.1.1 | MIT |
| [CommunityToolkit.Mvvm](https://www.nuget.org/packages/CommunityToolkit.Mvvm/8.4.0) | 8.4.0 | MIT |
| [LiveCharts2 for Avalonia](https://www.nuget.org/packages/LiveChartsCore.SkiaSharpView.Avalonia/2.2.0) | 2.2.0 | MIT |
| [HtmlAgilityPack](https://www.nuget.org/packages/HtmlAgilityPack/1.11.71) | 1.11.71 | MIT |
| [System.Reactive](https://www.nuget.org/packages/System.Reactive/5.0.0) | 5.0.0 | MIT |
| [Avalonia.Headless.XUnit](https://www.nuget.org/packages/Avalonia.Headless.XUnit/12.2.0) | 12.2.0 | MIT |
| [Microsoft.NET.Test.Sdk](https://www.nuget.org/packages/Microsoft.NET.Test.Sdk/18.12.0), [Coverlet collector](https://www.nuget.org/packages/coverlet.collector/6.0.2) | 18.12.0, 6.0.2 | MIT |
| [xUnit v3](https://www.nuget.org/packages/xunit.v3/3.2.2), [Visual Studio runner](https://www.nuget.org/packages/xunit.runner.visualstudio/3.1.5) | 3.2.2, 3.1.5 | Apache-2.0 |

See the [third-party inventory](THIRD-PARTY-NOTICES.md) for the restored package graph, including transitive packages and links to version-specific license metadata. Follow the notices in the upstream packages when redistributing binaries, especially native graphics libraries and fonts.
