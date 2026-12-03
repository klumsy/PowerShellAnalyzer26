#!/usr/bin/env bash
set -euo pipefail

cd -P "$(dirname "$0")/.."
if [[ $(uname -s) != Darwin ]]; then
    printf 'Run this script on macOS to create and sign the app bundle.\n' >&2
    exit 1
fi

dotnet=${DOTNET:-dotnet}
project=src/PowerShellAnalyzer.App/PowerShellAnalyzer.App.csproj
assembly=PowerShellAnalyzer.App
version=$("$dotnet" msbuild "$project" -getProperty:Version)
notes="docs/releases/v$version.md"
if [[ ! $version =~ ^[0-9]+\.[0-9]+\.[0-9]+$ || ! -f $notes ]]; then
    printf 'Expected a stable version and matching release notes: %s\n' "$notes" >&2
    exit 1
fi

output="${PSA_RELEASE_OUTPUT_ROOT:-$PWD/artifacts/releases}/$version"
mkdir -p "$output"
output=$(cd "$output" && pwd -P)
staging=$(mktemp -d "$output/.staging.XXXXXX")
trap 'rm -rf -- "$staging"' EXIT

copy_runtime_notices() {
    local rid=$1 binaries=$2 notices=$3 packageRoot runtimeVersion runtimePack package
    packageRoot=$(jq -er '.packageFolders | keys_unsorted[0]' "${project%/*}/obj/project.assets.json")
    runtimeVersion=$(jq -er '.runtimeOptions.includedFrameworks[] | select(.name == "Microsoft.NETCore.App") | .version' \
        "$binaries/$assembly.runtimeconfig.json")
    runtimePack="${packageRoot%/}/microsoft.netcore.app.runtime.$rid/$runtimeVersion"
    cp "$runtimePack/LICENSE.TXT" "$notices/dotnet-LICENSE.txt"
    cp "$runtimePack/THIRD-PARTY-NOTICES.TXT" "$notices/dotnet-THIRD-PARTY-NOTICES.txt"

    jq -er '.libraries[] | select(.type == "package") | .path' "$binaries/$assembly.deps.json" > "$staging/nuget-packages.txt"
    while IFS= read -r package; do
        for notice in "${packageRoot%/}/$package/"*; do
            case $(basename "$notice" | tr '[:upper:]' '[:lower:]') in
                license|license.*|licence|licence.*|notice|notice.*|*third*party*notice*)
                    if [[ -f $notice ]]; then
                        mkdir -p "$notices/nuget/$package"
                        cp "$notice" "$notices/nuget/$package/"
                    fi
                    ;;
            esac
        done
    done < "$staging/nuget-packages.txt"
}

make_mac_bundle() {
    local contents=$1 item name
    cp eng/macos/Info.plist "$contents/Info.plist"
    /usr/libexec/PlistBuddy -c "Set :CFBundleShortVersionString $version" "$contents/Info.plist"
    /usr/libexec/PlistBuddy -c "Set :CFBundleVersion $version" "$contents/Info.plist"
    xcrun clang -arch arm64 -arch x86_64 -mmacosx-version-min=13.0 -fobjc-arc \
        -framework AppKit eng/macos/LaunchApplication.m -o "$contents/MacOS/LaunchPowerShellAnalyzer"

    # Keep .NET's app-relative paths while separating native code and managed resources.
    mkdir "$contents/Resources"
    for item in "$contents/MacOS/"*; do
        name=${item##*/}
        if [[ -f $item && $(file -b "$item") == Mach-O* ]]; then
            if [[ $name != LaunchPowerShellAnalyzer ]]; then
                if ! codesign --verify "$item" 2>/dev/null; then
                    codesign --force --sign - "$item"
                fi
                # The .NET host resolves the managed DLL's symlink before finding its runtime.
                if [[ $name != "$assembly" ]]; then
                    ln -s "../MacOS/$name" "$contents/Resources/$name"
                fi
            fi
        else
            mv "$item" "$contents/Resources/"
            ln -s "../Resources/$name" "$item"
        fi
    done
    codesign --force --sign - "${contents%/Contents}"
    codesign --verify --deep --strict "${contents%/Contents}"
}

rids=(osx-arm64 win-x64 linux-x64)
archives=()
for rid in "${rids[@]}"; do
    name="PowerShellAnalyzer26-$version-$rid"
    payload="$staging/$name"
    binaries="$payload"
    if [[ $rid == osx-arm64 ]]; then
        contents="$payload/PowerShell Analyzer 2026.app/Contents"
        binaries="$contents/MacOS"
    fi

    # Restore the full project graph before cross-publishing the desktop entry point.
    "$dotnet" restore PowerShellAnalyzer26.sln -r "$rid" -p:SelfContained=true
    "$dotnet" publish "$project" -c Release -r "$rid" --self-contained true --no-restore -o "$binaries"
    test -f "$binaries/System.Management.Automation.dll"
    test -d "$binaries/snippets"

    # The publish target stages the same platform-specific modules used by native smoke.
    test -f "$binaries/Modules/Microsoft.PowerShell.Management/Microsoft.PowerShell.Management.psd1"

    mkdir -p "$payload/notices"
    cp "$notes" "$payload/README.md"
    cp LICENSE THIRD-PARTY-NOTICES.md "$payload/"
    cp -R scripts "$payload/"
    cp vendor/Avalonia.Controls.TreeDataGrid.LICENSE.md "$payload/notices/"
    copy_runtime_notices "$rid" "$binaries" "$payload/notices"

    if [[ ! -d $staging/upstream-notices ]]; then
        mkdir "$staging/upstream-notices"
        psVersion=$(jq -er '.libraries | keys[] | select(startswith("Microsoft.PowerShell.SDK/")) | split("/")[1]' "$binaries/$assembly.deps.json")
        avaloniaVersion=$(jq -er '.libraries | keys[] | select(startswith("Avalonia/")) | split("/")[1]' "$binaries/$assembly.deps.json")
        curl -fsSL --retry 3 "https://raw.githubusercontent.com/PowerShell/PowerShell/v$psVersion/LICENSE.txt" -o "$staging/upstream-notices/PowerShell-LICENSE.txt"
        curl -fsSL --retry 3 "https://raw.githubusercontent.com/PowerShell/PowerShell/v$psVersion/ThirdPartyNotices.txt" -o "$staging/upstream-notices/PowerShell-ThirdPartyNotices.txt"
        curl -fsSL --retry 3 "https://raw.githubusercontent.com/AvaloniaUI/Avalonia/$avaloniaVersion/licence.md" -o "$staging/upstream-notices/Avalonia-LICENSE.md"
        curl -fsSL --retry 3 https://raw.githubusercontent.com/rsms/inter/v3.19/LICENSE.txt -o "$staging/upstream-notices/Inter-OFL.txt"
    fi
    cp "$staging/upstream-notices/"* "$payload/notices/"

    archive="$name.zip"
    if [[ $rid == osx-arm64 ]]; then
        make_mac_bundle "$contents"
        "$contents/MacOS/LaunchPowerShellAnalyzer" --check-install
        env -i PATH=/usr/bin:/bin HOME="$HOME" "$contents/MacOS/LaunchPowerShellAnalyzer" --check-runtime
        ditto -c -k --keepParent "$payload" "$staging/$archive"
    else
        if [[ $rid == win-x64 ]]; then
            cp 'eng/windows/Start PowerShell Analyzer.cmd' "$payload/"
        else
            install -m 755 eng/linux/launch-psa.sh "$payload/launch-psa.sh"
            "$payload/launch-psa.sh" --check-install
        fi
        (cd "$staging" && zip -q -r "$archive" "$name")
    fi
    archives+=("$archive")
done

(cd "$staging" && shasum -a 256 "${archives[@]}" > SHA256SUMS.txt)
bash eng/verify-release-archives.sh "$staging" "$version"
for artifact in "${archives[@]}" SHA256SUMS.txt; do
    mv "$staging/$artifact" "$output/"
done
printf 'Release assets: %s\n' "$output"
