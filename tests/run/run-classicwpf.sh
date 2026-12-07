#!/usr/bin/env bash
# Builds tests/ClassicWpf with msbvlf, runs the exe with "dnvlf run" under Xvfb and checks the result:
# the app exits with code 0, a screenshot of its window exists, is not blank and matches the Windows
# reference (see compare.py). dnvlf and msbvlf must be on PATH.
#
# usage: run-classicwpf.sh [output-folder]
#   output-folder  where the build, the logs and classicwpf.png go (default: a new temporary folder)
set -euo pipefail

HERE=$(cd "$(dirname "$0")" && pwd)
SCREEN=1280x800x24
RENDER_TIMEOUT=60
RUN_TIMEOUT=120
EXIT_DELAY_MS=3000

if [ "${1:-}" = "--inner" ]; then
	# Runs inside Xvfb: starts the app, captures its window once it has rendered, waits for its exit.
	WORK=$2
	export XDG_CACHE_HOME=$WORK/cache
	export DNVLF_EXIT_AFTER_RENDER=$EXIT_DELAY_MS
	dnvlf run "$WORK/ClassicWpf/bin/Debug/ClassicWpf.exe" > "$WORK/app.log" 2>&1 &
	app=$!
	marker=$XDG_CACHE_HOME/dnvlf/ClassicWpf/rendered
	for _ in $(seq $((RENDER_TIMEOUT * 10))); do
		[ -f "$marker" ] && break
		kill -0 "$app" 2>/dev/null || break
		sleep 0.1
	done
	[ -f "$marker" ] || { echo "FAIL: the main window did not render" >&2; cat "$WORK/app.log" >&2; exit 1; }
	window=$(xwininfo -root -tree | grep '"ClassicWpf"' | head -n 1 | awk '{print $1}')
	[ -n "$window" ] || { echo "FAIL: no X window titled ClassicWpf" >&2; exit 1; }
	python3 -I "$HERE/xshot.py" "$DISPLAY" "$window" "$WORK/classicwpf.png"
	status=0
	wait "$app" || status=$?
	[ "$status" -eq 0 ] || { echo "FAIL: the app exited with code $status" >&2; cat "$WORK/app.log" >&2; exit 1; }
	exit 0
fi

WORK=${1:-$(mktemp -d)}
mkdir -p "$WORK"
echo "Working in $WORK"
rm -rf "$WORK/ClassicWpf" "$WORK/classicwpf.png" "$WORK/cache"
cp -r "$HERE/../ClassicWpf" "$WORK/ClassicWpf"
rm -rf "$WORK/ClassicWpf/bin" "$WORK/ClassicWpf/obj" "$WORK/ClassicWpf/packages"

(cd "$WORK/ClassicWpf" && msbvlf ClassicWpf.sln -restore -p:Configuration=Debug -v:m)
timeout "$RUN_TIMEOUT" xvfb-run -a -s "-screen 0 $SCREEN" "$0" --inner "$WORK"

[ -f "$WORK/classicwpf.png" ] || { echo "FAIL: no screenshot" >&2; exit 1; }
python3 -I "$HERE/compare.py" --distinct-colours "$WORK/classicwpf.png"
python3 -I "$HERE/compare.py" "$HERE/reference/classicwpf-windows.png" "$WORK/classicwpf.png"
echo "PASS"
