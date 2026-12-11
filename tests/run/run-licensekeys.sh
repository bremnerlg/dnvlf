#!/usr/bin/env bash
# Writes a .licenses resource with make-licenses.py, builds tests/LicenseKeys with it embedded (msbvlf) and
# runs it with "dnvlf run". Passes when the app reads the stored licence key. dnvlf, msbvlf and python3
# must be on PATH.
#
# usage: run-licensekeys.sh [output-folder]
#   output-folder  where the build and the logs go (default: a new temporary folder)
set -euo pipefail

HERE=$(cd "$(dirname "$0")" && pwd)
RUN_TIMEOUT=120
TYPE_NAME="LicenseKeys.Licensed, LicenseKeys, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null"

WORK=${1:-$(mktemp -d)}
mkdir -p "$WORK"
echo "Working in $WORK"
rm -rf "$WORK/LicenseKeys" "$WORK/cache"
cp -r "$HERE/../LicenseKeys" "$WORK/LicenseKeys"
rm -rf "$WORK/LicenseKeys/bin" "$WORK/LicenseKeys/obj"
python3 -I "$HERE/make-licenses.py" "$WORK/LicenseKeys/LicenseKeys.exe.licenses" LICENSEKEYS.EXE "$TYPE_NAME" dnvlf-licence-key
(cd "$WORK/LicenseKeys" && msbvlf LicenseKeys.sln -restore -p:Configuration=Debug -v:m)

status=0
XDG_CACHE_HOME=$WORK/cache timeout "$RUN_TIMEOUT" dnvlf run "$WORK/LicenseKeys/bin/Debug/LicenseKeys.exe" 2>&1 | tee "$WORK/app.log" || status=$?
grep -q '^RESULT failures=0$' "$WORK/app.log" || { echo "FAIL: checks failed (exit code $status)" >&2; exit 1; }
echo "PASS"
