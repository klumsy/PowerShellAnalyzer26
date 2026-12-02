# Windows Release Verification

The [Windows release check](../.github/workflows/windows-release-check.yml) has two independent checks on the Windows x64 runner:

- Run the workbench integration and Avalonia Headless tests on Windows. These cover the embedded PowerShell runtime, IntelliSense, debugger, results, and workspace workflows.
- Launch the self-contained `win-x64` executable on the Windows desktop. The smoke test uses Windows UI Automation to set the command box, invoke Run, read the evaluated result from the live transcript, and close the app normally.

The workflow runs on pull requests and pushes to `main` or a `codex/v*` release branch.

Download the `windows-release-evidence` artifact for the TRX, diagnostic screenshots from the headless tests, and the native `native-smoke.json` and stdout/stderr logs. Only a passing native report is evidence that the published executable reached a real Windows window and ran a command. The hosted check does not verify Windows 11 desktop keyboard shortcuts, signing, WebView2, or an installer.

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
