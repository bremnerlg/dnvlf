#!/usr/bin/env bash
# Builds tests/WindowsShell with msbvlf and runs it with "dnvlf run" in a scratch HOME, with a recording
# xdg-open first on PATH. Passes when every CHECK line passes. dnvlf and msbvlf must be on PATH.
#
# usage: run-windowsshell.sh [output-folder]
#   output-folder  where the build, the scratch home and the logs go (default: a new temporary folder)
set -euo pipefail

HERE=$(cd "$(dirname "$0")" && pwd)
RUN_TIMEOUT=120

WORK=${1:-$(mktemp -d)}
mkdir -p "$WORK"
WORK=$(cd "$WORK" && pwd)
echo "Working in $WORK"
rm -rf "$WORK/WindowsShell" "$WORK/home" "$WORK/bin"
cp -r "$HERE/../WindowsShell" "$WORK/WindowsShell"
rm -rf "$WORK/WindowsShell/bin" "$WORK/WindowsShell/obj"
(cd "$WORK/WindowsShell" && msbvlf WindowsShell.sln -restore -p:Configuration=Debug -v:m)

mkdir -p "$WORK/home" "$WORK/bin"
cat > "$WORK/bin/xdg-open" <<'SCRIPT'
#!/bin/sh
printf '%s\n' "$1" >> "$HOME/opened.txt"
SCRIPT
chmod +x "$WORK/bin/xdg-open"
launcher=$(command -v dnvlf)

status=0
(cd "$WORK/home" && HOME=$WORK/home XDG_CACHE_HOME=$WORK/cache PATH="$WORK/bin:$(dirname "$launcher"):$PATH" \
	timeout "$RUN_TIMEOUT" dnvlf run "$WORK/WindowsShell/bin/Debug/WindowsShell.exe") | tee "$WORK/app.log" || status=$?
grep -q '^RESULT failures=0$' "$WORK/app.log" || { echo "FAIL: checks failed (exit code $status)" >&2; exit 1; }
echo "PASS"
