#!/usr/bin/env bash
set -euo pipefail

if [[ $# != 2 || ! $2 =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
    printf 'Usage: bash eng/verify-release-archives.sh <release-directory> <version>\n' >&2
    exit 1
fi

release=$(cd "$1" && pwd -P)
version=$2
rids=(osx-arm64 win-x64 linux-x64)
archives=()
for rid in "${rids[@]}"; do
    archives+=("PowerShellAnalyzer26-$version-$rid.zip")
done

fail() {
    printf 'Release archive verification failed: %s\n' "$1" >&2
    exit 1
}

scratch=$(mktemp -d -t psa-release-archives)
trap 'rm -rf -- "$scratch"' EXIT

# Hash only the three expected files; do not interpret paths from SHA256SUMS.txt.
(cd "$release" && shasum -a 256 "${archives[@]}") > "$scratch/actual"
LC_ALL=C sort "$scratch/actual" > "$scratch/actual.sorted"
LC_ALL=C sort "$release/SHA256SUMS.txt" > "$scratch/expected.sorted"
cmp -s "$scratch/actual.sorted" "$scratch/expected.sorted" ||
    fail 'SHA256SUMS.txt does not match the three target ZIPs.'

for index in "${!rids[@]}"; do
    rid=${rids[$index]}
    archive="$release/${archives[$index]}"
    root="${archives[$index]%.zip}"
    unzip -tq "$archive" || fail "$rid: damaged ZIP."
    unzip -Z1 "$archive" > "$scratch/entries"
    while IFS= read -r entry; do
        case "$entry" in
            */../*|*/./*|*\\*) fail "$rid: unsupported ZIP entry: $entry" ;;
            "$root/"*) ;;
            *) fail "$rid: ZIP entry outside the distribution folder: $entry" ;;
        esac
    done < "$scratch/entries"

    bin="$root"
    resources="$root"
    apphost=PowerShellAnalyzer.App
    case $rid in
        osx-arm64)
            bundle="$root/PowerShell Analyzer 2026.app/Contents"
            bin="$bundle/MacOS"
            resources="$bundle/Resources"
            launcher="$bin/LaunchPowerShellAnalyzer"
            runtime_core=libcoreclr.dylib
            ;;
        win-x64)
            apphost+=.exe
            launcher="$root/Start PowerShell Analyzer.cmd"
            runtime_core=coreclr.dll
            ;;
        linux-x64)
            launcher="$root/launch-psa.sh"
            runtime_core=libcoreclr.so
            ;;
    esac

    for required in "$launcher" "$bin/$apphost" "$bin/$runtime_core" \
        "$resources/PowerShellAnalyzer.App.dll" "$resources/System.Management.Automation.dll" \
        "$resources/Modules/Microsoft.PowerShell.Management/Microsoft.PowerShell.Management.psd1" \
        "$resources/Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1" \
        "$root/README.md" "$root/LICENSE" "$root/THIRD-PARTY-NOTICES.md" \
        "$root/notices/dotnet-LICENSE.txt" "$root/notices/dotnet-THIRD-PARTY-NOTICES.txt" \
        "$root/notices/PowerShell-LICENSE.txt" "$root/notices/PowerShell-ThirdPartyNotices.txt" \
        "$root/notices/Avalonia-LICENSE.md" "$root/notices/Avalonia.Controls.TreeDataGrid.LICENSE.md"; do
        grep -Fqx -- "$required" "$scratch/entries" || fail "$rid: missing payload entry $required."
    done

    unzip -p "$archive" "$bin/$apphost" > "$scratch/apphost"
    architecture=$(file -b "$scratch/apphost")
    case "$rid:$architecture" in
        osx-arm64:Mach-O*arm64*|win-x64:PE32+*x86-64*|linux-x64:ELF*64-bit*x86-64*) ;;
        *) fail "$rid: unexpected apphost architecture: $architecture" ;;
    esac
    dotnet_version=$(unzip -p "$archive" "$resources/PowerShellAnalyzer.App.runtimeconfig.json" |
        jq -er '.runtimeOptions.includedFrameworks[] | select(.name == "Microsoft.NETCore.App") | .version') ||
        fail "$rid: no bundled .NET runtime declared."
    powershell_version=$(unzip -p "$archive" "$resources/PowerShellAnalyzer.App.deps.json" |
        jq -er --arg rid "$rid" 'select(.runtimeTarget.name | endswith("/" + $rid)) |
            .libraries | keys[] | select(startswith("Microsoft.PowerShell.SDK/")) | split("/")[1]') ||
        fail "$rid: dependency manifest does not match the target or declares no PowerShell SDK."
    printf '%s: ZIP and checksum verified, %s, .NET %s, PowerShell %s\n' \
        "$rid" "$architecture" "$dotnet_version" "$powershell_version"
done
