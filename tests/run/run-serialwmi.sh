#!/usr/bin/env bash
# Builds tests/SerialWmi with msbvlf and runs it with "dnvlf run" against socat pseudo-terminals: COM9 is
# one end of a pair presented as a CP210x USB-UART bridge through DNVLF_COM_PORTS, COM10 a second pair the
# program starts and stops to raise WMI device events. Passes when every CHECK line passes. dnvlf, msbvlf
# and socat must be on PATH.
#
# usage: run-serialwmi.sh [output-folder]
#   output-folder  where the build, the pseudo-terminal links and the logs go (default: a new temporary folder)
set -euo pipefail

HERE=$(cd "$(dirname "$0")" && pwd)
RUN_TIMEOUT=120

WORK=${1:-$(mktemp -d)}
mkdir -p "$WORK"
echo "Working in $WORK"
rm -rf "$WORK/SerialWmi" "$WORK/cache" "$WORK/tty"
mkdir -p "$WORK/tty" "$WORK/home"
cp -r "$HERE/../SerialWmi" "$WORK/SerialWmi"
rm -rf "$WORK/SerialWmi/bin" "$WORK/SerialWmi/obj"
(cd "$WORK/SerialWmi" && msbvlf SerialWmi.sln -restore -p:Configuration=Debug -v:m)

socat pty,raw,echo=0,link="$WORK/tty/ttyA" pty,raw,echo=0,link="$WORK/tty/ttyB" &
pair=$!
trap 'kill "$pair" 2>/dev/null || true' EXIT
for _ in 1 2 3 4 5 6 7 8 9 10; do [ -e "$WORK/tty/ttyA" ] && break; sleep 0.2; done

status=0
XDG_CACHE_HOME=$WORK/cache DNVLF_COM_PORTS="COM9=$WORK/tty/ttyA,10C4:EA60;COM10=$WORK/tty/ttyC" \
	timeout "$RUN_TIMEOUT" dnvlf run "$WORK/SerialWmi/bin/Debug/SerialWmi.exe" "$WORK/tty" | tee "$WORK/app.log" || status=$?
grep -q '^RESULT failures=0$' "$WORK/app.log" || { echo "FAIL: checks failed (exit code $status)" >&2; exit 1; }
echo "PASS"
