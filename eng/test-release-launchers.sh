#!/usr/bin/env bash
set -euo pipefail

if [[ $(uname -s) != Darwin || $(uname -m) != arm64 || $# != 2 ]]; then
    printf 'Usage on Apple Silicon: bash eng/test-release-launchers.sh <release-directory> <version>\n' >&2
    exit 1
fi

release=$(cd "$1" && pwd -P)
version=$2
scratch=$(mktemp -d -t psa-launcher)
trap 'rm -rf -- "$scratch"' EXIT
mac_name="PowerShellAnalyzer26-$version-osx-arm64"
linux_name="PowerShellAnalyzer26-$version-linux-x64"
mac_app="$scratch/$mac_name/PowerShell Analyzer 2026.app"
mac="$mac_app/Contents/MacOS"
linux="$scratch/$linux_name"

ditto -x -k "$release/$mac_name.zip" "$scratch"
unzip -q "$release/$linux_name.zip" -d "$scratch"
codesign --verify --deep --strict "$mac_app"

verify() {
    local expected=$1 witness=$2 status=0 output
    shift 2
    output=$(env -i PATH=/usr/bin:/bin HOME="$HOME" PSA_STARTUP_NO_DIALOG=1 "$@" 2>&1) || status=$?
    if [[ $status != "$expected" || $output != *"$witness"* ]]; then
        printf 'Expected code %s and text "%s", got %s:\n%s\n' "$expected" "$witness" "$status" "$output" >&2
        return 1
    fi
    printf 'Verified exit %s: %s\n' "$status" "$witness"
}

test_missing() {
    local payload=$1 relative=$2 launcher=$3
    mv "$payload/$relative" "$scratch/withheld"
    verify 78 "$relative" "$launcher"
    verify 78 "extract the whole archive" "$launcher" --check-install
    mv "$scratch/withheld" "$payload/$relative"
}

mac_launcher="$mac/LaunchPowerShellAnalyzer"
linux_launcher="$linux/launch-psa.sh"
verify 0 'bundled startup files found' "$mac_launcher" --check-install
verify 0 'bundled startup files found' "$linux_launcher" --check-install

test_missing "$mac" libcoreclr.dylib "$mac_launcher"
test_missing "$mac" System.Management.Automation.dll "$mac_launcher"
test_missing "$linux" libcoreclr.so "$linux_launcher"
test_missing "$linux" Modules/Microsoft.PowerShell.Management/Microsoft.PowerShell.Management.psd1 "$linux_launcher"
