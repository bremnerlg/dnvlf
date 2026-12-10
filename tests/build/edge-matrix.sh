#!/usr/bin/env bash
# The edge matrix: small projects that each exercise one kind of Windows project (old-format WPF for every
# .NET Framework version from 4.0, Visual Basic, WinForms, Win32 icon and manifest, strong-name signing, cmd
# build events, a dependency that Visual Studio supplies on Windows, SDK-style WPF and WinForms from net48 to
# net10.0-windows). Each is built with dnvlf and must build with no error, produce its German satellite
# assembly, and leave what its build events make. The project with the Visual Studio dependency must warn
# DNVLF0002, and no project may warn otherwise.
# Usage: tests/build/edge-matrix.sh <output folder>. Writes <output folder>/results.tsv and exits 1 on any failure.
set -uo pipefail
OUT=$1
HERE=$(cd "$(dirname "$0")" && pwd)
rm -rf "$OUT"; mkdir -p "$OUT"

WPF_GUIDS='{60dc8134-eba5-43b8-bcc9-bb4bc16c2548};{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}'

# write_wpf_sources <dir>: App.xaml, MainWindow.xaml(.cs), Strings.resx, Strings.de.resx
write_wpf_sources() {
	cat > "$1/App.xaml" <<'EOF'
<Application x:Class="Edge.App" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" StartupUri="MainWindow.xaml" />
EOF
	cat > "$1/MainWindow.xaml" <<'EOF'
<Window x:Class="Edge.MainWindow" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Title="Edge"><TextBlock Text="Edge" /></Window>
EOF
	cat > "$1/MainWindow.xaml.cs" <<'EOF'
namespace Edge
{
    public partial class MainWindow : System.Windows.Window
    {
        public MainWindow()
        {
            InitializeComponent();
        }
    }
}
EOF
	write_resx "$1/Strings.resx" Hello
	write_resx "$1/Strings.de.resx" Hallo
}

# write_resx <file> <value>: a resx with one string named Greeting
write_resx() {
	cat > "$1" <<EOF
<?xml version="1.0" encoding="utf-8"?>
<root>
  <resheader name="resmimetype"><value>text/microsoft-resx</value></resheader>
  <resheader name="version"><value>2.0</value></resheader>
  <resheader name="reader"><value>System.Resources.ResXResourceReader, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value></resheader>
  <resheader name="writer"><value>System.Resources.ResXResourceWriter, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value></resheader>
  <data name="Greeting" xml:space="preserve"><value>$2</value></data>
</root>
EOF
}

# old_wpf <name> <TargetFrameworkVersion> <extra properties> <extra items> <extra after import>
old_wpf() {
	local dir=$OUT/$1 xaml_ref='<Reference Include="System.Xaml" />'
	mkdir -p "$dir"; write_wpf_sources "$dir"
	cat > "$dir/Edge.csproj" <<EOF
<?xml version="1.0" encoding="utf-8"?>
<Project ToolsVersion="15.0" DefaultTargets="Build" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
  <Import Project="\$(MSBuildExtensionsPath)\\\$(MSBuildToolsVersion)\\Microsoft.Common.props" Condition="Exists('\$(MSBuildExtensionsPath)\\\$(MSBuildToolsVersion)\\Microsoft.Common.props')" />
  <PropertyGroup>
    <Configuration Condition=" '\$(Configuration)' == '' ">Debug</Configuration>
    <Platform Condition=" '\$(Platform)' == '' ">AnyCPU</Platform>
    <OutputType>WinExe</OutputType>
    <RootNamespace>Edge</RootNamespace>
    <AssemblyName>Edge</AssemblyName>
    <TargetFrameworkVersion>$2</TargetFrameworkVersion>
    <ProjectTypeGuids>$WPF_GUIDS</ProjectTypeGuids>
    <OutputPath>bin\\Debug\\</OutputPath>
    <DebugType>full</DebugType>
    $3
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="System" />
    $xaml_ref
    <Reference Include="WindowsBase" />
    <Reference Include="PresentationCore" />
    <Reference Include="PresentationFramework" />
  </ItemGroup>
  <ItemGroup>
    <ApplicationDefinition Include="App.xaml" />
    <Page Include="MainWindow.xaml" />
    <Compile Include="MainWindow.xaml.cs"><DependentUpon>MainWindow.xaml</DependentUpon></Compile>
    <EmbeddedResource Include="Strings.resx" />
    <EmbeddedResource Include="Strings.de.resx" />
    $4
  </ItemGroup>
  <Import Project="\$(MSBuildToolsPath)\\Microsoft.CSharp.targets" />
  $5
</Project>
EOF
}

# sdk_project <name> <TargetFramework> <UseWPF|UseWindowsForms> <extra properties>
sdk_project() {
	local dir=$OUT/$1
	mkdir -p "$dir"
	if [ "$3" = UseWPF ]; then
		write_wpf_sources "$dir"
	else
		cat > "$dir/Program.cs" <<'EOF'
namespace Edge
{
    internal static class Program
    {
        [System.STAThread]
        private static void Main()
        {
            System.Windows.Forms.Application.Run(new System.Windows.Forms.Form());
        }
    }
}
EOF
		write_resx "$dir/Strings.resx" Hello; write_resx "$dir/Strings.de.resx" Hallo
	fi
	cat > "$dir/Edge.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>$2</TargetFramework>
    <$3>true</$3>
    $4
  </PropertyGroup>
</Project>
EOF
}

for v in v4.0 v4.5 v4.6.1 v4.7.2 v4.8 v4.8.1; do
	old_wpf "old-wpf-$v" "$v" "" "" ""
done

# Win32 icon and manifest
old_wpf old-wpf-icon-manifest v4.7.2 '<ApplicationIcon>app.ico</ApplicationIcon><ApplicationManifest>app.manifest</ApplicationManifest>' '<None Include="app.manifest" />' ""
python3 - "$OUT/old-wpf-icon-manifest/app.ico" <<'EOF'
import struct, sys
size = 16
pixels = b"\x00\x80\xff\xff" * size * size
mask = b"\x00" * (4 * size)
bmp = struct.pack("<IiiHHIIiiII", 40, size, size * 2, 1, 32, 0, len(pixels) + len(mask), 0, 0, 0, 0) + pixels + mask
open(sys.argv[1], "wb").write(struct.pack("<HHH", 0, 1, 1) + struct.pack("<BBBBHHII", size, size, 0, 0, 1, 32, len(bmp), 22) + bmp)
EOF
cat > "$OUT/old-wpf-icon-manifest/app.manifest" <<'EOF'
<?xml version="1.0" encoding="utf-8"?>
<assembly manifestVersion="1.0" xmlns="urn:schemas-microsoft-com:asm.v1">
  <assemblyIdentity version="1.0.0.0" name="Edge.app" />
  <trustInfo xmlns="urn:schemas-microsoft-com:asm.v2"><security><requestedPrivileges xmlns="urn:schemas-microsoft-com:asm.v3">
    <requestedExecutionLevel level="asInvoker" uiAccess="false" /></requestedPrivileges></security></trustInfo>
</assembly>
EOF

# cmd.exe build events
# Visual Studio writes build events after the targets import, where $(ProjectDir) and $(TargetDir) are defined.
old_wpf old-wpf-build-events v4.7.2 "" "" '<PropertyGroup>
    <PreBuildEvent>if not exist "$(ProjectDir)generated" mkdir "$(ProjectDir)generated"
echo // generated &gt; "$(ProjectDir)generated\stamp.txt"</PreBuildEvent>
    <PostBuildEvent>@echo off
copy /Y "$(TargetPath)" "$(TargetDir)Copy.exe"
xcopy "$(ProjectDir)generated\*.*" "$(TargetDir)deploy\" /E /I /Y
for %%f in ("$(TargetDir)*.exe") do echo %%~nxf found &gt;&gt; "$(TargetDir)list.txt"
if "$(Configuration)"=="Debug" (
  echo debug build &gt; "$(TargetDir)config.txt"
) else (
  echo release build &gt; "$(TargetDir)config.txt"
)
if exist "$(TargetDir)Edge.pdb" del /Q "$(TargetDir)*.tmp"</PostBuildEvent>
  </PropertyGroup>'

# Old-format WinForms
mkdir -p "$OUT/old-winforms"
cat > "$OUT/old-winforms/Program.cs" <<'EOF'
namespace Edge
{
    internal static class Program
    {
        [System.STAThread]
        private static void Main()
        {
            System.Windows.Forms.Application.Run(new System.Windows.Forms.Form());
        }
    }
}
EOF
write_resx "$OUT/old-winforms/Strings.resx" Hello; write_resx "$OUT/old-winforms/Strings.de.resx" Hallo
cat > "$OUT/old-winforms/Edge.csproj" <<'EOF'
<?xml version="1.0" encoding="utf-8"?>
<Project ToolsVersion="15.0" DefaultTargets="Build" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
  <Import Project="$(MSBuildExtensionsPath)\$(MSBuildToolsVersion)\Microsoft.Common.props" Condition="Exists('$(MSBuildExtensionsPath)\$(MSBuildToolsVersion)\Microsoft.Common.props')" />
  <PropertyGroup>
    <Configuration Condition=" '$(Configuration)' == '' ">Debug</Configuration>
    <OutputType>WinExe</OutputType>
    <RootNamespace>Edge</RootNamespace>
    <AssemblyName>Edge</AssemblyName>
    <TargetFrameworkVersion>v4.7.2</TargetFrameworkVersion>
    <OutputPath>bin\Debug\</OutputPath>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="System" />
    <Reference Include="System.Drawing" />
    <Reference Include="System.Windows.Forms" />
    <Compile Include="Program.cs" />
    <EmbeddedResource Include="Strings.resx" />
    <EmbeddedResource Include="Strings.de.resx" />
  </ItemGroup>
  <Import Project="$(MSBuildToolsPath)\Microsoft.CSharp.targets" />
</Project>
EOF

# Old-format VB WPF: the satellite route must not depend on the C# targets
mkdir -p "$OUT/old-vb-wpf"
cat > "$OUT/old-vb-wpf/Application.xaml" <<'EOF'
<Application x:Class="Application" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" StartupUri="MainWindow.xaml" />
EOF
cat > "$OUT/old-vb-wpf/MainWindow.xaml" <<'EOF'
<Window x:Class="MainWindow" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Title="Edge"><TextBlock Text="Edge" /></Window>
EOF
printf 'Class MainWindow\nEnd Class\n' > "$OUT/old-vb-wpf/MainWindow.xaml.vb"
write_resx "$OUT/old-vb-wpf/Strings.resx" Hello; write_resx "$OUT/old-vb-wpf/Strings.de.resx" Hallo
cat > "$OUT/old-vb-wpf/Edge.vbproj" <<EOF
<?xml version="1.0" encoding="utf-8"?>
<Project ToolsVersion="15.0" DefaultTargets="Build" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
  <Import Project="\$(MSBuildExtensionsPath)\\\$(MSBuildToolsVersion)\\Microsoft.Common.props" Condition="Exists('\$(MSBuildExtensionsPath)\\\$(MSBuildToolsVersion)\\Microsoft.Common.props')" />
  <PropertyGroup>
    <Configuration Condition=" '\$(Configuration)' == '' ">Debug</Configuration>
    <OutputType>WinExe</OutputType>
    <RootNamespace>Edge</RootNamespace>
    <AssemblyName>Edge</AssemblyName>
    <TargetFrameworkVersion>v4.7.2</TargetFrameworkVersion>
    <ProjectTypeGuids>{60dc8134-eba5-43b8-bcc9-bb4bc16c2548};{F184B08F-C81C-45F6-A57F-5ABD9991F28F}</ProjectTypeGuids>
    <MyType>Custom</MyType>
    <OutputPath>bin\\Debug\\</OutputPath>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="System" />
    <Reference Include="System.Xaml" />
    <Reference Include="WindowsBase" />
    <Reference Include="PresentationCore" />
    <Reference Include="PresentationFramework" />
    <Import Include="System.Windows" />
  </ItemGroup>
  <ItemGroup>
    <ApplicationDefinition Include="Application.xaml" />
    <Page Include="MainWindow.xaml" />
    <Compile Include="MainWindow.xaml.vb"><DependentUpon>MainWindow.xaml</DependentUpon></Compile>
    <EmbeddedResource Include="Strings.resx" />
    <EmbeddedResource Include="Strings.de.resx" />
  </ItemGroup>
  <Import Project="\$(MSBuildToolsPath)\\Microsoft.VisualBasic.targets" />
</Project>
EOF

# Pre-2017 project files: ToolsVersion 4.0 and imports through $(MSBuildBinPath)
old_wpf old-wpf-toolsversion4 v4.0 "" "" ""
sed -i 's/ToolsVersion="15.0"/ToolsVersion="4.0"/; s/\$(MSBuildToolsPath)\\Microsoft.CSharp.targets/$(MSBuildBinPath)\\Microsoft.CSharp.targets/' "$OUT/old-wpf-toolsversion4/Edge.csproj"

# Strong-name signing with an .snk key
old_wpf old-wpf-snk v4.7.2 '<SignAssembly>true</SignAssembly><AssemblyOriginatorKeyFile>key.snk</AssemblyOriginatorKeyFile>' '<None Include="key.snk" />' ""
cp "$HERE/edge-key.snk" "$OUT/old-wpf-snk/key.snk"

# A library that depends on Microsoft.mshtml 7.0.3300.0, which Windows builds with Visual Studio resolve from
# Visual Studio's PublicAssemblies folder. The stubs are built in a hidden folder that the build loop skips.
libs=$OUT/.libs
mkdir -p "$libs/mshtml" "$libs/HtmlUser"
cat > "$libs/mshtml/Microsoft.mshtml.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net472</TargetFramework>
    <AssemblyVersion>7.0.3300.0</AssemblyVersion>
  </PropertyGroup>
</Project>
EOF
echo 'namespace mshtml { public class HTMLDocument { } }' > "$libs/mshtml/HTMLDocument.cs"
cat > "$libs/HtmlUser/HtmlUser.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net472</TargetFramework>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../mshtml/Microsoft.mshtml.csproj" />
  </ItemGroup>
</Project>
EOF
echo 'namespace HtmlUser { public static class Html { public static object Document() => new mshtml.HTMLDocument(); } }' > "$libs/HtmlUser/Html.cs"
"$HOME/.local/bin/dnvlf" build "$libs/HtmlUser/HtmlUser.csproj" -v:q -nologo > "$libs/build.log" 2>&1 \
	|| { echo "the stub libraries of old-wpf-vs-dependency did not build; see $libs/build.log" >&2; exit 1; }
old_wpf old-wpf-vs-dependency v4.7.2 "" '<Reference Include="HtmlUser"><HintPath>lib\HtmlUser.dll</HintPath></Reference>' ""
mkdir -p "$OUT/old-wpf-vs-dependency/lib"
cp "$libs/HtmlUser/bin/Debug/net472/HtmlUser.dll" "$OUT/old-wpf-vs-dependency/lib/"

sdk_project sdk-wpf-net48 net48 UseWPF ""
sdk_project sdk-wpf-net6 net6.0-windows UseWPF ""
sdk_project sdk-wpf-net8 net8.0-windows UseWPF ""
sdk_project sdk-wpf-net10 net10.0-windows UseWPF ""
sdk_project sdk-winforms-net10 net10.0-windows UseWindowsForms ""

# satellite_of <project folder>: path of the German satellite assembly the project must produce
satellite_of() {
	local output
	output=$(dirname "$(find "$1/bin/Debug" -name 'Edge.exe' -o -name 'Edge.dll' | head -n 1)")
	echo "$output/de/Edge.resources.dll"
}

failures=0
printf 'project\texit\terrors\twarnings\tcodes\tcheck\n' > "$OUT/results.tsv"
for dir in "$OUT"/*/; do
	name=$(basename "$dir")
	project=$(ls "$dir"/Edge.*proj)
	(cd "$dir" && "$HOME/.local/bin/dnvlf" build "$project" -v:m -nologo -clp:NoSummary > build.log 2>&1)
	rc=$?
	errors=$(grep -c ': error ' "$dir/build.log")
	warnings=$(grep -c ': warning ' "$dir/build.log")
	codes=$(grep -oE ': (error|warning) [A-Z]+[0-9]+' "$dir/build.log" | sed 's/^: //' | sort | uniq -c | awk '{printf "%s %s x%s; ", $2, $3, $1}')
	check=ok
	expected_warning='warning NETSDK1138'
	[ "$name" = old-wpf-vs-dependency ] && expected_warning='warning DNVLF0002: .*"Microsoft.mshtml, Version=7.0.3300.0'
	unexpected_warnings=$(grep ': warning ' "$dir/build.log" | grep -vc "$expected_warning")
	if [ "$rc" -ne 0 ] || [ "$errors" -ne 0 ] || [ "$unexpected_warnings" -ne 0 ]; then
		check="build failed"
	elif [ "$name" = old-wpf-vs-dependency ] && ! grep -q "$expected_warning" "$dir/build.log"; then
		check="no DNVLF0002 warning"
	elif [ ! -f "$(satellite_of "$dir")" ]; then
		check="no satellite assembly"
	elif [ "$name" = old-wpf-build-events ]; then
		events=$dir/bin/Debug
		{ [ -f "$dir/generated/stamp.txt" ] && [ -f "$events/Copy.exe" ] && [ -f "$events/deploy/stamp.txt" ] \
			&& grep -q '^Edge.exe found' "$events/list.txt" && grep -q 'debug build' "$events/config.txt"; } \
			|| check="build events did not run"
	fi
	[ "$check" = ok ] || failures=$((failures + 1))
	printf '%s\t%s\t%s\t%s\t%s\t%s\n' "$name" "$rc" "$errors" "$warnings" "$codes" "$check" >> "$OUT/results.tsv"
done
cat "$OUT/results.tsv"
if [ "$failures" -ne 0 ]; then
	echo "$failures project(s) of the edge matrix failed; see build.log in each folder under $OUT" >&2
	exit 1
fi
