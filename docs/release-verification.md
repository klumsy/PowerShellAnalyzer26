# Desktop Release Verification

The [Windows release check](../.github/workflows/windows-release-check.yml) has three independent checks on the Windows x64 runner:

- Run the workbench integration and Avalonia Headless tests on Windows. These cover the embedded PowerShell runtime, IntelliSense, debugger, results, and workspace workflows.
- Launch the self-contained `win-x64` executable on the Windows desktop. The smoke test uses Windows UI Automation to set the command box, invoke Run, read the evaluated result from the live transcript, and close the app normally.
- Run a separate native-backend workbench smoke with the production controls and embedded PowerShell. It tests completion, exact editor selections, debugger steps, pinned Watch refresh, same-line stop and trace rules, typed results, the split editor and center layout, and native HTML including a streamed `ConvertTo-Html` page.

The workflow runs on pull requests and pushes to `main` or a `codex/v*` release branch.

Download the `windows-release-evidence` artifact for the TRX, `native-smoke.json` and package logs, plus `desktop/desktop-smoke.json` and workbench screenshots. The package report proves the published executable launched and ran the probe in Windows. The separate desktop report checks the native workbench and WebView2, not the release archive or physical keyboard delivery. Neither checks signing or an installer.

## Run On Windows

Use a signed-in Windows x64 desktop and the SDK pinned in [global.json](../global.json). From the repository root:

```powershell
dotnet publish src/PowerShellAnalyzer.App -c Release -r win-x64 --self-contained true -o artifacts/win-x64
powershell.exe -NoProfile -File eng/windows/Test-NativePackage.ps1 -PublishDirectory artifacts/win-x64 -ReportDirectory TestResults/windows-release/native
```

To check a release ZIP instead, extract the entire trusted archive and point `-PublishDirectory` at the folder containing `PowerShellAnalyzer.App.exe`. The probe uses built-in Windows PowerShell for UI Automation, but the command runs inside the app's **embedded** PowerShell.

On a Windows 11 ARM64 development VM, the same command with `-AllowArm64Host` checks the x64 package under Windows emulation. The report labels this separately from the Windows x64 runner and verifies the executable's PE architecture before launching it. This does not replace the x64 release gate.

The probe opens one workbench using a temporary working directory and an absolute `PSA_PROFILE_ROOT`. It does not load the operator's saved workspace or use installed PowerShell modules in place of the packaged modules. The separate test profile is removed when the run finishes.

For release packaging, RID-specific self-contained `dotnet publish` stages the SDK's platform-specific module manifests in `Modules`. The release ZIP script uses that same publish output.

## Run The Native Workbench Smoke

Run from the repository root on a signed-in macOS or Windows desktop with the pinned SDK. Windows also needs the [WebView2 Runtime](https://developer.microsoft.com/en-us/microsoft-edge/webview2/). The HTML stages require a real native WebView: the fallback does not count as a pass.

```sh
dotnet run --project tests/PowerShellAnalyzer.DesktopSmoke -c Release -- TestResults/desktop-smoke
```

The runner opens a test window, uses a temporary workbench profile, and closes the window at completion. It does not inject system keystrokes or use the clipboard. It uses Avalonia automation peers, routed keys for completion, and the workbench's debugger keybindings. Check the process exit code and `desktop-smoke.json` together. The PNGs capture the workbench's Avalonia surfaces; the HTML assertions read the native WebView DOM directly.
