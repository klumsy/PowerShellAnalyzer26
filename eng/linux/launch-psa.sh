#!/bin/sh

app_dir=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd -P) || exit 78
app="$app_dir/PowerShellAnalyzer.App"
check_only=false
check_runtime=false
[ "$#" -eq 1 ] && [ "$1" = "--check-install" ] && check_only=true
[ "$#" -eq 1 ] && [ "$1" = "--check-runtime" ] && check_runtime=true

fail() {
    printf 'PowerShell Analyzer 2026 could not start.\n%s\n' "$1" >&2
    if ! "$check_only" && ! "$check_runtime" && [ "${PSA_STARTUP_NO_DIALOG:-}" != 1 ] && [ -n "${DISPLAY:-}" ]; then
        title='PowerShell Analyzer 2026 could not start'
        if command -v zenity >/dev/null 2>&1 &&
            zenity --error --title "$title" --text "$1" 2>/dev/null; then
            :
        elif command -v kdialog >/dev/null 2>&1; then
            kdialog --title "$title" --error "$1" 2>/dev/null || :
        fi
    fi
    exit 78
}

for relative in \
    PowerShellAnalyzer.App PowerShellAnalyzer.App.dll PowerShellAnalyzer.App.deps.json \
    PowerShellAnalyzer.App.runtimeconfig.json Avalonia.Base.dll \
    libhostfxr.so libhostpolicy.so libcoreclr.so libSystem.Native.so \
    System.Private.CoreLib.dll System.Runtime.dll System.Console.dll System.Management.Automation.dll \
    libpsl-native.so Microsoft.PowerShell.Commands.Management.dll Microsoft.PowerShell.Commands.Utility.dll \
    Modules/Microsoft.PowerShell.Management/Microsoft.PowerShell.Management.psd1 \
    Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1
do
    if [ ! -f "$app_dir/$relative" ] || [ ! -r "$app_dir/$relative" ]; then
        fail "Missing or unreadable bundled file: $relative
Download the Linux x64 ZIP again and extract the whole archive. No separate .NET or PowerShell installation is needed."
    fi
done

[ -x "$app" ] || fail "The bundled app is not executable. Run chmod +x PowerShellAnalyzer.App from the extracted folder."

if "$check_only"; then
    printf 'PowerShell Analyzer 2026: bundled startup files found.\n'
    exit 0
fi

[ "$(uname -s):$(uname -m)" = "Linux:x86_64" ] ||
    fail "This archive is for 64-bit Intel/AMD Linux (glibc), not this operating system or processor."
if ! "$check_runtime" && [ -z "$DISPLAY" ]; then
    fail "No X11 display was found. Open the app in a Linux desktop session with X11 or XWayland."
fi

"$app" "$@"
status=$?
if [ "$status" -ne 0 ] && [ "$status" -ne 78 ] && [ "$status" -ne 130 ] && [ "$status" -ne 143 ]; then
    printf '%s\n' "PowerShell Analyzer exited (code $status). This ZIP already includes .NET and PowerShell." \
        'If the error above names a missing system library, see the Linux desktop and .NET OS prerequisites in the extracted README.md.' >&2
fi
exit "$status"
