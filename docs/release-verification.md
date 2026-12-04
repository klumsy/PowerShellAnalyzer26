# Desktop Release Verification

The [Windows release check](../.github/workflows/windows-release-check.yml) exercises the package and workbench on a Windows x64 runner:

- Check the release launcher in a scratch package with no installed runtime on `PATH`. Missing .NET and PowerShell payload files produce a named error before either runtime loads. A complete package runs an embedded pipeline; a corrupt PowerShell manifest fails with repair instructions. Neither check opens a window.
- Run the workbench integration and Avalonia Headless tests on Windows. These cover the embedded PowerShell runtime, IntelliSense, debugger, results, and workspace workflows.
- Launch the self-contained `win-x64` executable on the Windows desktop. The smoke test uses Windows UI Automation to set the command box, invoke Run, read the evaluated result from the live transcript, and close the app normally.
- Run a separate native-backend workbench smoke with the production controls and embedded PowerShell. It tests completion, exact editor selections, debugger steps, pinned Watch refresh, same-line stop and trace rules, typed results, Properties alignment, and native HTML including a streamed `ConvertTo-Html` page. In the private debugger it completes a literal choice in the selected caller, verifies that Tab does not execute it, then edits a nested property and checks that the pinned Watch refreshes without resuming.
- Run a non-debugger workbench replay with the packaged module directory. It checks native editor, result filtering, property navigation, Explorer, provider, and WebView workflows without OS-level key injection.
- Run the compact workbench replay at its minimum window size. It verifies control alignment and hit targets, then searches a virtualized 2,048-object capture and confirms the exact target and property value in Properties.
- Run a separate native workspace-file replay for concurrent background disk probes and saves, external sharing violations, save conflicts, draft-only merge, encoding-preserving saves, and switching folders without losing a dirty tab.
- Replay the shipped SignalSurvey project with Win32 editor and REPL keys. Verify module parameter completion, the signature's helper origin, exact source navigation and return, explicit save, and execution of the unsaved draft from another directory. A separate comparison stage uses Win32 text and keyboard input to reach an offscreen captured field, copy its original whitespace, and return to the same row without altering live output.
- Replay Windows keyboard input in the published executable. [Win32 SendInput](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-sendinput) sends scan codes through Windows; UI Automation only observes the owning window, focus and status. The replay checks Ctrl+Space/Tab and Save against exact file contents, then checks F6/F7, all nine regions, command/editor focus, exact selection, and the F9/F5/F10/Continue sequence with separate execution witnesses. The multiline REPL stage verifies Shift+Enter, interior-line editing and completion, one submission, exact PowerShell history, and compact sizing after execution.
- Replay the Windows Shell Open Folder, Save As, and Open File dialogs in the published executable. It checks app-owned dialogs, verifies the exact workspace path through accessibility metadata, tests cancellation, and checks the selected paths and saved bytes without changing the source file. Save As requires an exact filename readback. Open File selects the exact fixture in the shell file list, and the final workspace checkpoint confirms both full paths.

The workflow runs on pull requests and pushes to `main` or a `codex/v*` release branch.

The [Linux release check](../.github/workflows/linux-release-check.yml) separately targets Ubuntu 24.04 x64 on relevant changes or manual dispatch. It checks the bundled runtime without relying on an installed .NET or PowerShell, exercises the launcher with X11 keyboard input and GTK file pickers, and uses a byte-matched desktop harness for large Results and Provider grids and the WebKit HTML viewer. Download `linux-release-evidence` for the logs, assembly hashes, reports and screenshots. This gate does not exercise native Wayland, a desktop portal, or the debugger.

Download the `windows-release-evidence` artifact for the TRX, `native/native-smoke.json`, `desktop/desktop-smoke.json`, `keyboard/native-keyboard.json`, `workspace-pickers/native-workspace-pickers.json`, and `project-workflows/desktop-smoke.json`, with package logs and available screenshots. The workspace navigation and restart scenarios have their own reports under `native-workspace-navigation` and `native-workspace-restart` on both platforms. The native input reports only pass if the Windows input events produced the expected results in the published app or its byte-matched harness. This is OS-level injected input, not a test of a physical keyboard. None of these checks verifies signing or an installer.

## Run On Windows

Use a signed-in Windows x64 desktop and the SDK pinned in [global.json](../global.json). From the repository root:

```powershell
dotnet publish src/PowerShellAnalyzer.App -c Release -r win-x64 --self-contained true -o artifacts/win-x64
powershell.exe -NoProfile -File eng/windows/Test-LauncherPreflight.ps1 -PublishDirectory artifacts/win-x64
powershell.exe -NoProfile -File eng/windows/Test-NativePackage.ps1 -PublishDirectory artifacts/win-x64 -ReportDirectory TestResults/windows-release/native
powershell.exe -NoProfile -File eng/windows/Test-NativePackage.ps1 -PublishDirectory artifacts/win-x64 -ReportDirectory TestResults/windows-release/keyboard -ReplayKeyboard
powershell.exe -NoProfile -File eng/windows/Test-NativePackage.ps1 -PublishDirectory artifacts/win-x64 -ReportDirectory TestResults/windows-release/workspace-pickers -ReplayWorkspacePickers
```

To check a release ZIP instead, extract the entire trusted archive and point `-PublishDirectory` at the folder containing `PowerShellAnalyzer.App.exe`. The probe uses built-in Windows PowerShell for UI Automation, but the command runs inside the app's **embedded** PowerShell.

When verifying startup from a release ZIP, also pass `-RequirePackagedLauncher` to `Test-LauncherPreflight.ps1`. This requires and tests the actual extracted `.cmd`, rather than using the repository copy as a fallback for a bare `dotnet publish` directory.

On a Windows 11 ARM64 development VM, the same command with `-AllowArm64Host` checks the x64 package under Windows emulation. The report labels this separately from the Windows x64 runner and verifies the executable's PE architecture before launching it. This does not replace the x64 release gate.

The probe opens one workbench using a temporary working directory and an absolute `PSA_PROFILE_ROOT`. It does not load the operator's saved workspace or use installed PowerShell modules in place of the packaged modules. The separate test profile is removed when the run finishes.

Use `-ReplayKeyboard` or `-ReplayWorkspacePickers` only on an idle, unlocked test desktop, with a US keyboard layout and an empty report directory. Each replay starts a fresh workbench and does not use the clipboard. It aborts if Windows cannot activate the test window, focus moves to an unrelated window before input, or an external modifier is held. The picker checks navigate to a generated fixture folder before selecting or writing any file. For Save As they locate the native filename edit with Shell UI Automation, click and type only into the verified owned control, and use [Win32 edit-control readback](https://learn.microsoft.com/en-us/windows/win32/winmsg/wm-gettext) to confirm the fixture-relative filename. On macOS or Linux, `pwsh -NoProfile -File eng/windows/Test-NativeKeyboardContract.ps1` checks the input structure and fixtures without claiming Windows keyboard delivery.

Add `-SkipDebuggerStages` to `-ReplayKeyboard` to verify the editor, regions, and REPL without setting or stepping through a breakpoint.

For release packaging, RID-specific self-contained `dotnet publish` stages the SDK's platform-specific module manifests in `Modules`. The release ZIP script uses that same publish output.

## Check Startup Messages Without The Desktop

To rebuild without replacing a previous release's artifacts, set `PSA_RELEASE_OUTPUT_ROOT`. From the repository root on Apple Silicon:

```sh
PSA_RELEASE_OUTPUT_ROOT="$PWD/artifacts/startup-check" bash eng/package-release.sh
bash eng/test-release-launchers.sh artifacts/startup-check/1.1.0 1.1.0
```

The build validates all three ZIPs against their SHA-256 checksums and checks each apphost architecture, bundled runtime metadata, launcher, modules, and license notices. You can rerun the archive-only gate with `bash eng/verify-release-archives.sh <release-directory> <version>`. The launcher suite also checks that a changed checksum fails, and that supplying a fresh checksum does not disguise a missing Windows launcher.

The launcher suite verifies the signed macOS bundle and Linux file checks in extracted scratch copies. It removes .NET and PowerShell files to check the failure messages in normal and diagnostic launches. On macOS it also runs a PowerShell pipeline in the bundled .NET host with a minimal `PATH`, then checks the error for an invalid module manifest. Test substitutes check Linux alert invocation, fallback, and suppression without a Linux desktop. No desktop window or real dialog opens. Run `./launch-psa.sh --check-runtime` on a supported Linux x64 host to test that archive's embedded engine. The Windows launcher check runs separately on Windows.

## Run The Native Workbench Smoke

Run from the repository root on a signed-in macOS or Windows desktop with the pinned SDK. Windows also needs the [WebView2 Runtime](https://developer.microsoft.com/en-us/microsoft-edge/webview2/). The HTML stages require a real native WebView: the fallback does not count as a pass.

```sh
dotnet run --project tests/PowerShellAnalyzer.DesktopSmoke -c Release -- TestResults/desktop-smoke
```

The runner opens a test window, uses a temporary workbench profile, and closes the window at completion. It does not inject system keystrokes or use the clipboard. It uses Avalonia automation peers, routed keys for completion, and the workbench's debugger keybindings. Check the process exit code and `desktop-smoke.json` together. The PNGs capture the workbench's Avalonia surfaces; the HTML assertions read the native WebView DOM directly.

To check editor and data exploration without running any debugger stages:

```sh
dotnet run --project tests/PowerShellAnalyzer.DesktopSmoke -c Release -- TestResults/workbench-parity --workbench-parity
```

This checks completion, signature help and source navigation through a joined import and versioned nested module, captured number and date ranges, nested Properties matches, Quick Open's Reveal and Preview actions, and native HTML across runspaces. It also validates exact group ranking, typed collection edits, keyboard paging from a 3,600-row grouped table to the exact Properties target, and a literal address choosing the correct one of two named drives with the same physical root. A 512-option PowerShell prompt verifies that searching and picking retain hidden choices and return exact indexes. The report identifies the native window backend and includes screenshots and large-results timings. Routed replay does not prove OS keyboard delivery.

To replay the editor and runspace tools in an isolated native window:

```sh
dotnet run --project tests/PowerShellAnalyzer.DesktopSmoke -c Release -- TestResults/runspace-tools --runspace-tools
```

This uses the packaged pipeline-module demo to verify IntelliSense and Go to Definition without importing the module. It opens Editor Appearance and Console Display through the Command Palette, checks the host's actual width, reviews and stops two background runs, and opens offline provider help with F1. The replay does not change the clipboard, fetch online help, or exercise the debugger.

For a Windows x64 replay from a published harness, copy the production publish's `Modules` directory beside `PowerShellAnalyzer.DesktopSmoke.exe` and point the process's `PSModulePath` there. This also supplies the pinned Management module at runspace startup so the import proof can confirm the real `Join-Path` without autoloading it. The hosted non-debugger step stages these files from the same x64 application publish.

On Windows, the file clipboard check uses Windows Forms to publish real file and folder items outside the workbench, then reads the workbench's published items after its process exits. Run it only in an isolated signed-in desktop session. If using a VM, turn off host clipboard sharing first. This replaces and clears the test session's clipboard.

```powershell
dotnet publish tests/PowerShellAnalyzer.DesktopSmoke -c Release -r win-x64 --self-contained true -o TestResults/file-clipboard-smoke
./eng/windows/Test-FileClipboard.ps1 -SmokeExecutable TestResults/file-clipboard-smoke/PowerShellAnalyzer.DesktopSmoke.exe -ReportDirectory TestResults/windows-file-clipboard -AllowClipboardReplacement
```

Use Windows PowerShell in STA mode and a fresh report directory. If the desktop runner needs an explicit module path, set `PSModulePath` to the matching application publish's `Modules` directory. The evidence includes `desktop-smoke.json`, `file-clipboard-after-exit.json`, and PNGs. It proves interprocess file clipboard data, not physical keyboard or Windows Explorer UI delivery.

## Run The Linux Keyboard Replay

On Linux, install the application's desktop runtime dependencies and the `xvfb`, `openbox`, `xdotool`, `wmctrl`, `xclip`, and `scrot` tools from your distribution. Point the replay at the executable from a local publish or an extracted, trusted release ZIP. The example is for x64; use `linux-arm64` for an ARM64 host.

```sh
dotnet publish src/PowerShellAnalyzer.App -c Release -r linux-x64 --self-contained true -o artifacts/linux-x64
mkdir -p TestResults
bash eng/linux/test-native-keyboard.sh artifacts/linux-x64/PowerShellAnalyzer.App TestResults/linux-keyboard
```

The report directory must be new. The replay starts its own X11 display and window manager, with a disposable app profile and clipboard. It sends OS-level input through X11 and checks IntelliSense insertion, F6/F7, all nine region shortcuts, exact selection execution, editor and command focus, and Quick Command History. A separate multiline REPL stage composes a here-string with Shift+Enter, completes a command on an interior line, and verifies one execution and the exact PowerShell history entry. Quick Command History checks that Escape restores the selection and draft, and holding Enter recalls a command without running it. By default the replay also checks F9/F5/F10/Continue; append `--workbench-only` to skip the debugger stages.

Run the same replay against the extracted Linux release ZIP to check the packaged app. Logs, proof files, and screenshots stay under the report directory. Record whether the executable ran natively or under translation. This verifies X11 delivery, not Wayland, Windows, or native HTML rendering.

### Check Large Grouped Results With X11 Input

Use the same Linux tools and the app publish above. Build the smoke executable from the same revision:

```sh
dotnet publish tests/PowerShellAnalyzer.DesktopSmoke -c Release -r linux-x64 --self-contained true -o artifacts/linux-x64-smoke
PSModulePath="$PWD/artifacts/linux-x64/Modules" \
  bash eng/linux/test-native-keyboard.sh artifacts/linux-x64-smoke/PowerShellAnalyzer.DesktopSmoke \
  TestResults/linux-large-results --large-results-x11
```

The smoke uses the production workbench and embedded PowerShell to capture 3,600 rows grouped at two levels. It only uses automation for setup. Page Down, Ctrl+End, Right, and Copy Cell are sent as X11 keys only to the verified test window. The replay checks that paging keeps the focused column, endpoint navigation leaves unrelated groups closed, and both the clipboard and Properties identify the last row. A compact hierarchy replay also checks that Ctrl+End reveals the entire focused row beside both scroll tracks. `desktop-smoke.json` records the viewport geometry, realized rows, and grouping and navigation timings. This does not exercise Wayland or qualify physical hardware keyboard input.

### Check Workspace Navigation And Restart Separately

Use the same published `DesktopSmoke` harness with `--native-workspace-navigation` or `--native-workspace-restart` and a fresh report directory for each. On Linux, pass each flag to `eng/linux/test-native-keyboard.sh` as above to get a private X11 display. On Windows, pass the flag and report directory to `PowerShellAnalyzer.DesktopSmoke.exe` in an isolated interactive desktop with `PSA_SMOKE_PRIVATE_WINDOWS=1` and the matching `Modules` directory.

Navigation types a real edit, returns to its exact position in the original split with Ctrl+Shift+Backspace, and uses Shift+F10 to reveal a newly created file from an inactive tab without altering or running the active draft. Restart sends one Alt+F4 per window and uses fresh workbench services to check the saved pane positions and discard them if source has changed. This tests window/profile restore, not process-kill recovery. The restart report records whether Closing fired, whether a close veto was observed, and whether the window finished closing.

### Check Linux Workspace Files

For the native picker replay, also install `xprop` (from `x11-utils` on Debian) and the GTK 3 runtime (`libgtk-3-0t64` on Debian 13). Run as an unprivileged user and pass the launcher from an extracted archive:

```sh
bash eng/linux/test-native-keyboard.sh /path/to/extracted/launch-psa.sh TestResults/linux-pickers --workspace-pickers-only
```

The replay drives the real X11 Open Folder, Save As and Open File dialogs. It checks the selected workspace, Save As cancellation, exact file bytes, and the reopened buffer. It then verifies that Quick Open accepts a literal `path:line:column` and places the caret at the requested position without changing those bytes. This tests the GTK picker path, not a desktop portal.

To check external save conflicts and draft recovery separately, run the native smoke harness with `--workspace-files` in an isolated Linux X11 session using the matching packaged `Modules` directory. It checks exact UTF-16/CRLF merge output and that switching folders leaves an unsaved draft intact. That scenario uses Avalonia-routed input and does not exercise system pickers.

### Check The Wayland Desktop Portal

For a separate picker test, use an unprivileged Linux account and install Weston, Xwayland, the GTK desktop portal, and the input tools. On Debian 13, the test packages are `weston xwayland xdg-desktop-portal xdg-desktop-portal-gtk libglib2.0-bin dbus-x11 xvfb xdotool x11-utils xclip scrot`, in addition to the app's usual runtime dependencies.

```sh
bash eng/linux/test-wayland-portal.sh /path/to/extracted/launch-psa.sh TestResults/linux-wayland-portal
```

The replay creates a private Weston compositor with XWayland, a private D-Bus session, and a disposable clipboard and app profile. It checks four portal requests against the app's XWayland window, including Save As dismissal and suggested start locations. Entering only a filename in Save As must write the exact UTF-8 bytes in the selected workspace, not the package directory. The replay then verifies the reopened buffer. The new report directory contains the portal log and screenshots. This verifies the XWayland workbench and GTK portal, not Avalonia's opt-in native Wayland backend, other portal implementations, or physical keyboard input.

## Check Linux HTML Rendering

Use an isolated Linux desktop or Xvfb session with an unprivileged user. Install the [Avalonia WebKit prerequisites](https://docs.avaloniaui.net/docs/app-development/embedding-web-content#platform-prerequisites) for the native run. For a separate fallback run, use a clean image with no WebKit runtime; do not remove libraries from your regular desktop.

```sh
dotnet publish tests/PowerShellAnalyzer.DesktopSmoke -c Release -r linux-x64 --self-contained true -o artifacts/html-smoke
PSModulePath="$PWD/artifacts/linux-x64/Modules" \
  artifacts/html-smoke/PowerShellAnalyzer.DesktopSmoke TestResults/linux-html-native --html-native
PSModulePath="$PWD/artifacts/linux-x64/Modules" \
  artifacts/html-smoke/PowerShellAnalyzer.DesktopSmoke TestResults/linux-html-fallback --html-fallback
```

Use `linux-arm64` when verifying an ARM64 build. For a packaged replay, point `PSModulePath` at the extracted archive's `Modules` and compare the harness's App, Application, Infrastructure, and PowerShell assemblies to those in the archive. The native run checks the actual browser DOM and computed CSS, not just a populated HTML tab. The fallback run requires visible structured heading and table controls. Both check replacing a report, restoring separate reports across runspaces, and rendering a streamed `ConvertTo-Html` table. The replay does not use the debugger, clipboard, or system input injection. Check `desktop-smoke.json`, the process exit code, and the PNGs together. A bitmap of Avalonia may omit content on a backend that paints in a separate native child window.
