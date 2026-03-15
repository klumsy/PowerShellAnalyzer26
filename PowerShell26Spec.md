## Powershell Analyzer 2026 - rewrite
 in the folder /mshanalyzser there is a 20 year old reference application we want you to reimplmeent.
 - USE THE ORGINAL PROJECTG FOR FUNCTIONAL AND GENERAL UI LAYOUT , but DO NOT USE ITS CODE , NOR COPY ITS BAD CODE STYLES.
 - The old is dotnet 2/3 with Poweshell 2, using propriatary winforms controls  and windows only
 - Use Dotnet 9 with the latest stable crossplatform PowerShell 7.5.x, with the UI in Avalonia.
 - Avalonia Accelerate Community Edition is allowed for this OSS rewrite.
 - You should make sure to decouple functionality from the UX
 - You should use good dependency Injection , and extensive test coverage, both unit tests, tests with mocking of the various layer, and integration tests.
 - You should implement all the main features, a PowerShell Host, Editor with intellisense and snippets, the textual output , the propertygrid (you can't use the dotnet winfroms one, so you'll have to look at suitable grid controls), the XML, HTML, Table, and Grouped Table output
 - Add a collapsible file explorer pane on the left of the document workspace, similar in spirit to VS Code's "Open Folder" flow. It must support opening a folder, browsing expandable/collapsible directories, clicking files to load them into editor tabs, and showing which open files have unsaved changes.
 - Add document/file workflow commands for open file, open folder, save, and save as, with menu integration and modern cross-platform shortcuts.
 - IntelliSense acceptance criteria must cover not only cmdlet names and parameters, but also variables, aliases, PowerShell object members, and .NET static and instance methods/properties/fields/events surfaced through PowerShell completion.
 - DON'T TRY to implement python/ironpython, thats one thing to skip
 - The way you implement a Pushpay Host and deal with Runspaces is DIFFERENT with current APIs than the old ones used, follow the new pattern
 - Runspace execution, completion, formatting, help, provider queries, and debugger work must stay off the UI thread and be isolated behind services/events so the Avalonia UI is not tightly bound to PowerShell runtime state.
 - Make sure UI is never blocked - Background streaming to the UI
 - Make sure the pipeline STREAMs rather than just returnign the final results to the app
 - Make sure to hook into the Progress system, and have the progress bar showing in the UI window for write-progress 
 - You'll likely need to find some good avolonia controls for the grips and grouped grids, the charts, and the syntax editor
 - The general layout and pane structure should stay recognizable relative to the original, but the visual design should be idiomatic modern Avalonia rather than a WinForms clone.
 - The `referencescreenshots` folder is a visual reference for layout and screen relationships. Use it to preserve structure, not old styling.
 - Preserve the `#region @1..@9` hotkey execution feature from the original.
 - Add a classic IDE debugging experience using the newer PowerShell debugger APIs. This must include step by step debugging rather than just running scripts.
 - Hard acceptance criterion: the UI must be built and verified in a way that the agent can inspect it directly, generate screenshots/artifacts, and exercise it through UI automation tests rather than relying only on manual inspection.
 - Hard acceptance criterion: do not consider the project complete until all major parity slices are implemented and verified through extensive unit tests, integration tests, and UI-driven automated tests.

- use an /Agentworking folder, and create and update as many markdown files you need to organize your work, also feel free to create python scripts for utilities you may want to make as you go, and create as many DuckDB databases there, if you want to use a DB to track things
- Keep a lessons learnt MD and update as you learn things 
- This is an extensive project. Keep going and don't return until you can prove you have feature parity
