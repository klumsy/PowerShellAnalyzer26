#!/usr/bin/env bash
set -euo pipefail

if [[ $(uname -s) != Linux || $# -lt 2 || $# -gt 3 || ($# == 3 && $3 != --workbench-only && $3 != --workspace-pickers-only && $3 != --large-results-x11 && $3 != --html-native && $3 != --native-workspace-navigation && $3 != --native-workspace-restart) ]]; then
    printf 'Usage on Linux: bash %s <app or smoke executable, launcher or DLL> <new report directory> [--workbench-only | --workspace-pickers-only | --large-results-x11 | --html-native | --native-workspace-navigation | --native-workspace-restart]\n' "$0" >&2
    exit 2
fi
mode=${3:-}

app_path=$(realpath "$1")
test -f "$app_path"
mkdir -m 700 -- "$2"
report=$(realpath "$2")
for tool in Xvfb openbox wmctrl xdotool xclip scrot timeout; do command -v "$tool" >/dev/null; done
if [[ $app_path == *.dll ]]; then
    app=("$(command -v dotnet)" "$app_path")
else
    app=("$app_path")
fi

export HOME="$report/home" XDG_RUNTIME_DIR="$report/runtime" XDG_DATA_HOME="$report/data"
export XDG_CONFIG_HOME="$report/config" XDG_CACHE_HOME="$report/cache" PSA_PROFILE_ROOT="$report/profile"
export AVALONIA_TELEMETRY_OPTOUT=1
unset DISPLAY WAYLAND_DISPLAY DBUS_SESSION_BUS_ADDRESS
mkdir -m 700 -- "$HOME" "$XDG_RUNTIME_DIR" "$XDG_DATA_HOME" "$XDG_CONFIG_HOME" "$XDG_CACHE_HOME"

xvfb_pid= wm_pid= app_pid=
cleanup() {
    local status=$?
    if (( status != 0 )) && [[ -n ${DISPLAY:-} ]]; then
        timeout 3 scrot -z "$report/failure.png" || true
    fi
    for pid in "$app_pid" "$wm_pid" "$xvfb_pid"; do
        if [[ -n $pid ]]; then kill "$pid" 2>/dev/null || true; fi
    done
}
trap cleanup EXIT

wait_for() {
    local label=$1
    shift
    for ((attempt=0; attempt<100; attempt++)); do
        if "$@"; then return; fi
        sleep .10
    done
    printf 'Timed out: %s\n' "$label" >&2
    return 1
}

Xvfb -displayfd 3 -screen 0 1440x960x24 -nolisten tcp > "$report/xvfb.log" 2>&1 3> "$report/display" &
xvfb_pid=$!
wait_for 'Xvfb allocated a private display' test -s "$report/display"
export DISPLAY=":$(<"$report/display")"
openbox > "$report/openbox.log" 2>&1 &
wm_pid=$!
window_manager_ready() { wmctrl -m >/dev/null 2>&1; }
wait_for 'Openbox acquired the display' window_manager_ready
if [[ $mode == --html-native ]]; then
    command -v dbus-run-session >/dev/null
    timeout -k 5 100 dbus-run-session -- "${app[@]}" "$report" "$mode" > "$report/app.log" 2>&1
    printf 'PASS WebKit HTML capture, report replacement, and runspace restoration.\n'
    exit 0
fi
if [[ $mode == --large-results-x11 || $mode == --native-workspace-navigation || $mode == --native-workspace-restart ]]; then
    export PSA_SMOKE_PRIVATE_X11="$DISPLAY"
    timeout -k 5 110 "${app[@]}" "$report" "$mode" > "$report/app.log" 2>&1
    printf 'PASS X11 %s.\n' "${mode#--}"
    exit 0
fi
"${app[@]}" > "$report/app.log" 2>&1 &
app_pid=$!
window=$(timeout 18 xdotool search --sync --onlyvisible --limit 1 --name '^PowerShell Analyzer 2026$')
wmctrl -i -r "$window" -e 10,26,42,1110,770
timeout 5 xdotool windowactivate --sync "$window"

key() { xdotool key --clearmodifiers --delay 50 "$@"; }
shot() { timeout 5 scrot -z "$report/$1.png"; }
paste() { printf '%s' "$1" | xclip -selection clipboard -in; key ctrl+v; }
copy() { timeout 3 xclip -selection clipboard -out -target UTF8_STRING; }
ps_path() { printf "'%s'" "${1//\'/\'\'}"; }
is_text() { [[ -f $1 && $(<"$1") == "$2" ]]; }
is_absent() { [[ ! -e $1 ]]; }
assert_clipboard() {
    local expected=$1
    local surface=$2
    key ctrl+a ctrl+c
    local actual
    actual=$(copy)
    if [[ $actual != "$expected" ]]; then
        printf '%s did not match. Expected <%s>; got <%s>.\n' "$surface" "$expected" "$actual" >&2
        return 1
    fi
}
assert_editor() { assert_clipboard "$1" 'Editor text'; }
assert_input() { assert_clipboard "$1" 'Command input'; }

if [[ $mode == --workspace-pickers-only ]]; then
    command -v xprop >/dev/null
    workspace="$HOME/Workspace [north]"
    target="$workspace/Field notes/Relay [7].ps1"
    mkdir -p -- "${target%/*}"
    source=$'# Relay survey\n$Station = "North pier"\n$Reading = 42'
    printf '%s' "$source" > "$report/expected.ps1"

    open_picker() {
        local shortcut=$2
        picker_title=$1
        key "$shortcut"
        picker=$(timeout 15 xdotool search --sync --onlyvisible --limit 1 --name "^$picker_title$")
        wait_for "$picker_title acquired focus" active_window "$picker"
        xprop -id "$picker" WM_NAME WM_CLASS WM_TRANSIENT_FOR
    }
    active_window() { [[ $(xdotool getactivewindow) == "$1" ]]; }
    # GTK may withdraw the picker without destroying its X11 window.
    picker_closed() { ! xdotool search --onlyvisible --limit 1 --name "^$picker_title$" 2>/dev/null | grep -Fxq -- "$picker"; }
    workbench_exited() { ! kill -0 "$app_pid" 2>/dev/null; }
    focus_editor() {
        local width height
        read -r width height < <(xdotool getwindowgeometry "$window" | awk '/Geometry:/ {split($2,size,"x"); print size[1],size[2]}')
        xdotool mousemove --window "$window" "$((width / 2))" "$((height * 3 / 4))" click 1
    }
    return_to_editor() {
        wait_for 'picker closed' picker_closed
        wait_for 'workbench regained focus' active_window "$window"
        focus_editor
    }
    submit_path() {
        xdotool type --clearmodifiers --delay 12 -- "$1"
        sleep .7
        key Return
    }
    compare_saved() { cmp -s "$report/expected.ps1" "$target"; }
    recent_folder() { grep -Fq -- "\"path\":\"$workspace\",\"isFolder\":true" "$PSA_PROFILE_ROOT/recent-workspace.json" 2>/dev/null; }

    printf 'Open the fixture through the system folder picker\n'
    open_picker 'Open Folder' ctrl+shift+o
    key alt+Home
    sleep .5
    shot native-folder-picker
    key ctrl+l
    submit_path "$workspace"
    return_to_editor
    wait_for 'workspace root recorded as a folder' recent_folder

    printf 'Cancel Save As, then save the full draft through the system picker\n'
    key ctrl+n
    focus_editor
    paste "$source"
    open_picker 'Save Script As' ctrl+shift+s
    key Escape
    return_to_editor
    printf 'no editor copy yet' | xclip -selection clipboard -in
    assert_editor "$source"
    is_absent "$target"
    open_picker 'Save Script As' ctrl+shift+s
    key ctrl+a
    shot native-save-as-picker
    submit_path "$target"
    return_to_editor
    wait_for 'Save As wrote the exact UTF-8 bytes' compare_saved
    key ctrl+w

    printf 'Reopen the saved file through the system file picker\n'
    open_picker 'Open File' ctrl+o
    key ctrl+l
    shot native-open-file-picker
    submit_path "$target"
    return_to_editor
    printf 'no reopened editor copy yet' | xclip -selection clipboard -in
    assert_editor "$source"
    compare_saved
    shot native-reopened-editor
    sha256sum "$target"

    printf 'Jump to a pasted workspace file coordinate with the X11 keyboard\n'
    open_picker 'Quick Open' ctrl+t
    paste "$target:3:12"
    shot native-quick-open-coordinate
    accept_coordinate() {
        if picker_closed; then return 0; fi
        if active_window "$picker"; then key Return; fi
        return 1
    }
    wait_for 'Quick Open accepted the indexed file coordinate' accept_coordinate
    wait_for 'source editor regained native focus' active_window "$window"
    printf 'no coordinate copy yet' | xclip -selection clipboard -in
    key shift+Home ctrl+c
    actual=$(copy)
    if [[ $actual != '$Reading = ' ]]; then
        printf 'Unexpected text before the requested caret: <%s>.\n' "$actual" >&2
        exit 1
    fi
    compare_saved
    shot native-quick-open-editor

    key alt+F4
    wait_for 'workbench exited normally' workbench_exited
    wait "$app_pid"
    printf 'PASS X11 folder, Save As cancel/save, Open File, and Quick Open source coordinate with exact bytes.\n'
    exit 0
fi

printf 'Native runspace readiness\n'
ready_command="[IO.File]::WriteAllText($(ps_path "$report/ready.txt"), 'ready')"
for attempt in 1 2 3; do
    key ctrl+p ctrl+a
    xdotool type --clearmodifiers --delay 8 "$ready_command"
    key Return
    if wait_for 'the embedded runspace accepted the readiness command' is_text "$report/ready.txt" ready; then break; fi
    if [[ $attempt == 3 ]]; then exit 1; fi
done

printf 'Native IntelliSense and document focus\n'
key ctrl+n ctrl+e
completion_suffix=' (1) | Out-String # preserve this suffix'
paste "('abc').Su$completion_suffix"
sleep .4
key End
xdotool key --clearmodifiers --repeat "${#completion_suffix}" Left
key ctrl+space
sleep 3
shot native-completion
key Tab
sleep .4
assert_editor "('abc').Substring(1) | Out-String # preserve this suffix"
printf 'PASS Ctrl+Space and Tab replaced only the completion token.\n'

printf 'Native paragraph, line, and region shortcuts\n'
proof=$(ps_path "$report/execute-proof.txt")
source=$(printf '%s\n' "[IO.File]::AppendAllText($proof, 'P')" "[IO.File]::AppendAllText($proof, 'Q')" '' \
    "[IO.File]::AppendAllText($proof, 'L')" '')
for number in {1..9}; do
    source+=$'\n'$(printf '#region @%s Test %s\n[IO.File]::AppendAllText(%s, '\''%s'\'')\n#endregion\n' \
        "$number" "$number" "$proof" "$number")
done
key ctrl+a
paste "$source"
sleep .35
key ctrl+Home F6
wait_for 'F6 ran only the first paragraph' is_text "$report/execute-proof.txt" PQ
key ctrl+Home Down Down Down F7
wait_for 'F7 ran only the fourth line' is_text "$report/execute-proof.txt" PQL
expected=PQL
for number in {1..9}; do
    key "ctrl+$number"
    expected+=$number
    wait_for "Ctrl+$number ran its own region" is_text "$report/execute-proof.txt" "$expected"
done
printf 'PASS F6, F7 and all nine region keys executed the expected source.\n'

printf 'Native command bar focus and return to source\n'
key ctrl+p
key ctrl+BackSpace
sleep .2
is_text "$report/execute-proof.txt" "$expected"
command="[IO.File]::WriteAllText($(ps_path "$report/repl-proof.txt"), 'command bar')"
xdotool type --clearmodifiers --delay 2 "$command"
key Return
wait_for 'Ctrl+P moved focus to the command bar' is_text "$report/repl-proof.txt" 'command bar'
key ctrl+e
assert_editor "$source"
printf 'PASS Ctrl+P, Enter and Ctrl+E transferred focus without modifying the source.\n'

printf 'Native multiline command composition, completion and engine history\n'
repl_report=$(ps_path "$report/multiline-report.txt")
repl_history=$(ps_path "$report/multiline-history.txt")
repl_lines=("\$replReport = @'" 'North relay ready' 'South relay staged' "'@" 'Write-Out $replReport'
    "[IO.File]::AppendAllText($repl_report, \$replReport)")
printf -v repl_draft '%s\n' "${repl_lines[@]}"
repl_draft=${repl_draft%$'\n'}
key ctrl+p ctrl+a
for index in "${!repl_lines[@]}"; do
    if (( index > 0 )); then key shift+Return; fi
    xdotool type --clearmodifiers --delay 2 "${repl_lines[index]}"
done
assert_input "$repl_draft"
is_absent "$report/multiline-report.txt"

key Escape ctrl+Home Down End
xdotool type --clearmodifiers --delay 12 ' (reviewed)'
repl_draft=${repl_draft/North relay ready/North relay ready (reviewed)}
assert_input "$repl_draft"
key Escape ctrl+Home Down Down Down Down
xdotool key --clearmodifiers --repeat 9 Right
key Escape ctrl+space
sleep 3
shot native-multiline-completion
key Tab
repl_draft=${repl_draft/Write-Out /Write-Output }
assert_input "$repl_draft"
is_absent "$report/multiline-report.txt"

printf '%s' $'North relay ready (reviewed)\nSouth relay staged' > "$report/multiline-report.expected"
printf '%s' "$repl_draft" > "$report/multiline-history.expected"
key ctrl+End Return
wait_for 'Enter ran the exact reviewed here-string once' cmp -s "$report/multiline-report.expected" "$report/multiline-report.txt"
key Up
assert_input "$repl_draft"
# Copying selected the whole draft. Start a fresh recall so Down sees the native end caret.
key BackSpace Up Down
history_query="[IO.File]::WriteAllText($repl_history, (Get-History -Count 1).CommandLine)"
paste "$history_query"
assert_input "$history_query"
key ctrl+End Return
wait_for 'PowerShell recorded the verbatim multiline command' cmp -s "$report/multiline-history.expected" "$report/multiline-history.txt"
cmp "$report/multiline-report.expected" "$report/multiline-report.txt"
key ctrl+e
printf 'PASS Shift+Enter, vertical editing, Ctrl+Space/Tab, submission and verbatim PowerShell history.\n'

printf 'Native exact selection\n'
selection="[IO.File]::AppendAllText($proof, 'S')"
key ctrl+a
paste "$selection; [IO.File]::AppendAllText($proof, 'X')"
key ctrl+Home
xdotool key --clearmodifiers --repeat "${#selection}" shift+Right
key ctrl+Return
wait_for 'Ctrl+Enter executed only the selection' is_text "$report/execute-proof.txt" "${expected}S"
printf 'PASS Ctrl+Enter executed the selected expression, not its neighbor.\n'

printf 'Native quick command history and draft restoration\n'
history_proof="$report/history-proof.txt"
older="[IO.File]::AppendAllText($(ps_path "$history_proof"), 'A') # HistoryRelay"
newer="[IO.File]::AppendAllText($(ps_path "$history_proof"), 'B') # HistoryRelay"
key ctrl+p ctrl+a
paste "$older"
key Return
wait_for 'the older command finished' is_text "$history_proof" A
key ctrl+p ctrl+a
paste "$newer"
key Return
wait_for 'the newer command finished' is_text "$history_proof" AB

draft='draft preserved'
key ctrl+p ctrl+a
paste "$draft"
key End shift+ctrl+Left ctrl+r
xdotool type --clearmodifiers --delay 25 HistoryRelay
key Escape ctrl+c
[[ $(copy) == preserved ]]
assert_input "$draft"
key ctrl+r
xdotool type --clearmodifiers --delay 25 HistoryRelay
key Up
shot native-quick-history
# Hold the key across the focus change: typematic Enter must not execute the recalled command.
xdotool keydown Return
sleep 1.2
xdotool keyup Return
is_text "$history_proof" AB
assert_input "$older"
key End Return
wait_for 'a fresh Enter executed the exact recalled command' is_text "$history_proof" ABA
printf 'PASS Ctrl+R, Up, Escape and Enter preserved the draft and recalled without executing.\n'

if [[ $mode == --workbench-only ]]; then
    kill -0 "$app_pid"
    printf 'PASS native Linux workbench keyboard replay (no debugger).\n'
    exit 0
fi

printf 'Native breakpoint and stepping\n'
debug=$(ps_path "$report/debug-proof.txt")
entered=$(ps_path "$report/debug-entered.txt")
stepped=$(ps_path "$report/debug-stepped.txt")
source=$(printf '%s\n' "[IO.File]::WriteAllText($entered, 'entered')" "[IO.File]::WriteAllText($stepped, 'stepped')" \
    "[IO.File]::WriteAllText($debug, 'finished')")
key ctrl+a
paste "$source"
sleep .35
key ctrl+Home Down F9
key F5
wait_for 'F5 began the debug launch' is_text "$report/debug-entered.txt" entered
is_absent "$report/debug-stepped.txt"
is_absent "$report/debug-proof.txt"
shot native-breakpoint
key F10
wait_for 'F10 executed the stopped line' is_text "$report/debug-stepped.txt" stepped
is_absent "$report/debug-proof.txt"
shot native-step-over
key F5
wait_for 'F5 continued after stepping' is_text "$report/debug-proof.txt" finished
kill -0 "$app_pid"
printf 'PASS F9, F5, F10 and F5 hit the breakpoint, stepped and resumed.\n'
printf 'PASS native Linux workbench keyboard replay.\n'
