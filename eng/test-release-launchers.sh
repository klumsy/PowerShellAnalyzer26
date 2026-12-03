#!/usr/bin/env bash
set -euo pipefail

if [[ $(uname -s) != Darwin || $(uname -m) != arm64 || $# != 2 ]]; then
    printf 'Usage on Apple Silicon: bash eng/test-release-launchers.sh <release-directory> <version>\n' >&2
    exit 1
fi

release=$(cd "$1" && pwd -P)
version=$2
bash "$(dirname "$0")/verify-release-archives.sh" "$release" "$version"
scratch=$(mktemp -d -t psa-launcher)
trap 'rm -rf -- "$scratch"' EXIT
mac_name="PowerShellAnalyzer26-$version-osx-arm64"
linux_name="PowerShellAnalyzer26-$version-linux-x64"
windows_name="PowerShellAnalyzer26-$version-win-x64"
mac_app="$scratch/$mac_name/PowerShell Analyzer 2026.app"
mac="$mac_app/Contents/MacOS"
linux="$scratch/$linux_name"

probe="$scratch/archive-probe"
mkdir "$probe"
ln -s "$release/$mac_name.zip" "$release/$linux_name.zip" "$probe/"
cp "$release/$windows_name.zip" "$probe/"
zip -qd "$probe/$windows_name.zip" "$windows_name/Start PowerShell Analyzer.cmd"
reject_archive() {
    local expected=$1 output
    if output=$(bash "$(dirname "$0")/verify-release-archives.sh" "$probe" "$version" 2>&1) ||
        [[ $output != *"$expected"* ]]; then
        printf 'Expected archive rejection "%s", got:\n%s\n' "$expected" "$output" >&2
        exit 1
    fi
    printf 'Verified archive rejection: %s\n' "$expected"
}
cp "$release/SHA256SUMS.txt" "$probe/"
reject_archive 'SHA256SUMS.txt does not match'
(cd "$probe" && shasum -a 256 "$mac_name.zip" "$windows_name.zip" "$linux_name.zip" > SHA256SUMS.txt)
reject_archive "missing payload entry $windows_name/Start PowerShell Analyzer.cmd"

ditto -x -k "$release/$mac_name.zip" "$scratch"
unzip -q "$release/$linux_name.zip" -d "$scratch"
codesign --verify --deep --strict "$mac_app"

verify() {
    verify_with_environment 'PATH=/usr/bin:/bin' PSA_STARTUP_NO_DIALOG=1 "$@"
}

verify_with_environment() {
    local search_path=$1 setting=$2
    shift 2
    local expected=$1 witness=$2 status=0 output
    shift 2
    output=$(env -i "$search_path" "$setting" HOME="$HOME" "$@" 2>&1) || status=$?
    if [[ $status != "$expected" || $output != *"$witness"* ]]; then
        printf 'Expected code %s and text "%s", got %s:\n%s\n' "$expected" "$witness" "$status" "$output" >&2
        return 1
    fi
    printf 'Verified exit %s: %s\n' "$status" "$witness"
}

test_missing() {
    local payload=$1 relative=$2 launcher=$3
    mv "$payload/$relative" "$scratch/withheld"
    verify 78 "Missing or unreadable bundled file: $relative" "$launcher"
    verify 78 "extract the whole archive" "$launcher" --check-install
    verify 78 "Missing or unreadable bundled file: $relative" "$launcher" --check-runtime
    mv "$scratch/withheld" "$payload/$relative"
}

mac_launcher="$mac/LaunchPowerShellAnalyzer"
linux_launcher="$linux/launch-psa.sh"
verify 0 'bundled startup files found' "$mac_launcher" --check-install
verify 0 'bundled startup files found' "$linux_launcher" --check-install
verify 0 'passed the runtime check' "$mac_launcher" --check-runtime

test_missing "$mac" libcoreclr.dylib "$mac_launcher"
test_missing "$mac" libSystem.Native.dylib "$mac_launcher"
# Simulate a partial extraction with the launcher-facing links still present.
test_missing "$mac/../Resources" System.Runtime.dll "$mac_launcher"
test_missing "$mac/../Resources" System.Console.dll "$mac_launcher"
test_missing "$mac" System.Management.Automation.dll "$mac_launcher"
test_missing "$mac" libpsl-native.dylib "$mac_launcher"
test_missing "$mac" Microsoft.PowerShell.Commands.Utility.dll "$mac_launcher"
test_missing "$linux" libcoreclr.so "$linux_launcher"
test_missing "$linux" libSystem.Native.so "$linux_launcher"
test_missing "$linux" System.Runtime.dll "$linux_launcher"
test_missing "$linux" System.Console.dll "$linux_launcher"
test_missing "$linux" Microsoft.PowerShell.Commands.Utility.dll "$linux_launcher"
test_missing "$linux" Modules/Microsoft.PowerShell.Management/Microsoft.PowerShell.Management.psd1 "$linux_launcher"

# A present but invalid manifest is not a file-check failure. The engine probe must catch it.
utility="$mac/Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1"
mv "$utility" "$scratch/withheld-utility"
printf 'this is not a PowerShell module manifest\n' > "$utility"
verify 0 'bundled startup files found' "$mac_launcher" --check-install
verify 78 'embedded PowerShell runspace could not be initialized' "$mac_launcher" --check-runtime
mv "$scratch/withheld-utility" "$utility"

# Exercise the desktop alert contract without opening a real window.
helpers="$scratch/helpers"
mkdir "$helpers"
ln -s /bin/echo "$helpers/zenity"
ln -s /bin/echo "$helpers/kdialog"
mv "$linux/libcoreclr.so" "$scratch/withheld"
verify_with_environment "PATH=$helpers:/usr/bin:/bin" DISPLAY=:99 78 \
    '--error --title PowerShell Analyzer 2026 could not start --text Missing or unreadable bundled file: libcoreclr.so' \
    "$linux_launcher"
rm "$helpers/zenity"
ln -s /usr/bin/false "$helpers/zenity"
verify_with_environment "PATH=$helpers:/usr/bin:/bin" DISPLAY=:99 78 \
    '--title PowerShell Analyzer 2026 could not start --error Missing or unreadable bundled file: libcoreclr.so' \
    "$linux_launcher"

# Neither checking an install nor explicitly suppressing dialogs may invoke a helper.
for flag in --check-install --check-runtime normal; do
    output=$(env -i "PATH=$helpers:/usr/bin:/bin" DISPLAY=:99 HOME="$HOME" \
        PSA_STARTUP_NO_DIALOG="$([[ $flag == normal ]] && printf 1 || printf 0)" \
        "$linux_launcher" "$flag" 2>&1) && status=0 || status=$?
    if [[ $status != 78 || $output != *libcoreclr.so* || $output == *'--title'* ]]; then
        printf 'Expected a terminal-only preflight error, got %s:\n%s\n' "$status" "$output" >&2
        exit 1
    fi
done
printf 'Verified check-only and quiet preflight without desktop alerts.\n'
mv "$scratch/withheld" "$linux/libcoreclr.so"
