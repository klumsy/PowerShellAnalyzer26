#!/usr/bin/env bash
set -euo pipefail

if [[ $(uname -s) != Linux || $# != 2 ]]; then
    printf 'Usage on Linux: bash %s <packaged launcher> <new report directory>\n' "$0" >&2
    exit 2
fi
for tool in Xvfb weston Xwayland dbus-run-session dbus-update-activation-environment dbus-monitor gdbus xdotool xprop xwininfo xclip scrot timeout; do
    if ! command -v "$tool" >/dev/null; then
        printf 'Missing portal test dependency: %s\n' "$tool" >&2
        exit 2
    fi
done

app=$(realpath "$1")
test -f "$app"
mkdir -m 700 -- "$2"
report=$(realpath "$2")
export HOME="$report/home" XDG_RUNTIME_DIR="$report/runtime" XDG_CONFIG_HOME="$report/config"
export XDG_DATA_HOME="$report/data" XDG_CACHE_HOME="$report/cache" PSA_PROFILE_ROOT="$report/profile"
export XDG_CURRENT_DESKTOP=Weston XDG_SESSION_TYPE=wayland AVALONIA_TELEMETRY_OPTOUT=1
unset DISPLAY WAYLAND_DISPLAY DBUS_SESSION_BUS_ADDRESS WAYLAND_SOCKET
mkdir -m 700 -- "$HOME" "$XDG_RUNTIME_DIR" "$XDG_CONFIG_HOME" "$XDG_DATA_HOME" "$XDG_CACHE_HOME"
mkdir -- "$XDG_CONFIG_HOME/xdg-desktop-portal"
printf '[preferred]\ndefault=gtk\n' > "$XDG_CONFIG_HOME/xdg-desktop-portal/portals.conf"

wait_for() {
    local label=$1
    shift
    for ((attempt=0; attempt<120; attempt++)); do
        if "$@"; then return; fi
        sleep .15
    done
    printf 'Timed out: %s\n' "$label" >&2
    return 1
}

outer= x_pid= compositor_pid= bus_pid=
cleanup() {
    local status=$?
    if (( status != 0 )) && [[ -n $outer && ! -e "$report/failure.png" ]]; then
        DISPLAY="$outer" timeout 3 scrot -z "$report/failure.png" || true
    fi
    for pid in "$bus_pid" "$compositor_pid" "$x_pid"; do
        if [[ -n $pid ]]; then
            kill "$pid" 2>/dev/null || true
            wait "$pid" 2>/dev/null || true
        fi
    done
}
trap cleanup EXIT

Xvfb -displayfd 3 -screen 0 1500x1050x24 -nolisten tcp 3> "$report/outer-display" > "$report/xvfb.log" 2>&1 &
x_pid=$!
wait_for 'private input display' test -s "$report/outer-display"
outer=":$(<"$report/outer-display")"
export DISPLAY="$outer" WAYLAND_DISPLAY=psa-weston
weston --backend=x11-backend.so --use-pixman --xwayland --no-config --width=1440 --height=960 \
    --socket="$WAYLAND_DISPLAY" --log="$report/weston.log" > "$report/weston-startup.log" 2>&1 &
compositor_pid=$!
inner_display() {
    inner=$(sed -n 's/.*xserver listening on display \(:[0-9][0-9]*\).*/\1/p' "$report/weston.log" 2>/dev/null)
    [[ $inner =~ ^:[0-9]+$ && $inner != "$outer" ]]
}
wait_for 'distinct XWayland display' inner_display
export DISPLAY="$inner" GDK_BACKEND=wayland,x11

run_fixture() {
    set -euo pipefail
    app=$1 report=$2 outer=$3
    app_pid= monitor_pid=
    trap '
        if (( $? != 0 )); then DISPLAY="$outer" timeout 3 scrot -z "$report/failure.png" || true; fi
        for pid in "$app_pid" "$monitor_pid"; do
            if [[ -n $pid ]]; then kill "$pid" 2>/dev/null || true; fi
        done
    ' EXIT
    # D-Bus activates the real portal and the GTK chooser on this private compositor.
    dbus-update-activation-environment DISPLAY WAYLAND_DISPLAY GDK_BACKEND XDG_CURRENT_DESKTOP XDG_SESSION_TYPE
    timeout 20 gdbus call --session --dest org.freedesktop.portal.Desktop \
        --object-path /org/freedesktop/portal/desktop --method org.freedesktop.DBus.Properties.Get \
        org.freedesktop.portal.FileChooser version
    stdbuf -oL dbus-monitor --session "type='method_call',interface='org.freedesktop.portal.FileChooser'" \
        "type='signal',interface='org.freedesktop.portal.Request',member='Response'" > "$report/portal.log" 2>&1 &
    monitor_pid=$!
    timeout -k 4 125 "$app" > "$report/app.log" 2>&1 &
    app_pid=$!
    local window
    window=$(timeout 20 xdotool search --sync --onlyvisible --limit 1 --name '^PowerShell Analyzer 2026$')
    xprop -id "$window" WM_NAME WM_CLASS
    printf 'Workbench XID: 0x%X\n' "$window"

    # Drive the compositor's parent display, including the chooser's Wayland surface.
    key() { DISPLAY="$outer" xdotool key --clearmodifiers --delay 65 "$@"; }
    type_path() {
        DISPLAY="$outer" xdotool type --clearmodifiers --delay 16 -- "$1"
        sleep .7
        key Return
    }
    shot() { DISPLAY="$outer" timeout 5 scrot -z "$report/$1.png"; }
    match_count() { [[ $(grep -cF -- "$1" "$report/portal.log") -ge $2 ]]; }
    response_codes() { awk '/member=Response$/ { getline; if ($1 == "uint32") print $2 }' "$report/portal.log" | paste -sd,; }
    response_sequence() { [[ $(response_codes) =~ $1 ]]; }
    focused() { [[ $(xdotool getwindowfocus 2>/dev/null) == "$window" ]]; }
    picker_ready() { match_count "$1" "$2" && ! focused; }
    app_geometry() {
        xwininfo -id "$window" | awk '
            /Absolute upper-left X:/ { x = $NF }
            /Absolute upper-left Y:/ { y = $NF }
            /^  Width:/ { w = $NF }
            /^  Height:/ { h = $NF }
            END { print x, y, w, h }'
    }
    focus_editor() {
        local x y width height
        read -r x y width height < <(app_geometry)
        DISPLAY="$outer" xdotool mousemove "$((x + width / 2))" "$((y + height * 3 / 4))" click 1
    }
    inspect_editor() {
        printf 'not copied yet' | xclip -selection clipboard -in
        key ctrl+a ctrl+c
        [[ $(timeout 4 xclip -selection clipboard -out -target UTF8_STRING) == "$source" ]]
    }

    local workspace="$HOME/Workspace [north]" target source
    target="$workspace/Relay [7].ps1"
    source=$'# Relay survey\n$Station = "North pier"\n$Reading = 42'
    mkdir -p -- "$workspace/Field notes"
    printf '%s' "$source" > "$report/expected.ps1"
    recent_folder() {
        grep -Fq -- "\"path\":\"$workspace\",\"isFolder\":true" "$PSA_PROFILE_ROOT/recent-workspace.json" 2>/dev/null
    }
    saved() { cmp -s "$report/expected.ps1" "$target"; }
    app_exited() { ! kill -0 "$app_pid" 2>/dev/null; }

    wait_for 'Workbench received XWayland focus' focused
    printf 'Open Folder via the desktop portal\n'
    key ctrl+shift+o
    wait_for 'folder chooser request and focus transfer' picker_ready 'member=OpenFile' 1
    wait_for 'folder chooser received a start location' match_count 'string "current_folder"' 1
    sleep .4
    key alt+Home
    sleep .6
    shot portal-open-folder
    key ctrl+l
    type_path "$workspace"
    wait_for 'portal accepted folder' response_sequence '^0$'
    wait_for 'workspace folder selected' recent_folder
    wait_for 'focus returned after folder choice' focused

    printf 'Cancel Save As, then confirm it via the desktop portal\n'
    key ctrl+n
    focus_editor
    printf '%s' "$source" | xclip -selection clipboard -in
    key ctrl+v ctrl+shift+s
    wait_for 'Save As chooser request' picker_ready 'member=SaveFile' 1
    wait_for 'Save As received a start location' match_count 'string "current_folder"' 2
    sleep .6
    key Escape
    wait_for 'dismissed chooser response' response_sequence '^0,[12]$'
    wait_for 'focus returned after cancellation' focused
    focus_editor
    wait_for 'unchanged editor text after dismissal' inspect_editor
    test ! -e "$target"
    key ctrl+shift+s
    wait_for 'second Save As chooser request' picker_ready 'member=SaveFile' 2
    wait_for 'second Save As received a start location' match_count 'string "current_folder"' 3
    sleep .6
    shot portal-save-as
    key ctrl+a
    # A bare name demonstrates that the workspace suggestion was honored, not just sent.
    type_path "${target##*/}"
    wait_for 'portal accepted save' response_sequence '^0,[12],0$'
    wait_for 'Save As wrote exact UTF-8 bytes' saved
    wait_for 'focus returned after Save As' focused
    key ctrl+w

    printf 'Reopen the file via the desktop portal\n'
    key ctrl+o
    wait_for 'Open File chooser request' picker_ready 'member=OpenFile' 2
    wait_for 'Open File received a start location' match_count 'string "current_folder"' 4
    sleep .6
    shot portal-open-file
    key ctrl+l
    type_path "$target"
    wait_for 'portal accepted reopen' response_sequence '^0,[12],0,0$'
    wait_for 'focus returned after Open File' focused
    focus_editor
    wait_for 'exact reopened editor text' inspect_editor
    saved
    local parent
    printf -v parent 'string "x11:%X"' "$window"
    match_count "$parent" 4
    shot portal-reopened-editor
    sha256sum "$target"
    # End selects Exit, the last item in the opened File menu.
    local x y rest
    read -r x y rest < <(app_geometry)
    DISPLAY="$outer" xdotool mousemove "$((x + 18))" "$((y + 16))" click 1
    key End Return
    wait_for 'workbench exited normally' app_exited
    wait "$app_pid"
    app_pid=
    printf 'PASS XWayland and D-Bus portal folder, Save As cancel/save, and Open File.\n'
}
export -f run_fixture wait_for
dbus-run-session -- timeout -k 5 130 bash -c 'run_fixture "$@"' bash "$app" "$report" "$outer" &
bus_pid=$!
wait "$bus_pid"
