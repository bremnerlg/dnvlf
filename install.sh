#!/usr/bin/env bash
# Installs the .NET Vendor Lock Free toolchain for the current user:
#   - clones the msbuild, wpf and nuget forks of the chosen SDK band (see bands.tsv) into
#     .build/<band>/ and builds MSBuild VLF, the WPF VLF XAML compiler and the NuGet VLF
#     restore tasks from them,
#   - assembles the VLF SDK (a copy of a stock .NET SDK with them laid over it) in $DNVLF_PREFIX,
#   - installs the msbvlf and dnvlf commands in $DNVLF_BIN.
# The stock SDK is never modified. Running the script again rebuilds and replaces the VLF SDK.
#
# Settings (environment variables):
#   DNVLF_BAND          SDK band, a row of bands.tsv            (default: the last row)
#   DNVLF_FORK_BASE     where the forks are cloned from       (default: https://github.com/bremnerlg)
#   DNVLF_STOCK_DOTNET  stock .NET install to copy           (default: ~/.dotnet)
#   DNVLF_PREFIX        where the VLF SDK is assembled        (default: ~/.dotnet-dnvlf)
#   DNVLF_BIN           where msbvlf and dnvlf are installed  (default: ~/.local/bin)
set -euo pipefail

SRE_VERSION=6.0.0
REFASM_VERSION=1.0.3
COMPAT_VERSION=10.0.0
CONFIGURATION=Debug

ROOT=$(cd "$(dirname "$0")" && pwd)
FORK_BASE=${DNVLF_FORK_BASE:-https://github.com/bremnerlg}
STOCK=${DNVLF_STOCK_DOTNET:-$HOME/.dotnet}
PREFIX=${DNVLF_PREFIX:-$HOME/.dotnet-dnvlf}
BIN=${DNVLF_BIN:-$HOME/.local/bin}
NUGET=${NUGET_PACKAGES:-$HOME/.nuget/packages}
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

# bands.tsv: one row per SDK band; columns are
# band, sdk_version, msbuild_branch, wpf_branch, nuget_branch, sdk_branch, upstream_bases, notes.
if [ -n "${DNVLF_BAND:-}" ]; then
	band_row=$(awk -F'	' -v band="$DNVLF_BAND" '$1 == band' "$ROOT/bands.tsv" | head -n 1)
else
	band_row=$(grep -v '^band	' "$ROOT/bands.tsv" | tail -n 1)
fi
[ -n "$band_row" ] || { echo "SDK band ${DNVLF_BAND:-} not found in bands.tsv" >&2; exit 1; }
IFS='	' read -r BAND SDK_VERSION MSBUILD_BRANCH WPF_BRANCH NUGET_BRANCH _ <<EOF
$band_row
EOF

step() { printf '\n==> %s\n' "$*"; }

has_icu() {
	ls /usr/lib/libicuuc.so.* /usr/lib/*/libicuuc.so.* /usr/lib64/libicuuc.so.* >/dev/null 2>&1
}

if ! has_icu; then
	echo "No ICU library found: running .NET in invariant globalization mode."
	export DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
fi

step "Stock .NET SDK $SDK_VERSION in $STOCK"
if [ ! -d "$STOCK/sdk/$SDK_VERSION" ]; then
	installer=$(mktemp)
	curl -sSL https://dot.net/v1/dotnet-install.sh -o "$installer"
	bash "$installer" --version "$SDK_VERSION" --install-dir "$STOCK" --no-path
	rm -f "$installer"
fi
"$STOCK/dotnet" --list-sdks | grep -q "^$SDK_VERSION " || { echo "SDK $SDK_VERSION missing in $STOCK" >&2; exit 1; }

step "Fetching the msbuild, wpf and nuget forks of band $BAND"
BUILD_DIR=$ROOT/.build/$BAND
mkdir -p "$BUILD_DIR"
# clone_fork <directory> <repository> <branch>: shallow clone, or fetch and reset an existing clone.
clone_fork() {
	if [ -d "$BUILD_DIR/$1/.git" ]; then
		git -C "$BUILD_DIR/$1" remote set-url origin "$FORK_BASE/$2.git"
		git -C "$BUILD_DIR/$1" fetch -q --depth 1 origin "$3"
		git -C "$BUILD_DIR/$1" checkout -q -f -B "$3" FETCH_HEAD
	else
		git clone -q --depth 1 --branch "$3" "$FORK_BASE/$2.git" "$BUILD_DIR/$1"
	fi
}
clone_fork msbuild msbuild "$MSBUILD_BRANCH"
clone_fork wpf wpf "$WPF_BRANCH"
clone_fork nuget NuGet.Client "$NUGET_BRANCH"

step "Building MSBuild VLF (msbuild)"
MSB=$BUILD_DIR/msbuild
# eng/common/build.sh --restore installs the repository's pinned SDK in msbuild/.dotnet and restores
# without building (msbuild's own build.sh always builds too). Only the engine itself is built,
# because the repository's test projects need ICU.
"$MSB/eng/common/build.sh" --restore --configuration "$CONFIGURATION"
"$MSB/.dotnet/dotnet" build "$MSB/src/MSBuild/MSBuild.csproj" -c "$CONFIGURATION" -f net10.0 -v minimal -clp:NoSummary
MSB_OUT=$MSB/artifacts/bin/MSBuild/$CONFIGURATION/net10.0

step "Building the WPF VLF XAML compiler (wpf)"
# The wpf repository's own build.sh needs Windows-only native tools, so only PresentationBuildTasks is built.
PBT_PROJECT=$BUILD_DIR/wpf/src/Microsoft.DotNet.Wpf/src/PresentationBuildTasks/PresentationBuildTasks.csproj
"$STOCK/dotnet" build "$PBT_PROJECT" -c "$CONFIGURATION" -p:TargetFrameworks=net10.0 -v minimal -clp:NoSummary
PBT_OUT=$BUILD_DIR/wpf/artifacts/bin/PresentationBuildTasks/$CONFIGURATION/net10.0

step "Building NuGet VLF restore tasks (nuget)"
NUGET_TASKS_PROJECT=$BUILD_DIR/nuget/src/NuGet.Core/NuGet.Build.Tasks/NuGet.Build.Tasks.csproj
"$STOCK/dotnet" build "$NUGET_TASKS_PROJECT" -c "$CONFIGURATION" -v minimal -clp:NoSummary
NUGET_TASKS_OUT=$BUILD_DIR/nuget/artifacts/NuGet.Build.Tasks/bin/$CONFIGURATION/net10.0

step "Downloading the .NET Framework support packages"
scratch=$(mktemp -d)
cat > "$scratch/vlf-packages.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
	<PropertyGroup><TargetFramework>net472</TargetFramework></PropertyGroup>
	<ItemGroup>
		<PackageReference Include="System.Resources.Extensions" Version="$SRE_VERSION" />
		<PackageReference Include="Microsoft.NETFramework.ReferenceAssemblies.net472" Version="$REFASM_VERSION" />
	</ItemGroup>
</Project>
EOF
"$STOCK/dotnet" restore "$scratch/vlf-packages.csproj" -v quiet
# .NET ships these .NET Framework assemblies only as packages; license providers of
# vendor components need them while licenses.licx files are compiled.
cat > "$scratch/compat-packages.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
	<PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
	<ItemGroup>
		<PackageDownload Include="System.Security.Permissions" Version="[$COMPAT_VERSION]" />
		<PackageDownload Include="System.Drawing.Common" Version="[$COMPAT_VERSION]" />
		<PackageDownload Include="System.Windows.Extensions" Version="[$COMPAT_VERSION]" />
	</ItemGroup>
</Project>
EOF
"$STOCK/dotnet" restore "$scratch/compat-packages.csproj" -v quiet
rm -rf "$scratch"

step "Assembling the VLF SDK in $PREFIX"
rm -rf "$PREFIX"
cp -a "$STOCK" "$PREFIX"
# Keep only the SDK that VLF patches, so no global.json can select an unpatched one.
for sdk in "$PREFIX"/sdk/*/; do
	[ "$(basename "$sdk")" = "$SDK_VERSION" ] || rm -rf "$sdk"
done
SDK=$PREFIX/sdk/$SDK_VERSION

cp -f "$MSB_OUT"/Microsoft.Build*.dll "$MSB_OUT"/MSBuild.dll "$MSB_OUT"/Microsoft.NET.StringTools.dll "$SDK/"
cp -f "$MSB/src/Tasks/Microsoft.Common.CurrentVersion.targets" \
	"$MSB/src/Tasks/Microsoft.NETFramework.CurrentVersion.targets" \
	"$MSB/src/Tasks/Microsoft.WinFx.targets" "$SDK/"
cp -f "$PBT_OUT/PresentationBuildTasks.dll" "$SDK/Sdks/Microsoft.NET.Sdk.WindowsDesktop/tools/net10.0/"
cp -f "$NUGET_TASKS_OUT"/NuGet.*.dll "$NUGET_TASKS_OUT/NuGet.targets" "$SDK/"

mkdir -p "$SDK/dnvlf/ReferenceAssemblies/.NETFramework" "$SDK/dnvlf/netfx"
cp -a "$NUGET/microsoft.netframework.referenceassemblies.net472/$REFASM_VERSION/build/.NETFramework/v4.7.2" \
	"$SDK/dnvlf/ReferenceAssemblies/.NETFramework/"
cp -f "$NUGET/system.resources.extensions/$SRE_VERSION/lib/net461/System.Resources.Extensions.dll" "$SDK/dnvlf/netfx/"
mkdir -p "$SDK/dnvlf/netcore"
for package in system.security.permissions system.drawing.common system.windows.extensions; do
	cp -f "$NUGET/$package/$COMPAT_VERSION/lib/net10.0/"*.dll "$SDK/dnvlf/netcore/"
done

step "Installing msbvlf and dnvlf in $BIN"
mkdir -p "$BIN"
for command in msbvlf dnvlf; do
	[ "$command" = msbvlf ] && verb=" msbuild" || verb=""
	cat > "$BIN/$command" <<EOF
#!/bin/sh
# .NET Vendor Lock Free: runs the VLF SDK in $PREFIX.
if ! ls /usr/lib/libicuuc.so.* /usr/lib/*/libicuuc.so.* /usr/lib64/libicuuc.so.* >/dev/null 2>&1; then
	export DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
fi
exec "$PREFIX/dotnet"$verb "\$@"
EOF
	chmod +x "$BIN/$command"
done

step "Done"
"$BIN/msbvlf" -version
case ":$PATH:" in
	*":$BIN:"*) ;;
	*) echo "Add $BIN to PATH to run msbvlf and dnvlf by name." ;;
esac
