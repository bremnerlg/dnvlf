#!/usr/bin/env bash
# Builds tests/InputWpf with msbvlf, runs the exe with "dnvlf run" under Xvfb and clicks its button twice
# with real X input (xclick.py), so the clicks reach WPF through GLFW's input callbacks. Passes when the app
# prints a RESULT line and exits with 0: the first press threw inside the input callback and reached
# DispatcherUnhandledException, and the click handler ran with the dispatcher's synchronization context and
# resumed on the UI thread after an await, and user32's GetCursorPos, MonitorFromPoint and GetMonitorInfo
# answered with the pointer xclick.py placed and the Xvfb screen, GetWindowRect and GetClientRect with the
# window's position and size, and a modal dialog opened without a window manager. dnvlf and msbvlf must be on PATH.
#
# usage: run-inputwpf.sh [output-folder]
#   output-folder  where the build and the logs go (default: a new temporary folder)
set -euo pipefail

HERE=$(cd "$(dirname "$0")" && pwd)
SCREEN_WIDTH=1280
SCREEN_HEIGHT=800
SCREEN=${SCREEN_WIDTH}x${SCREEN_HEIGHT}x24
RUN_TIMEOUT=120
CLICKS=2

if [ "${1:-}" = "--inner" ]; then
	# Runs inside Xvfb: starts the app, clicks it, waits for its exit.
	WORK=$2
	export XDG_CACHE_HOME=$WORK/cache
	export INPUTWPF_POINTER_FILE=$WORK/pointer.txt INPUTWPF_SCREEN="$SCREEN_WIDTH $SCREEN_HEIGHT"
	rm -f "$INPUTWPF_POINTER_FILE"
	dnvlf run "$WORK/InputWpf/bin/Debug/InputWpf.exe" > "$WORK/app.log" 2>&1 &
	app=$!
	python3 -I "$HERE/xclick.py" "$DISPLAY" InputWpf "$CLICKS" "$INPUTWPF_POINTER_FILE"
	status=0
	wait "$app" || status=$?
	cat "$WORK/app.log"
	grep -q '^RESULT ' "$WORK/app.log" || { echo "FAIL: the app printed no RESULT line" >&2; exit 1; }
	[ "$status" -eq 0 ] || { echo "FAIL: the app exited with code $status" >&2; exit 1; }
	exit 0
fi

WORK=${1:-$(mktemp -d)}
mkdir -p "$WORK"
echo "Working in $WORK"
rm -rf "$WORK/InputWpf" "$WORK/cache"
cp -r "$HERE/../InputWpf" "$WORK/InputWpf"
rm -rf "$WORK/InputWpf/bin" "$WORK/InputWpf/obj"

(cd "$WORK/InputWpf" && msbvlf InputWpf.sln -restore -p:Configuration=Debug -v:m)
timeout "$RUN_TIMEOUT" xvfb-run -a -s "-screen 0 $SCREEN" "$0" --inner "$WORK"
echo "PASS"
