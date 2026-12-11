#!/usr/bin/env bash
# Builds tests/BluetoothSpp with msbvlf and runs it with "dnvlf run" against bluez-sim.py, a BlueZ
# stand-in on a private D-Bus bus given to the app as its system bus. Passes when every CHECK line passes.
# dnvlf, msbvlf, dbus-daemon and python3 with dbus-python and PyGObject must be available.
#
# usage: run-bluetooth.sh [output-folder]
#   output-folder  where the build and the logs go (default: a new temporary folder)
set -euo pipefail

HERE=$(cd "$(dirname "$0")" && pwd)
RUN_TIMEOUT=120

WORK=${1:-$(mktemp -d)}
mkdir -p "$WORK"
echo "Working in $WORK"
rm -rf "$WORK/BluetoothSpp" "$WORK/cache"
cp -r "$HERE/../BluetoothSpp" "$WORK/BluetoothSpp"
rm -rf "$WORK/BluetoothSpp/bin" "$WORK/BluetoothSpp/obj"
(cd "$WORK/BluetoothSpp" && msbvlf BluetoothSpp.sln -restore -p:Configuration=Debug -v:m)

bus_info=$(dbus-daemon --session --fork --print-address=1 --print-pid=1)
DBUS_SYSTEM_BUS_ADDRESS=$(echo "$bus_info" | sed -n 1p)
bus_pid=$(echo "$bus_info" | sed -n 2p)
export DBUS_SYSTEM_BUS_ADDRESS
python3 -I "$HERE/bluez-sim.py" > "$WORK/sim.log" 2>&1 &
sim=$!
trap 'kill "$sim" "$bus_pid" 2>/dev/null || true' EXIT
for _ in $(seq 50); do grep -q READY "$WORK/sim.log" && break; sleep 0.1; done
grep -q READY "$WORK/sim.log" || { cat "$WORK/sim.log"; echo "FAIL: the BlueZ simulator did not start" >&2; exit 1; }

status=0
XDG_CACHE_HOME=$WORK/cache timeout "$RUN_TIMEOUT" dnvlf run "$WORK/BluetoothSpp/bin/Debug/BluetoothSpp.exe" | tee "$WORK/app.log" || status=$?
grep -q '^RESULT failures=0$' "$WORK/app.log" || { cat "$WORK/sim.log"; echo "FAIL: checks failed (exit code $status)" >&2; exit 1; }
echo "PASS"
