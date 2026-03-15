# AGENTS.md

## Canonical Spec
- [`PowerShell26Spec.md`](/Users/karlprosserpp/dev/PowerShellAnalyzer26/PowerShell26Spec.md) is the canonical project specification for this repository.
- Treat that file as the source of truth for scope, constraints, architecture goals, and parity requirements.
- Re-read and refer back to it before making major implementation decisions, plans, or tradeoff calls.
- If work in the repo appears to conflict with the spec, raise the conflict explicitly and resolve in favor of the spec unless the user says otherwise.
- [`referencescreenshots`](/Users/karlprosserpp/dev/PowerShellAnalyzer26/referencescreenshots) is a supplementary visual reference for layout and screen relationships from the original product. Preserve the overall structure it shows, but modernize the look and feel for Avalonia.

## Working Rules
- Keep implementation aligned with the spec's rewrite goals: .NET 9, PowerShell 7.5.x, Avalonia, clean separation of UX and functionality, strong DI, and extensive testing.
- Do not copy code from the legacy reference app in [`MSHAnalzyer`](/Users/karlprosserpp/dev/PowerShellAnalyzer26/MSHAnalzyer); use it only for feature behavior and general UI reference, as required by the spec.
- Maintain an `/Agentworking` folder for working notes, plans, utilities, and tracking artifacts when doing substantial work, per the spec.
- Keep a lessons-learned markdown file updated during the project, per the spec.
- Keep runspace/runtime work separated from the UI thread: the Avalonia layer should consume services, projections, and events rather than directly owning or blocking on PowerShell operations.
- Preserve the `#region @1..@9` hotkey execution feature.
- Implement a classic IDE-style debugger using current PowerShell debugging APIs.
- Treat IntelliSense parity as full-shell completion parity: cmdlets, parameters, variables, aliases, PowerShell object members, and .NET static/instance members must all work from the editor and command surfaces.
- Keep the document workspace evolving toward full IDE parity: collapsible file explorer, multi-document tabs, open/save/save-as flows, and visible dirty-state tracking are now explicit requirements from the spec.
- Keep the shell evolving toward a compact VS Code-like workbench: no wasteful permanent rails, grid-first data panes, compact tabs/toolbars, and splitter-resizable panes across sidebar, runspace/results, editor, and inspector surfaces.
- Avalonia Accelerate Community Edition is allowed in this OSS rewrite where it materially improves the result.
- Use the official Avalonia Developer Tools diagnostics support path in the app so Dev Tools can attach cleanly. Keep the in-app `F12` workflow and related help text current.
- If an official Avalonia commercial component still requires an `AvaloniaUILicenseKey` that is not configured in the repo, prefer a documented OSS-safe fallback over leaving the tree broken. Record that tradeoff explicitly.
- Treat UI inspection and verification as a first-class engineering requirement: build the app so the agent can render it, capture screenshots/artifacts, and drive it through repeatable UI automation tests.
- Keep the in-app help/shortcut reference up to date whenever hotkeys, focus behavior, transcript navigation, or core workflow UI changes.
- Make git commits when it makes sense: checkpoint meaningful, verified slices of work so progress is preserved in sensible increments instead of accumulating as one large uncommitted change.

## Execution Expectation
- This project is intended to continue until feature parity can be demonstrated, so prefer incremental progress with verification over partial speculative work.
- Do not treat the work as complete until all major parity slices are implemented and verified by extensive unit tests, integration tests, and UI-driven automated tests.
