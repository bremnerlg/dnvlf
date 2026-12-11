#!/usr/bin/env bash
# Builds tests/FileDialogs with msbvlf and runs it with "dnvlf run" against portal-sim.py, a desktop portal
# stand-in on a private session bus. Passes when every CHECK line passes and the portal received the
# app's title, filters, selected filter and initial folder. dnvlf, msbvlf, dbus-daemon and python3 with
# dbus-python and PyGObject must be available.
#
# usage: run-filedialogs.sh [output-folder]
#   output-folder  where the build and the logs go (default: a new temporary folder)
set -euo pipefail

HERE=$(cd "$(dirname "$0")" && pwd)
RUN_TIMEOUT=120

WORK=${1:-$(mktemp -d)}
mkdir -p "$WORK"
WORK=$(cd "$WORK" && pwd)
echo "Working in $WORK"
rm -rf "$WORK/FileDialogs" "$WORK/cache" "$WORK/files" "$WORK/portal.log"
mkdir -p "$WORK/files"
touch "$WORK/files/picked.csv"
cp -r "$HERE/../FileDialogs" "$WORK/FileDialogs"
rm -rf "$WORK/FileDialogs/bin" "$WORK/FileDialogs/obj"
(cd "$WORK/FileDialogs" && msbvlf FileDialogs.sln -restore -p:Configuration=Debug -v:m)

bus_info=$(dbus-daemon --session --fork --print-address=1 --print-pid=1)
DBUS_SESSION_BUS_ADDRESS=$(echo "$bus_info" | sed -n 1p)
bus_pid=$(echo "$bus_info" | sed -n 2p)
export DBUS_SESSION_BUS_ADDRESS
PORTAL_SIM_LOG=$WORK/portal.log PORTAL_SIM_FOLDER=$WORK/files python3 -I "$HERE/portal-sim.py" > "$WORK/sim.log" 2>&1 &
sim=$!
trap 'kill "$sim" "$bus_pid" 2>/dev/null || true' EXIT
for _ in $(seq 50); do grep -q READY "$WORK/sim.log" && break; sleep 0.1; done
grep -q READY "$WORK/sim.log" || { cat "$WORK/sim.log"; echo "FAIL: the portal simulator did not start" >&2; exit 1; }

status=0
XDG_CACHE_HOME=$WORK/cache timeout "$RUN_TIMEOUT" dnvlf run "$WORK/FileDialogs/bin/Debug/FileDialogs.exe" "$WORK/files" 2>&1 | tee "$WORK/app.log" || status=$?
grep -q '^RESULT failures=0$' "$WORK/app.log" || { echo "FAIL: checks failed (exit code $status)" >&2; exit 1; }
python3 -I - "$WORK/portal.log" "$WORK/files" <<'PY'
import json, sys
requests = [json.loads(line) for line in open(sys.argv[1])]
first = requests[0]
expected = {
    "title": first["title"] == "Import profile",
    "filters": [f[0] for f in first["options"]["filters"]] == ["Profiles (*.ezi)", "CSV files (*.csv)", "All files (*.*)"],
    "all files glob": first["options"]["filters"][2][1] == [[0, "*"]],
    "case-insensitive glob": first["options"]["filters"][0][1] == [[0, "*.[eE][zZ][iI]"]],
    "current_filter": first["options"]["current_filter"][0] == "CSV files (*.csv)",
    "current_folder": first["options"]["current_folder"] == sys.argv[2],
    "save current_name": requests[2]["method"] == "SaveFile" and requests[2]["options"]["current_name"] == "report",
}
for name, passed in expected.items():
    print("CHECK " + ("pass" if passed else "FAIL") + " portal received " + name)
sys.exit(0 if all(expected.values()) else 1)
PY
echo "PASS"
