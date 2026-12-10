# .NET Vendor Lock-In Free (dnvlf): design

## Purpose

A WPF application written for Windows should build and run on Linux without anyone touching its source. Microsoft's toolchain doesn't allow that. Old-format (.NET Framework) WPF projects don't compile on Linux, and no WPF application runs there.

dnvlf is a set of forks of the .NET toolchain that remove those Windows-only assumptions. It has three goals:

1. **Build:** a Windows `.sln` or `.csproj` builds on Linux and produces the same output MSBuild produces on Windows.
2. **Run:** that output runs natively on Linux, without Wine or another Windows compatibility layer.
3. **Cross-compile:** either operating system can build for the other.

### The one rule

**The project being built is never changed.** Every fix goes into the toolchain or the runtime, never into the application's project files, source or resources. A Windows project that needs editing before it builds on Linux counts as a dnvlf bug.

## Naming

Every project that dnvlf alters carries the `vlf` suffix ("Vendor Lock-In Free") in its title and in its command.

| Upstream | dnvlf title | Command | Fork |
|---|---|---|---|
| .NET (the whole toolchain) | .NET Vendor Lock-In Free | `dnvlf` | this repository |
| MSBuild | MSBuild VLF | `msbvlf` | `bremnerlg/msbuild` |
| WPF | WPF VLF | (none: a library and the XAML compiler) | `bremnerlg/wpf` |
| .NET SDK | .NET SDK VLF | driven by `dnvlf` | `bremnerlg/sdk` |
| NuGet | NuGet VLF | `nugetvlf` | `bremnerlg/NuGet.Client` |
| System.Drawing | System.Drawing VLF | (none: a library) | made when module R2 needs it |

- `msbvlf` takes the same arguments as `msbuild` on Windows, in Unix or GNU syntax (`-p:Configuration=Debug`, `--target:Build`).
- `dnvlf` takes the same arguments as `dotnet` (`dnvlf build`, `dnvlf run`, `dnvlf publish`).
- Code changes inside the forks are marked with a `dnvlf:` comment, so they can be found and rebased onto new upstream releases.

## How the pieces fit together

```
Windows project (unchanged)
        │
        ▼
   msbvlf / dnvlf build ──────────────►  Windows output (.exe/.dll), identical to MSBuild on Windows
   (MSBuild VLF, WPF VLF XAML compiler,
    NuGet VLF, .NET SDK VLF)
        │
        ▼
   dnvlf run / dnvlf publish -r linux-x64 ►  the same output, running natively on Linux
   (launcher, LibreWPF runtime,
    System.Drawing VLF, Win32 stand-ins)
```

The work divides into three tracks. **B (Build)** makes the first arrow work, **R (Run)** the second, and **X (Cross)** lets either operating system do both.

Each track is split into small modules that can be built and tested one at a time. The modules are listed in dependency order. The first ones are those that stand between the EZMetrology test projects (MyPod, EZMetrology, EZAnything) and a clean Linux build.

## Test projects

The design is measured against real, unchanged projects. The first set is EZMetrology's MyPod solution:

- old-format net472 projects with 90+ XAML pages
- resx files holding images
- `packages.config` NuGet packages
- DevExpress controls and a `licenses.licx` file
- native Windows DLLs (Sentinel HASP)
- Bluetooth

A module is done when these projects build or run with it, and the comparison against Windows (module B4) shows no difference.

---

## Track B: Build

### B0. Foundations

These modules make old-format WPF projects compile on Linux at all. Each one fixes a place where MSBuild or the XAML compiler takes Windows for granted.

**Case-insensitive paths (MSBuild VLF).**
- *Why:* Windows ignores case in file names and Linux doesn't. Projects written on Windows are full of paths whose case doesn't match the disk, for example `<Compile Include="Log\StopWatchProxy.cs" />` for the file `StopwatchProxy.cs`.
- *What:* `FileUtilities.FixFilePathCase` resolves such paths one folder at a time, the way Windows would. When a path exists as written, it costs a single existence check.
- *Where it applies:*
	- item includes that name files (Compile, Content, Page, Resource, EmbeddedResource, …)
	- file references inside `.resx` files
	- reference HintPaths
	- `Exists()` conditions
	- `<Import>` paths
- `DNVLF_CASE_SENSITIVE_PATHS=1` turns it off.

**XAML compile targets (MSBuild VLF).**
- *Why:* old-format projects get their XAML build steps from `Microsoft.WinFx.targets`. That file only forwards to a copy inside the installed .NET Framework, which doesn't exist on Linux.
- *What:* when that copy is missing, the WPF targets that ship with every .NET SDK are imported instead.

**Resx with images (MSBuild VLF).**
- *Why:* MSBuild on .NET can store images in a `.resx` only as raw bytes ("preserialized"). It refuses unless the project opts in and references `System.Resources.Extensions`.
- *What:* for .NET Framework projects, the opt-in is the default, and the reference is added automatically from a copy shipped in the SDK.

**.NET Framework reference assemblies (MSBuild VLF, .NET SDK VLF).**
- *Why:* on Windows these come from the installed Developer Pack.
- *What:* the SDK ships the same folder layout under `dnvlf/ReferenceAssemblies`, so no project needs a property or package to find them.

**Facade folders (MSBuild VLF).**
- *Why:* when MSBuild can't find the framework's `Facades/` folder, it ends up referencing every DLL in the project folder, native Windows DLLs included.
- *What:* MSBuild finds the folder whether or not the framework path ends with a slash, and adds nothing when there is no such folder.

**Native DLLs are skipped by the XAML compiler (WPF VLF).**
- A DLL without .NET metadata can't contain XAML types, so the compiler skips it instead of failing with MC1000.

**Framework fallback for the XAML compiler (WPF VLF).**
- *Why:* the XAML compiler resolves types only from the project's references. Third-party libraries depend on framework assemblies the project doesn't reference itself (`System.Web`, `netstandard`, …). Windows finds those in the installed framework.
- *What:* the compiler also searches the framework's reference folder. The project's own references always come first.

### B1. NuGet `packages.config` restore (NuGet VLF)

- *Why:* many Windows projects list their packages in `packages.config`, which Visual Studio restores on Windows. `dotnet restore` ignores the file, so a fresh Linux clone has no packages and nothing builds.
- *What:*
	- `msbvlf -restore` restores `packages.config` projects, as `msbuild -restore -p:RestorePackagesConfig=true` does on Windows.
	- `dnvlf build` restores them before building, as Visual Studio does.
	- Upstream NuGet compiles its packages.config restore (`NuGet.PackageManagement`) only into the .NET Framework build of its MSBuild tasks. NuGet VLF compiles the same code into the .NET build and turns `RestorePackagesConfig` on by default when MSBuild runs on .NET.
	- Packages go to the `packages` folder next to the solution, as on Windows.
- *Done when:* a fresh clone with no `packages/` folders builds with one command.

### B2. License compiler for `licenses.licx` (MSBuild VLF)

- *Why:* `licenses.licx` lists components whose license keys are compiled into the application, for example DevExpress reports. The `LC` task that does this only runs on .NET Framework MSBuild.
- *What:* an `LC` task for .NET MSBuild:
	- loads the project's references in an isolated load context
	- asks each listed component's license provider for its design-time key
	- writes the `.licenses` resource in the same binary format the Windows tool writes
- A provider that fails produces a warning naming the component.
- *Done when:* the embedded `.licenses` resource matches the one from a Windows build.

### B3. The `msbvlf` and `dnvlf` commands (.NET SDK VLF)

- *What:*
	- An SDK build that contains everything from B0–B2.
	- `msbvlf`: `msbuild` arguments in Unix or GNU syntax; builds `.sln` and `.csproj`.
	- `dnvlf`: `dotnet` arguments.
	- Both stop with an error when the machine has no ICU library. Without ICU, .NET knows no culture, so a culture `.resx` would be embedded in the main assembly instead of a satellite assembly, with no warning.
- The stock SDK on the machine stays untouched; the VLF SDK is installed beside it.

### B4. Same output as Windows

- *Why:* "it builds" is not enough. The output has to be what Windows produces.
- *What:*
	- Embedded resource names keep the case written in the project, not the disk's.
	- Two files whose names differ only in case produce a warning, because Windows couldn't hold both.
	- A dependency that Windows builds with Visual Studio find through Visual Studio's `AssemblyFolders.config` (`Common7\IDE\PublicAssemblies`, `Common7\IDE\ReferenceAssemblies`) and that is not found produces warning `DNVLF0002`, matched on name and version against the assemblies of those folders. `install.sh` writes an `AssemblyFolders.config` that lists one folder outside the prefix, so assemblies copied there are found and copied to the output as on Windows.
	- A comparison tool builds one commit with MSBuild on Windows and with `msbvlf` on Linux (deterministic builds both times), then compares IL, resource names and contents, BAML, and references.
- Every difference counts as a bug. The comparison is the regression test for every other B module.

### B5. Every .NET Framework version (.NET SDK VLF)

Reference assemblies and facades for net20 through net481, all in the Developer Pack layout.

### B6. Build events and `Exec` (MSBuild VLF)

- *Why:* pre-build and post-build events, and `<Exec>` commands, are written for `cmd.exe`: `copy`, `xcopy`, `if exist`, `%VAR%`, backslash paths.
- *What:* off Windows, `Exec` translates a command in `cmd` syntax into a `/bin/sh` script before running it (`DnvlfCmdScript` in the msbuild fork):
	- A command is `cmd` syntax when a line uses something only `cmd` has: a leading `@` or `::`, a `cmd`-only command (`copy`, `xcopy`, `del`, `md`, `rd`, `move`, `ren`, `rem`, `call`, `goto`, …), `if exist`/`if not`/`if "a"=="b"`, `set NAME=value`, `exit /b`, `cd /d`, `for %%x`, `echo off` or `echo.`, or `mkdir`/`rmdir` with `/s` or a backslash path. Other commands run through `/bin/sh` unchanged.
	- Built-in commands: `copy`, `xcopy` (`/S`, `/E`, `/I`), `del`/`erase` (`/S`), `md`/`mkdir`, `rd`/`rmdir` (`/S`), `move`, `ren`, `type`, `echo`, `set` (`/A`), `cd`/`chdir`, `pushd`, `popd`, `exit`, `goto :eof`, `call`, `where`.
	- `if exist`, `if errorlevel`, `if defined` and comparisons (`==`, `EQU` … `GEQ`, `/I`, `not`); `for`, `for /D` and `for /L`; blocks in parentheses over several lines, with `else`.
	- Variables: `%NAME%` (case-insensitive), `%%x` and its `~` modifiers (`f`, `d`, `p`, `n`, `x`), `%ERRORLEVEL%`, `%CD%`. Backslash paths become `/` paths; wildcards still match files; `nul` is `/dev/null`.
	- A construct with no translation (`goto label`, `for /F`, `call x.bat`, …) stops the script with `error DNVLF0001` naming it, so the build fails with the reason.
	- `DNVLF_CMD_TRANSLATION=0` turns the translation off.

### B7. Tasks that only run on .NET Framework (MSBuild VLF)

MSBuild marks these tasks as .NET-Framework-only. They are handled in order of how often WPF projects use them:

| Task | Used for | dnvlf approach |
|---|---|---|
| `Al` | satellite assemblies | use the existing compiler-based route by default |
| `ResolveComReference` | `<COMReference>` | managed type-library importer, same output as `tlbimp` |
| `GenerateBootstrapper`, `UpdateManifest`, `GenerateTrustInfo`, `SignFile` | ClickOnce publishing | managed manifest generation; signing through `osslsigncode` |
| `RegisterAssembly`, `UnregisterAssembly` | COM registration | no-op with a message (Linux has no COM registry) |
| `ResolveNativeReference`, `WinMDExp`, `AspNetCompiler`, `GetFrameworkSDKPath` | rare in WPF | as projects need them |

### B8. Build tasks shipped for .NET Framework (MSBuild VLF)

- *Why:* NuGet packages can ship their own MSBuild tasks built for .NET Framework (weavers, code generators, licensing). .NET MSBuild may not be able to load them.
- *What:* such tasks run out of process in a task host on the .NET runtime. This is the way MSBuild on Windows runs tasks built for older frameworks.

### B9. Windows SDK tools

Some tasks call Windows SDK programs: `sgen.exe`, `resgen.exe`, `mt.exe`, `signtool.exe`, `tlbimp.exe`. Each one gets a managed equivalent, or a task change that avoids the tool, when a project needs it.

---

## Track R: Run natively on Linux

### Approach

The application stays exactly as built for Windows: a .NET Framework executable. On Linux it runs on the .NET runtime, with [LibreWPF](https://github.com/wieslawsoltes/wpf) (MIT) as the WPF implementation. LibreWPF is a port of WPF whose windowing, input and drawing go through GLFW, and WebGPU on Vulkan. It keeps the original WPF assembly names and public key tokens (`PresentationFramework`, `PresentationCore`, `WindowsBase`, `System.Xaml`, version 11.0.0.0), so an exe that references version 4.0.0.0 binds to it under the .NET binder's rule that a higher version satisfies a reference.

dnvlf does not fork LibreWPF. Its part is what LibreWPF.Sdk does for an app that is built with that SDK, done around an exe that is not:

- the LibreWPF assemblies must be on the runtime's trusted platform assembly list: without a `deps.json` the framework's own 4.0.0.0 `WindowsBase` facade shadows LibreWPF's
- the portable window host must be registered before the first window is shown, which the SDK does with a module initializer in the app's assembly
- the runtimeconfig must ask for Microsoft.NETCore.App 10.0 and carry LibreWPF's properties
- one native library, `libwgpu_native.so`, is loaded by a bare-name `dlopen` that no `deps.json` search path reaches

### R1. Launcher and shared framework (dnvlf)

- *The framework:* `install.sh` builds a throwaway LibreWPF.Sdk app of the version in the `librewpf_version` column of `bands.tsv` and turns its output, without the app itself, into the shared framework `Dnvlf.WindowsDesktop.App` in `<prefix>/shared/Dnvlf.WindowsDesktop.App/<librewpf-version>/`:
	- the managed and native LibreWPF files, and the `*.dll.so` Win32 stand-in libraries (module R7)
	- LibreWinForms, of the version in the `librewinforms_version` column, restored together with LibreWPF so that NuGet picks one `System.Private.Windows.Core` for both, and `System.Management`, whose assembly off Windows throws `PlatformNotSupportedException` as a WMI failure
	- `Dnvlf.WindowsDesktop.App.deps.json`, which lists the managed assemblies as runtime assets and the native libraries as native assets, in the shape of `Microsoft.NETCore.App.deps.json`
	- `Dnvlf.WindowsDesktop.App.runtimeconfig.json`, which references Microsoft.NETCore.App
	- the startup hook
	- a `dlopen` folder that holds a link to `libwgpu_native.so` only
- *`dnvlf run <app.exe> [args...]`:*
	- writes `$XDG_CACHE_HOME/dnvlf/<app>-<hash of the exe's path>/<app>.runtimeconfig.json`, which references both frameworks with roll forward `LatestPatch`; the folder of the exe is never written to
	- sets `DOTNET_STARTUP_HOOKS` to the hook, `LD_LIBRARY_PATH` to the `dlopen` folder (added in front of the user's value, so the framework's bundled `libglfw` stays hidden and the system one is used), and `FONTCONFIG_FILE` to the font configuration
	- maps `DNVLF_WAYLAND=1` to `PROGPU_WPF_LINUX_WINDOWING=wayland` (X11, through XWayland on a Wayland session, is the default; a value the user set for `PROGPU_WPF_LINUX_WINDOWING` is kept)
	- replaces itself (`execve`) with `dotnet exec --runtimeconfig <file> <app.exe> args`, so the exit code and signals are the app's
- *The startup hook* (`run/Dnvlf.Run.Hook`) runs in the app's process before its `Main` and:
	1. registers the portable window host and clipboard service, as LibreWPF.Sdk's module initializer does
	2. applies the `<bindingRedirect>` entries of `<app>.exe.config` when the binder cannot find the requested version
	3. writes every assembly and native library that cannot be found to `$XDG_CACHE_HOME/dnvlf/<app>/missing.log`; this list is the work list for modules R7 and R8
	4. with `DNVLF_EXIT_AFTER_RENDER=<ms>`, writes a `rendered` marker file next to the log when the main window has rendered, and ends the app with exit code 0 after that many milliseconds; tests use it to take their screenshot in between
- *Requirements on the machine:* ICU (LibreWPF fails with `CultureNotFoundException: en-us` in globalization-invariant mode), a Vulkan driver (Mesa's software driver, lavapipe, when there is no GPU), `libglfw3` and fontconfig.
- *Known limits:*
	- `RenderTargetBitmap` needs the native MIL library `wpfgfx_cor3.dll` of Windows, so an app cannot render itself to a bitmap; tests capture the window from the X server instead
	- the version LibreWPF reports (11.0.0.0) is not the 4.0.0.0 the exe was built against
- *Proof:* the unchanged `tests/ClassicWpf` exe draws its window and its text under Xvfb and under KWin (`tests/run/run-classicwpf.sh`).

### R2. System.Drawing (System.Drawing VLF)

- *Why:* resx images are `System.Drawing.Bitmap` objects, and many control libraries draw with System.Drawing. On .NET, `System.Drawing.Common` only works on Windows.
- *What:* a Linux implementation of System.Drawing, either on `libgdiplus` or on Skia.

### R3 to R6. Windows, input, rendering, text and images (LibreWPF)

LibreWPF provides these. dnvlf offers fixes upstream instead of carrying them.

| Module | How LibreWPF does it |
|---|---|
| R3 windows, message loop, input | GLFW windows, X11 or Wayland, chosen by `PROGPU_WPF_LINUX_WINDOWING` |
| R4 rendering | ProGPU on WebGPU (wgpu-native) on Vulkan |
| R5 text | LibreWPF scans the font folders itself instead of asking fontconfig, and falls back to DejaVu Sans, Liberation Sans or Noto Sans when a family is missing |
| R6 images | LibreWPF's own decoders |

Differences from Windows that tests have shown:

- **Window size.** `Width` and `Height` of a `Window` include the window frame on Windows and give the client area under LibreWPF. `tests/ClassicWpf` (`Width="320" Height="200"`) has a 304 x 161 client area on Windows and 320 x 200 under LibreWPF. `tests/run/compare.py` reports this as its own check, `client-size`, and compares the content in the area both pictures cover. This difference is a candidate for an upstream issue.
- **Fonts.** Segoe UI does not exist on Linux, and LibreWPF substitutes a fallback family for it (DejaVu Sans on the test machine); see "KDE Plasma".
- **Screenshots.** `RenderTargetBitmap` does not work (see R1).

### R7. Win32 API stand-ins (dnvlf)

- *Why:* third-party controls call Windows APIs directly (`user32`, `gdi32`, `kernel32`, `uxtheme`, `dwmapi`).
- *What:* LibreWPF.Sdk compiles stand-in libraries for `user32`, `kernel32`, `gdi32`, `gdiplus`, `comdlg32`, `dwmapi`, `shell32` and `uxtheme` from one C source file. `install.sh` builds them the same way (they need `cc`) and puts them into the framework folder as `<name>.dll.so` and `lib<name>.dll.so`, where the .NET runtime finds them for `DllImport("user32.dll")`.
- *Additions:* `run/shims/win32extra.c` holds the functions that LibreWPF's source does not implement and that apps call: what Windows returns on a default desktop where it has a default (`GetDoubleClickTime` 500 ms, `GetDpiForWindow` 96, `RtlMoveMemory`), otherwise the documented failure value, reported once on stderr as `dnvlf: Win32 stand-in <name> returns <value>`. `install.sh` links it into the same library as LibreWPF's source, so a function that LibreWPF also defines fails the link as a duplicate.
- *Names:* the startup hook resolves `DllImport("UxTheme")`, `"User32.dll"` and `"gdi32"` to the stand-in, as Windows matches library names without regard to case and adds `.dll` itself.
- *Scope:* anything beyond those libraries is found by reading `missing.log` of the app.

### R8. Application native libraries (dnvlf)

- *What:* a per-application map from Windows DLL to Linux library, read by the startup hook. It is configuration, not code.
- *Examples from MyPod:*
	- the Sentinel HASP runtime, which its vendor ships for Linux
	- Bluetooth through Windows sockets, which needs a shim onto BlueZ

### R9. Further platform features

Clipboard and drag-and-drop, input methods, accessibility (UI Automation to AT-SPI), printing (XPS to CUPS), Windows Forms hosting, and the web browser control.

### KDE Plasma

- **Windowing.** An app opens as an X11 window by default, through XWayland on a Plasma Wayland session. `DNVLF_WAYLAND=1` makes it a native Wayland window, drawn with client-side decorations. Under a nested KWin 6.3.6, `tests/ClassicWpf` draws in both modes. In X11 mode the window is a client of XWayland with `WM_CLASS` `"ClassicWpf", "ClassicWpf"`; in Wayland mode there is no X11 window and the app gets a client-side title bar.
- **Fonts.** `share/fontconfig/dnvlf-fonts.conf` is installed as `<sdk>/dnvlf/fontconfig/dnvlf-fonts.conf`; `dnvlf run` points `FONTCONFIG_FILE` at it (unless the user set one). It includes `/etc/fonts/fonts.conf`, adds the folder with Selawik and maps:
	- Segoe UI to Selawik, then DejaVu Sans
	- Segoe UI Symbol to DejaVu Sans
	- Tahoma and Verdana to DejaVu Sans, then Liberation Sans
	- Arial to Liberation Sans, then DejaVu Sans
	- Consolas and Courier New to DejaVu Sans Mono
	- Times New Roman to DejaVu Serif
	- `install.sh` downloads Selawik 1.01 (Microsoft's open-source font with the metrics of Segoe UI, SIL Open Font License 1.1) from `github.com/microsoft/Selawik`, checks its SHA-256, and keeps its license file next to the fonts. Without the download, Segoe UI resolves to DejaVu Sans.
	- `fc-match "Segoe UI"` with this configuration answers Selawik. LibreWPF does not ask fontconfig: with the Segoe UI alias pointing at DejaVu Serif, the picture of `tests/ClassicWpf` is byte-identical to the one with the shipped configuration. The configuration therefore decides what `fc-match` and other fontconfig users see, and LibreWPF's own text uses its fallback families.
- **Scale.** LibreWPF has no environment variable or `AppContext` switch for DPI or scale. ProGPU.Wpf reads the window's content scale from GLFW (`glfwGetWindowContentScale` and a content-scale callback), so the scale comes from the windowing system. `dnvlf run` passes no scale setting.
- **Menu entries.** `dnvlf desktop-entry <app.exe>` writes `~/.local/share/applications/dnvlf-<app>.desktop` with `Exec=dnvlf run "<exe>"`, `Path=` the folder of the exe and `StartupWMClass`. GLFW gives a window the title it was created with as its X11 class (`WM_CLASS` of `tests/ClassicWpf` is `"ClassicWpf", "ClassicWpf"`, its title), so the entry uses the name of the exe unless `--wm-class NAME` names the title. If the exe has a Win32 icon resource (`RT_GROUP_ICON`), it is written as `~/.local/share/icons/dnvlf/<app>.ico` and used as `Icon`.

---

## Track X: Cross-compiling

- **X1. Linux to Windows:** a `msbvlf` build on Linux produces Windows executables. The B4 comparison proves they match MSBuild's.
- **X2. The same toolchain on Windows:** every dnvlf change takes effect only on .NET MSBuild or on a case-sensitive filesystem. On Windows, `msbvlf` and stock MSBuild produce the same output, and each fork's tests run on both operating systems.
- **X3. Windows to Linux:** `dnvlf publish -r linux-x64` packs the application with the R1 launcher, LibreWPF, System.Drawing VLF, the Win32 stand-ins and the native-library map into a Linux bundle. It runs on either host, because packaging needs no native tools.

---

## Milestones

| Milestone | Modules |
|---|---|
| A fresh clone of the MyPod solution builds on Linux with one command | B0, B1, B2 |
| `msbvlf` and `dnvlf` installed as a VLF SDK | B3 |
| Linux and Windows build output identical for MyPod | B4 |
| MyPod's unit tests run on Linux | R1 |
| An unchanged WPF exe draws its window on Linux (`tests/ClassicWpf` through `dnvlf run`) | R1, R3–R6 |
| The first MyPod window draws on Linux | R2 and the LibreWPF modules |
| MyPod runs with DevExpress, licensing and Bluetooth on Linux | R7, R8 |
| A Linux bundle of MyPod built on Windows | X3 |

## Testing

- **Unchanged projects only.** Builds use fresh, unmodified clones in a folder with no `Directory.Build.props` or `.targets` above it, because MSBuild silently imports those from parent folders.
- **Windows is the reference.** Build results come from the B4 comparison against a Windows build. Run results are compared against the same application on Windows: test results, and screenshots of its windows.
- **Run tests.** `tests/run/run-classicwpf.sh` builds `tests/ClassicWpf`, runs it with `dnvlf run` under Xvfb, captures its window and compares the picture with a screenshot of the same exe on Windows (`tests/run/compare.py`). Because the frame size and the fonts differ, it compares the position of the ink and the background colour, not the pixels, and reports the size difference as its own check.
- **Upstream tests.** Each fork's own tests for the changed areas pass on Linux and on Windows.

## Prior art

- **Microsoft:** `EnableWindowsTargeting` lets SDK-style `net*-windows` projects compile on Linux, but they can't run there, and old-format projects aren't covered ([NETSDK1100](https://learn.microsoft.com/en-us/dotnet/core/tools/sdk-errors/netsdk1100)).
- **NuGet:** `dotnet restore` doesn't read `packages.config` ([dotnet restore](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-restore), [package restore](https://learn.microsoft.com/en-us/nuget/consume-packages/package-restore)).
- **Wine:** wine-mono ships a partial WPF ([WineHQ bug 24501](https://www.winehq.org/pipermail/wine-bugs/2021-June/557876.html)). That runs Windows binaries through a Windows compatibility layer ([porting guide](https://ccifra.github.io/PortingWPFAppsToLinux/Overview.html)), which dnvlf avoids. WPF apps under Wine also show black or glitched windows ([WineHQ bug 49055](https://www.winehq.org/pipermail/wine-bugs/2020-April/534007.html)); the reported workaround is the registry value `DisableHWAcceleration` under `HKCU\SOFTWARE\Microsoft\Avalon.Graphics`, which Microsoft documents among the [graphics rendering registry settings](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/graphics-multimedia/graphics-rendering-registry-settings).
- **Avalonia XPF:** a closed-source, commercial WPF that runs on Linux ([XPF documentation](https://docs.avaloniaui.net/xpf)). It takes the same approach of running the unchanged exe on a replacement WPF, including apps that use DevExpress ([third-party compatibility](https://docs.avaloniaui.net/xpf/third-party/compatibility)).
- **LibreWPF:** an MIT-licensed WPF port for Linux and other platforms, built on ProGPU, Silk.NET and WebGPU ([source](https://github.com/wieslawsoltes/wpf)). Its SDK, `LibreWPF.Sdk`, is meant for projects that switch their SDK; dnvlf runs an exe that is already built (Track R).

## License

dnvlf and its forks are released under the GNU General Public License, version 3 (see `LICENSE`). The forks are built on Microsoft's and the .NET Foundation's MIT- and Apache-licensed repositories, so each fork keeps its upstream license: MIT as `LICENSE-MIT.TXT`, Apache 2.0 as `LICENSE-APACHE.txt` for NuGet.
