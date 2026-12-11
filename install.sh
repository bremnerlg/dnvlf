#!/usr/bin/env bash
# Installs the .NET Vendor Lock-In Free toolchain for the current user:
#   - clones the msbuild, wpf and nuget forks of the chosen SDK band (see bands.tsv) into
#     .build/<band>/ and builds MSBuild VLF, the WPF VLF XAML compiler and the NuGet VLF
#     restore tasks from them,
#   - assembles the VLF SDK (a copy of a stock .NET SDK with them laid over it) in $DNVLF_PREFIX,
#   - assembles the WPF runtime of "dnvlf run" (LibreWPF as the shared framework Dnvlf.WindowsDesktop.App,
#     the startup hook, the launcher and the fonts) in the same SDK folder,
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

SELAWIK_URL=https://github.com/microsoft/Selawik/releases/download/1.01/Selawik_Release.zip
SELAWIK_SHA256=3f62c51e05e3b5a1e6241cf92a371f0be2ea1183aa87b30718bbd40832a8d423
SELAWIK_LICENSE_URL=https://raw.githubusercontent.com/microsoft/Selawik/1.01/LICENSE.txt
SRE_VERSION=6.0.0
REFASM_VERSION=1.0.3
# The .NET Framework versions whose reference assemblies the VLF SDK bundles (B5).
REFASM_FRAMEWORKS="net20 net35 net40 net45 net451 net452 net46 net461 net462 net47 net471 net472 net48 net481"
COMPAT_VERSION=10.0.0
CONFIGURATION=Debug

ROOT=$(cd "$(dirname "$0")" && pwd)
FORK_BASE=${DNVLF_FORK_BASE:-https://github.com/bremnerlg}
STOCK=${DNVLF_STOCK_DOTNET:-$HOME/.dotnet}
PREFIX=${DNVLF_PREFIX:-$HOME/.dotnet-dnvlf}
ASSEMBLY_FOLDER=${DNVLF_ASSEMBLY_FOLDER:-${XDG_DATA_HOME:-$HOME/.local/share}/dnvlf/assembly-folders}
BIN=${DNVLF_BIN:-$HOME/.local/bin}
NUGET=${NUGET_PACKAGES:-$HOME/.nuget/packages}
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

# bands.tsv: one row per SDK band; columns are
# band, sdk_version, msbuild_branch, wpf_branch, nuget_branch, sdk_branch, upstream_bases, notes, librewpf_version,
# librewinforms_version.
band=${DNVLF_BAND:-$(tail -n 1 "$ROOT/bands.tsv" | cut -f1)}
band_row=$(awk -F'\t' -v b="$band" '$1==b' "$ROOT/bands.tsv" | head -n 1)
[ -n "$band_row" ] || { echo "SDK band $band not found in bands.tsv" >&2; exit 1; }
IFS='	' read -r BAND SDK_VERSION MSBUILD_BRANCH WPF_BRANCH NUGET_BRANCH _ <<EOF
$band_row
EOF
LIBREWPF_VERSION=$(printf '%s
' "$band_row" | cut -f9)
[ -n "$LIBREWPF_VERSION" ] || { echo "Column librewpf_version of band $band is empty in bands.tsv" >&2; exit 1; }
LIBREWINFORMS_VERSION=$(printf '%s
' "$band_row" | cut -f10)
[ -n "$LIBREWINFORMS_VERSION" ] || { echo "Column librewinforms_version of band $band is empty in bands.tsv" >&2; exit 1; }

step() { printf '\n==> %s\n' "$*"; }

has_icu() {
	local lib
	for lib in /usr/lib/libicuuc.so.* /usr/lib/*/libicuuc.so.* /usr/lib64/libicuuc.so.*; do
		[ -e "$lib" ] && return 0
	done
	return 1
}

# Without ICU, .NET runs in invariant globalization mode, where MSBuild recognises no culture: a culture
# resx such as strings.de.resx is then embedded as a neutral resource instead of a satellite assembly,
# with no warning. So install.sh, msbvlf and dnvlf stop instead.
NO_ICU_MESSAGE="No ICU library found. dnvlf needs ICU to build culture-specific resources as Windows does: install it with install-deps.sh."
if ! has_icu; then
	echo "$NO_ICU_MESSAGE" >&2
	exit 1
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
# The repository restores with /warnaserror, and NuGet's audit reads a live advisory database, so a
# new advisory for any package in the repository would fail an unchanged band. The audit is off for
# this build only: the VLF SDK takes just the MSBuild assemblies from it, not their package dependencies.
"$MSB/eng/common/build.sh" --restore --configuration "$CONFIGURATION" -p:NuGetAudit=false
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
# .NET ships the three compat assemblies only as packages; license providers of
# vendor components need them while licenses.licx files are compiled.
scratch=$(mktemp -d)
cat > "$scratch/vlf-packages.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
	<PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
	<ItemGroup>
		<PackageDownload Include="System.Resources.Extensions" Version="[$SRE_VERSION]" />
$(for framework in $REFASM_FRAMEWORKS; do
	printf '\t\t<PackageDownload Include="Microsoft.NETFramework.ReferenceAssemblies.%s" Version="[%s]" />\n' "$framework" "$REFASM_VERSION"
done)
		<PackageDownload Include="System.Security.Permissions" Version="[$COMPAT_VERSION]" />
		<PackageDownload Include="System.Drawing.Common" Version="[$COMPAT_VERSION]" />
		<PackageDownload Include="System.Windows.Extensions" Version="[$COMPAT_VERSION]" />
	</ItemGroup>
</Project>
EOF
"$STOCK/dotnet" restore "$scratch/vlf-packages.csproj" -v quiet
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
for framework in $REFASM_FRAMEWORKS; do
	cp -a "$NUGET/microsoft.netframework.referenceassemblies.$framework/$REFASM_VERSION/build/.NETFramework/"v* \
		"$SDK/dnvlf/ReferenceAssemblies/.NETFramework/"
done
# The IntelliSense files are most of each package and no build reads them; RedistList/FrameworkList.xml stays.
find "$SDK/dnvlf/ReferenceAssemblies" -name '*.xml' ! -path '*/RedistList/*' -delete
cp -f "$NUGET/system.resources.extensions/$SRE_VERSION/lib/net461/System.Resources.Extensions.dll" "$SDK/dnvlf/netfx/"
mkdir -p "$SDK/dnvlf/netcore"
# Visual Studio's AssemblyFolders.config lets Windows builds resolve assemblies from Visual Studio's folders,
# such as Microsoft.mshtml from Common7/IDE/PublicAssemblies. This one lists one folder, kept outside the prefix
# so that reinstalling keeps what is copied into it.
mkdir -p "$ASSEMBLY_FOLDER"
cat > "$SDK/AssemblyFolders.config" <<EOF
<?xml version="1.0" encoding="utf-8"?>
<AssemblyFoldersConfig>
  <AssemblyFolders>
    <AssemblyFolder>
      <Name>dnvlf assembly folder</Name>
      <FrameworkVersion>v2.0.50727</FrameworkVersion>
      <Path>$ASSEMBLY_FOLDER/</Path>
    </AssemblyFolder>
  </AssemblyFolders>
</AssemblyFoldersConfig>
EOF
for package in system.security.permissions system.drawing.common system.windows.extensions; do
	cp -f "$NUGET/$package/$COMPAT_VERSION/lib/net10.0/"*.dll "$SDK/dnvlf/netcore/"
done

step "Assembling the WPF runtime for dnvlf run (LibreWPF $LIBREWPF_VERSION, LibreWinForms $LIBREWINFORMS_VERSION)"
# A throwaway LibreWPF.Sdk app is built to get LibreWPF and its native libraries the way NuGet resolves
# them. Its output, without the app itself, becomes the shared framework Dnvlf.WindowsDesktop.App, which
# "dnvlf run" adds to the runtime of an existing .NET Framework exe.
command -v python3 >/dev/null || { echo "python3 is needed to assemble the WPF runtime" >&2; exit 1; }
scratch=$(mktemp -d)
cat > "$scratch/DnvlfWpfRuntime.csproj" <<EOF
<Project Sdk="LibreWPF.Sdk/$LIBREWPF_VERSION">
	<PropertyGroup>
		<OutputType>WinExe</OutputType>
		<TargetFramework>net10.0-windows</TargetFramework>
		<UseWPF>true</UseWPF>
	</PropertyGroup>
	<ItemGroup>
		<!-- .NET Framework apps reference System.Management for WMI. Off Windows its assembly throws
		     PlatformNotSupportedException, which apps catch as a WMI failure; without it they cannot load
		     the types that use it at all. -->
		<PackageReference Include="System.Management" Version="$COMPAT_VERSION" />
		<!-- The System.dll of .NET forwards SerialPort to System.IO.Ports, which is not part of .NET's shared
		     framework; the Linux build of the package talks to the serial driver through termios. -->
		<PackageReference Include="System.IO.Ports" Version="$COMPAT_VERSION" />
		<!-- WPF apps use Windows Forms too (message filters, Screen, the WinForms file dialogs). Restored with
		     LibreWPF, NuGet picks one System.Private.Windows.Core for both. -->
		<PackageReference Include="LibreWinForms.System.Windows.Forms" Version="$LIBREWINFORMS_VERSION" />
		<!-- The backend that LibreWinForms.Sdk's bootstrap registers (ProGpuPlatform.Register) and WPF's
		     WindowsFormsHost; the startup hook registers both for an existing exe. -->
		<PackageReference Include="LibreWinForms.ProGPU" Version="$LIBREWINFORMS_VERSION" />
		<PackageReference Include="LibreWinForms.WindowsFormsIntegration" Version="$LIBREWINFORMS_VERSION" />
	</ItemGroup>
</Project>
EOF
cat > "$scratch/Program.cs" <<EOF
internal static class Program
{
	[System.STAThread]
	private static void Main() { }
}
EOF
shim_option=
if ! command -v cc >/dev/null; then
	echo "No C compiler found: the Win32 stand-in libraries (user32.dll.so and others) are not built."
	shim_option=-p:ProGpuWpfEnableWin32CompatShim=false
fi
"$STOCK/dotnet" build "$scratch/DnvlfWpfRuntime.csproj" -c Release -v minimal -clp:NoSummary $shim_option
FRAMEWORK=$PREFIX/shared/Dnvlf.WindowsDesktop.App/$LIBREWPF_VERSION
python3 "$ROOT/run/make-framework.py" "$scratch/bin/Release/net10.0-windows" DnvlfWpfRuntime "$FRAMEWORK" Dnvlf.WindowsDesktop.App
if [ -z "$shim_option" ]; then
	# The Win32 stand-ins again, from LibreWPF.Sdk's source and run/shims/win32extra.c, which adds the
	# functions LibreWPF does not implement and replaces a few (renamed in LibreWPF's source here, as the
	# replacements fall back to them). LibreWPF.Sdk installs one library under every name.
	cc -c -fPIC -O2 -fvisibility=hidden -DGetCursorPos=librewpf_GetCursorPos -DGetMonitorInfo=librewpf_GetMonitorInfo \
		-DGetWindowRect=librewpf_GetWindowRect -DGetClientRect=librewpf_GetClientRect \
		-o "$scratch/librewpf-win32compat.o" "$NUGET/librewpf.sdk/$LIBREWPF_VERSION/targets/ProGPU.Wpf.Sdk.Win32Compat.c"
	cc -shared -fPIC -O2 -fvisibility=hidden -o "$scratch/win32compat.so" \
		"$scratch/librewpf-win32compat.o" "$ROOT/run/shims/win32extra.c"
	# One file, every name a link to it: the dynamic loader then maps it once whichever name is opened, so
	# the functions the startup hook passes to it (NativeBridges.cs) reach every caller.
	cp -f "$scratch/win32compat.so" "$FRAMEWORK/win32compat.so"
	for module in kernel32 user32 gdi32 dwmapi uxtheme shell32 gdiplus comdlg32 bluetoothapis; do
		ln -sfn win32compat.so "$FRAMEWORK/$module.dll.so"
		ln -sfn win32compat.so "$FRAMEWORK/lib$module.dll.so"
	done
fi
rm -rf "$scratch"

step "Building the startup hook and the launcher of dnvlf run"
RUN_BUILD=$BUILD_DIR/run
"$STOCK/dotnet" build "$ROOT/run/Dnvlf.Run.Hook/Dnvlf.Run.Hook.csproj" -c Release -p:LibreWpfDir="$FRAMEWORK" \
	--artifacts-path "$RUN_BUILD" -v minimal -clp:NoSummary
# The hook resolves MonoMod and Mono.Cecil from its own folder (see HookAssemblies.cs).
cp -f "$RUN_BUILD/bin/Dnvlf.Run.Hook/release/"*.dll "$FRAMEWORK/"
"$STOCK/dotnet" build "$ROOT/run/Dnvlf.Run/Dnvlf.Run.csproj" -c Release --artifacts-path "$RUN_BUILD" -v minimal -clp:NoSummary
mkdir -p "$SDK/dnvlf/run"
cp -f "$RUN_BUILD/bin/Dnvlf.Run/release/"* "$SDK/dnvlf/run/"

step "Building the compatibility shims"
SHIMS=$FRAMEWORK/shims
mkdir -p "$SHIMS"
if command -v cc >/dev/null; then
	cc -shared -fPIC -O2 -o "$SHIMS/libhaspabsent.so" "$ROOT/run/shims/haspabsent.c"
else
	echo "No C compiler found: libhaspabsent.so is not built." >&2
fi
"$STOCK/dotnet" build "$ROOT/run/shims/webext/WebExt.csproj" -c Release --artifacts-path "$BUILD_DIR/shims" -v minimal -clp:NoSummary
cp -f "$BUILD_DIR/shims/bin/WebExt/release/System.Web.Extensions.dll" "$SHIMS/"

step "Installing the fonts and the font configuration"
# Selawik (SIL Open Font License 1.1) has the metrics of Segoe UI, the default font of WPF. Without it
# the font configuration falls back to DejaVu Sans.
FONTS=$SDK/dnvlf/fonts
mkdir -p "$FONTS" "$SDK/dnvlf/fontconfig"
scratch=$(mktemp -d)
if curl -fsSL "$SELAWIK_URL" -o "$scratch/selawik.zip" \
	&& echo "$SELAWIK_SHA256  $scratch/selawik.zip" | sha256sum -c --quiet - \
	&& curl -fsSL "$SELAWIK_LICENSE_URL" -o "$FONTS/Selawik-LICENSE.txt"; then
	python3 - "$scratch/selawik.zip" "$FONTS" <<'EOF'
import sys, zipfile
archive = zipfile.ZipFile(sys.argv[1])
for name in archive.namelist():
	if name.endswith(".ttf"):
		archive.extract(name, sys.argv[2])
EOF
else
	echo "Selawik could not be downloaded: Segoe UI falls back to DejaVu Sans." >&2
fi
rm -rf "$scratch"
sed "s#@DNVLF_FONTS_DIR@#$FONTS#" "$ROOT/share/fontconfig/dnvlf-fonts.conf" > "$SDK/dnvlf/fontconfig/dnvlf-fonts.conf"

step "Installing msbvlf and dnvlf in $BIN"
mkdir -p "$BIN"
cat > "$BIN/dnvlf" <<EOF
#!/bin/sh
# .NET Vendor Lock-In Free: runs the VLF SDK in $PREFIX.
$(declare -f has_icu)
if ! has_icu; then
	echo "$NO_ICU_MESSAGE" >&2
	exit 1
fi
export DNVLF_PREFIX="$PREFIX"
case "\$1" in
	run|desktop-entry|audit) exec "$PREFIX/dotnet" "$SDK/dnvlf/run/Dnvlf.Run.dll" "\$@" ;;
esac
exec "$PREFIX/dotnet" "\$@"
EOF
cat > "$BIN/msbvlf" <<EOF
#!/bin/sh
exec "$BIN/dnvlf" msbuild "\$@"
EOF
chmod +x "$BIN/dnvlf" "$BIN/msbvlf"

step "Done"
"$BIN/msbvlf" -version
case ":$PATH:" in
	*":$BIN:"*) ;;
	*) echo "Add $BIN to PATH to run msbvlf and dnvlf by name." ;;
esac
