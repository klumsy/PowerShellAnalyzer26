# Demo Scripts

These scripts are meant to show off the main PowerShell Analyzer surfaces from the file explorer.

- `00-RegionHotkeys-Demo.ps1`: one file with `#region @n` blocks for hotkey execution.
- `10-Results-Explorer-Demo.ps1`: wide object output for the results grid.
- `20-Property-Grid-Demo.ps1`: `Ctrl+1` produces nested properties. Run `Ctrl+2` and choose **Pin Property** on `Reading`, then use **Set Comparison Baseline** in the Properties header menu. Run `Ctrl+3` to see the new reading stay at the top, or choose **Compare with Baseline** to see changed, new, and removed fields.
- `21-Collection-Editor-Demo.ps1`: `Ctrl+1` emits two stations sharing the same typed array. Select North Ridge in Properties and click the pencil on **Readings**. Move 9 above 7, edit it to 10, and Apply. North Ridge becomes `4, 10, 7`; South Ridge stays `4, 7, 9`. Try Cancel first to see that staging makes no changes.
- `30-Html-Report-Demo.ps1`: sequential `Write-Host` output for the console transcript. For HTML output, use region `@3` in the hotkey demo.
- `40-Xml-Demo.ps1`: formatted XML output.
- `50-Chart-Demo.ps1`: **Ctrl+1** plots ticket outcomes by month. Try Stacked column and Stacked bar; Data and CSV distinguish a missing value from zero. **Ctrl+2** plots measured values at uneven X coordinates; switch from Scatter to Line to see the same coordinates connected.
- `60-Help-And-Html-Demo.ps1`: rich help HTML through `Get-HelpAsHtml`.
- `61-Command-Hover-Demo.ps1`: press `Ctrl+1` to load a demo function with local help. Hover over its call in the second region to see its synopsis, press `F1` for the full help view, or press `Ctrl+2` to inspect its station records.
- `62-Interactive-Input-Demo.ps1`: `Ctrl+1` names a report, `Ctrl+2` asks whether to mark it reviewed, `Ctrl+3` collects masked input, and `Ctrl+4` demonstrates `Get-Credential`. `Ctrl+5` asks for typed parameters, `Ctrl+6` demonstrates a default and an optional field, `Ctrl+7` collects a mandatory credential beside a report count, and `Ctrl+8` accepts ordered arrays of stops and readings. Use made-up text for the masked examples; none sign in or print passwords.
- `63-Index-Key-Completion-Demo.ps1`: run **Ctrl+1** to load the lookup. In the second or third region, replace `['North station'` with `[` while leaving the closing bracket. Choose **O'Brien dock** and press **Tab**. Try both forms in the command bar: `$stationMap[` and `${stationMap}?[`.
- `64-Draft-Splat-Completion-Demo.ps1`: before running, replace `@briefing` with `@` on the last line, then choose `@briefing` and press **Tab**. For key completion, press **Ctrl+Space** just after `Out` in `'OutputColor'`. The explicit `-Dock` argument narrows the keys to the station parameter set. Run the script to inspect the briefing object.
- `65-Literal-Overload-Help-Demo.ps1`: put the caret after the first argument of `[Math]::Max` and press **Ctrl+Shift+Space**. Switch between `17` and `17.5` to see the card follow integer and double overloads. Before running the file, try the same shortcut inside `$psaRelayLabel.Append(...)` in region `@3` to see the **Editor draft** hint.
- `66-Local-Module-Completion-Demo.ps1`: open the project folder and this file without running it. Press **Ctrl+Space** just after `North` in `'North Harbor'` and pick **North Ridge**. Use **Ctrl+Shift+Space** on a command argument to see the signature, or **Alt+F12** on the command name to open its declaration in `RouteDispatch.psm1`. None of these actions imports the module.
- `66a-Local-Module-Pipeline-Demo.ps1`: try the same editor actions in `process` after a literal import in `begin`. **Shift+F12** on the command finds verified call sites. Run the full script afterward to see the dispatch plan.
- `66b-Nested-Module-IntelliSense-Demo.ps1`: **Ctrl+Space** after `North` shows station names before you import anything. **Alt+F12** on `Get-PSASignalReading` opens its file under `SignalSurvey/Modules/Public/Readings/`. The loader collects public and private files separately, then exports `$Public.BaseName`. Try completion on `SignalSurvey\Get-PSASignal`: the private loss helper is not offered. Run the demo afterward to see both public commands in action.
- `66c-Companion-Script-IntelliSense-Demo.ps1`: without running it, use **Ctrl+Space** after `North` to select a station from the companion script, **Ctrl+Shift+Space** to view its parameter set, and **Alt+F12** on the quoted path to open its `param` block.
- `70-Provider-And-Files-Demo.ps1`: filesystem/provider-focused objects.
- `80-Results-Grouping-And-Hierarchy-Demo.ps1`: mixed and nested results. Run `Ctrl+4`, switch to Hierarchy, and expand the root, dictionary key `0`, and list index `0` to compare the Key/Value and Index/Class/Contents layouts. `Ctrl+5` demonstrates Load more in a 58-key dictionary. `Ctrl+7` emits North relay twice: expand the second occurrence's Details map and use **Reveal in Grouped Results** on **State** to select that exact output row.
- `90-Fleet-Briefing-Demo.ps1`: one synthetic fleet dataset for the Results Explorer, property grid, XML viewer, native chart, and styled HTML briefing. Run `Ctrl+1` first, then `Ctrl+2` through `Ctrl+4`; select the corresponding output tab.
- `91-Paused-Editor-Completion-Demo.ps1`: break on a marked member expression, run with **F5**, then use **Ctrl+Space** and **Tab** to complete the member without executing it. For stored dictionary keys, break on `${stationMap}?['North station']`, erase just the quoted key, then use **Ctrl+Space**, **Down**, **Tab** to insert `'O''Brien dock'`. Try `${stationMap}?[]` in the Debug Console at the same stop.
- `92-Debugger-Array-Preview-Demo.ps1`: set a breakpoint on `$average` and press `F5`, or start the saved script with **Debug > Start Owned Script Debugger** and step **Over** three times. Inspect `Readings`, `Stations`, and `Warnings` in Locals for a long numeric array, mixed values, and an empty array. Choose **View Value** to read the whole captured preview or press `Ctrl/Cmd+C` in Locals to copy its details.
- `92a-Owned-Debugger-Nested-Locals-Demo.ps1`: set the marked breakpoint and open the saved script with **Debug > Start Owned Script Debugger**. In Locals, select `snapshot`, press **Enter**, and expand **Sensors** and **[0]**. Select **Reading** and click **Pin** to track it in Watch. Press **F10** to see its new capture. In Call Stack, select the caller to compare its own `snapshot`.
- `93-Owned-Debugger-Input-Demo.ps1`: open the clean, saved file and choose **Debug > Start Owned Script Debugger**. Start the script, enter a dock name and a reading count, and choose `False` for a draft. The debugger stops at the first statement after the form is submitted. Continue for a separate note prompt, then check the report in the private Output pane.
- `95-Conditional-Debugger-Demo.ps1`: set a breakpoint at the marked `$status` assignment in `Invoke-PSAFleetProbe`. In **Debug > Breakpoints > Condition**, enter `$Request.Name -eq 'Gateway' -and $latency -ge 100`. Press `F5`; it should stop only for the 146 ms request. Select `$latency` in the editor and use `Shift+F9` to evaluate and pin it. Continue, then open Results Explorer and press `Enter` on a result to drill into its tags.
- `94-Breakpoint-Hit-Rules-Demo.ps1`: set a line breakpoint on the standalone `$reading` with `F9`. In **Debug > Breakpoints > Stop Rules**, choose **Every Nth hit**, enter `2`, and set `$reading.Signal -gt 75` as the condition. Press `F5`; only sample 4 satisfies both rules. Use a fresh breakpoint to start counting again from zero.
- `96-Breakpoints-Demo.ps1`: in **Debug > Breakpoints**, add a command breakpoint on `Invoke-CollectReading` and a variable breakpoint on `$reading` with **On write**. Press `F5` once to see the command stop, then again to see the variable stop. The debugger identifies each trigger; the manager shows the hit counts.
- `97-Tracepoints-Demo.ps1`: press `F9` on the marked object expression in `Invoke-StationScan`. Select that breakpoint in **Debug > Breakpoints** and configure a tracepoint with message `Station scan` and variables `station, latencyMs, state`. Press `F5`, then open **Results Explorer > Trace** to compare the three captures. Turn off Trace to see the unchanged pipeline output.
- `98-Debugger-Locals-Demo.ps1`: press `F9` on both marked `$null = $state` lines. At the first `F5` stop, right-click `$state` in the first marked line and choose **Pin Watch in Editor**. At the second stop, select a changed local and use **View Value** to see its previous capture. Add and pin `$stationNote`, then select its Watch row and press **Enter** to read the multiline capture. Continue to see the locals reset for the next invocation and the pin retain its last value.
- `99-Debugger-Pause-Demo.ps1`: press `F5` with no breakpoints, then choose **Debug > Pause** while the sensor sweep is running. The request waits for the current sleep to finish. Inspect `$reading` before the `State` assignment, step with `F10`, and continue with `F5` to see the completed records in Results Explorer.
- The same saved script works with **Debug > Start Owned Script Debugger**. Confirm its path, step through the first statements, then choose **Detach**. The sweep finishes in the separate tool window's Output pane. Its variables and output do not enter your workbench runspace.
- `99a-External-Process-Attach-Demo.ps1`: from a separate terminal at the repository root, run `pwsh -NoProfile -File ./scripts/99a-External-Process-Attach-Demo.ps1`. In **Debug > Local Runspaces** select the printed PID, then its runspace and **Attach Debugger**. Inspect `$signal` in Locals or the Debug Console, step with **F10**, then detach to see the sweep continue in the terminal.
- `99c-Debug-Selection-Demo.ps1`: select the complete `#region @3` block. Press **Ctrl+F11** and step with **F10** to inspect `$reading` in Locals. Continue to the end with **F5**; the messages outside the region are not emitted. While paused, **Ctrl+Shift+F5** restarts just the selected block.

Recommended first file:

```powershell
scripts/00-RegionHotkeys-Demo.ps1
```

Then use:

- `Ctrl+1` for `Results`
- `Ctrl+2` for `Properties`
- `Ctrl+3` for `HTML` using the data from `Ctrl+1`
- `Ctrl+4` for `XML`
- `Ctrl+5` for `Chart`
- `Ctrl+6` for `Help HTML`
