# .NET Vendor Lock Free (dnvlf): design

## Purpose

A WPF application written for Windows should build and run on Linux without anyone touching its source. Microsoft's toolchain doesn't allow that. Old-format (.NET Framework) WPF projects don't compile on Linux, and no WPF application runs there.

dnvlf is a set of forks of the .NET toolchain that remove those Windows-only assumptions. It has three goals:

1. **Build:** a Windows `.sln` or `.csproj` builds on Linux and produces the same output MSBuild produces on Windows.
2. **Run:** that output runs natively on Linux, without Wine or another Windows compatibility layer.
3. **Cross-compile:** either operating system can build for the other.

### The one rule

**The project being built is never changed.** Every fix goes into the toolchain or the runtime, never into the application's project files, source or resources. A Windows project that needs editing before it builds on Linux counts as a dnvlf bug.

## Naming

Every project that dnvlf alters carries the `vlf` suffix ("Vendor Lock Free") in its title and in its command.

| Upstream | dnvlf title | Command | Fork |
|---|---|---|---|
| .NET (the whole toolchain) | .NET Vendor Lock Free | `dnvlf` | this repository |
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
   (launcher, WPF VLF runtime,
    System.Drawing VLF, Win32 shims)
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
	- Both set `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1` when the machine has no ICU library.
- The stock SDK on the machine stays untouched; the VLF SDK is installed beside it.

### B4. Same output as Windows

- *Why:* "it builds" is not enough. The output has to be what Windows produces.
- *What:*
	- Embedded resource names keep the case written in the project, not the disk's.
	- Two files whose names differ only in case produce a warning, because Windows couldn't hold both.
	- A comparison tool builds one commit with MSBuild on Windows and with `msbvlf` on Linux (deterministic builds both times), then compares IL, resource names and contents, BAML, and references.
- Every difference counts as a bug. The comparison is the regression test for every other B module.

### B5. Every .NET Framework version (.NET SDK VLF)

Reference assemblies and facades for net20 through net481, all in the Developer Pack layout.

### B6. Build events and `Exec` (MSBuild VLF)

- *Why:* pre-build and post-build events, and `<Exec>` commands, are written for `cmd.exe`: `copy`, `xcopy`, `if exist`, `%VAR%`, backslash paths.
- *What:* on Linux, Windows commands run through a small `cmd` interpreter that covers:
	- the common built-in commands
	- variable expansion
	- path translation
	- `errorlevel`
	
	Unix commands still run through `/bin/sh`.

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

The application stays exactly as built for Windows: a .NET Framework executable. On Linux it runs on the .NET runtime, with a Linux build of WPF (WPF VLF) whose Windows-only parts are replaced.

Three things make this feasible:

- **.NET runs most .NET Framework code unchanged.** The gaps are known and limited.
- **WPF's managed half doesn't draw anything itself.** PresentationCore and PresentationFramework send a command stream (the "DUCE" channel) to a native composition engine (`WpfGfx`). Replacing the engine behind that channel leaves most of WPF's managed code untouched.
- **Native calls can be redirected without touching the app.** A .NET startup hook can register a resolver that sends calls meant for `user32.dll` or a vendor's Windows DLL to a Linux library.

Avalonia XPF is a commercial product that takes the same approach ([XPF documentation](https://docs.avaloniaui.net/xpf), [known differences](https://docs.avaloniaui.net/xpf/migration/known-differences)). It shows the approach works for real applications, including ones using DevExpress ([third-party compatibility](https://docs.avaloniaui.net/xpf/third-party/compatibility)).

### R1. Launcher: .NET Framework applications on .NET (dnvlf)

- *What:* `dnvlf run App.exe`, or a launcher script generated next to the executable. It:
	- creates the runtime configuration
	- applies `app.config` binding redirects through assembly load contexts
	- unifies .NET Framework facades
	- installs the startup hook used by R7 and R8
- *.NET Framework features missing from .NET:* BinaryFormatter, `AppDomain.CreateDomain`, Remoting, `System.Web` types, Code Access Security. Each gets a compatibility shim or a clear error message.
- *First proof:* a test runner with no user interface, such as MyPod's unit tests, runs on Linux with the same results as on Windows.

### R2. System.Drawing (System.Drawing VLF)

- *Why:* resx images are `System.Drawing.Bitmap` objects, and many control libraries draw with System.Drawing. On .NET, `System.Drawing.Common` only works on Windows.
- *What:* a Linux implementation of System.Drawing, either on `libgdiplus` or on Skia.

### R3. Windows, message loop and input (WPF VLF)

- *Why:* WPF's `Dispatcher` and its windows are built on the Win32 message loop.
- *What:* a platform layer under them, backed by SDL3 (X11 and Wayland). It covers window creation, the message pump, mouse and keyboard, focus, DPI and cursors.

### R4. Rendering (WPF VLF)

- *What:* a new composition engine on Skia (GPU, with a software fallback) that implements the DUCE command channel in place of `WpfGfx` (Direct3D 9).
- Built in this order:
	1. fills and geometry
	2. text
	3. images
	4. transforms, clips and opacity
	5. effects and animation

### R5. Text (WPF VLF)

- *What:* a managed replacement for `DirectWriteForwarder`, which is C++/CLI built on DirectWrite.
	- HarfBuzz for shaping
	- FreeType for glyphs
	- fontconfig for finding fonts
	- substitution rules for Windows fonts such as Segoe UI

### R6. Images (WPF VLF)

- *What:* WPF's image decoders and encoders run on Skia instead of Windows Imaging Component.

### R7. Win32 API shims (dnvlf)

- *Why:* third-party controls call Windows APIs directly (`user32`, `gdi32`, `kernel32`, `uxtheme`, `dwmapi`).
- *What:* a shim library implements those calls on top of R3. The startup hook sends the calls to it.
- *Scope:* the shims cover what the test applications actually call, found by logging every native call that fails to resolve.

### R8. Application native libraries (dnvlf)

- *What:* a per-application map from Windows DLL to Linux library, read by the startup hook. It is configuration, not code.
- *Examples from MyPod:*
	- the Sentinel HASP runtime, which its vendor ships for Linux
	- Bluetooth through Windows sockets, which needs a shim onto BlueZ

### R9. Further platform features (WPF VLF)

Clipboard and drag-and-drop, input methods, accessibility (UI Automation to AT-SPI), printing (XPS to CUPS), Windows Forms hosting, and the web browser control.

---

## Track X: Cross-compiling

- **X1. Linux to Windows:** a `msbvlf` build on Linux produces Windows executables. The B4 comparison proves they match MSBuild's.
- **X2. The same toolchain on Windows:** every dnvlf change takes effect only on .NET MSBuild or on a case-sensitive filesystem. On Windows, `msbvlf` and stock MSBuild produce the same output, and each fork's tests run on both operating systems.
- **X3. Windows to Linux:** `dnvlf publish -r linux-x64` packs the application with the R1 launcher, WPF VLF, System.Drawing VLF, the shims and the native-library map into a Linux bundle. It runs on either host, because packaging needs no native tools.

---

## Milestones

| Milestone | Modules |
|---|---|
| A fresh clone of the MyPod solution builds on Linux with one command | B0, B1, B2 |
| `msbvlf` and `dnvlf` installed as a VLF SDK | B3 |
| Linux and Windows build output identical for MyPod | B4 |
| MyPod's unit tests run on Linux | R1 |
| The first MyPod window draws on Linux | R2–R6 |
| MyPod runs with DevExpress, licensing and Bluetooth on Linux | R7, R8 |
| A Linux bundle of MyPod built on Windows | X3 |

## Testing

- **Unchanged projects only.** Builds use fresh, unmodified clones in a folder with no `Directory.Build.props` or `.targets` above it, because MSBuild silently imports those from parent folders.
- **Windows is the reference.** Build results come from the B4 comparison against a Windows build. Run results are compared against the same application on Windows: test results, and screenshots of its windows.
- **Upstream tests.** Each fork's own tests for the changed areas pass on Linux and on Windows.

## Prior art

- **Microsoft:** `EnableWindowsTargeting` lets SDK-style `net*-windows` projects compile on Linux, but they can't run there, and old-format projects aren't covered ([NETSDK1100](https://learn.microsoft.com/en-us/dotnet/core/tools/sdk-errors/netsdk1100)).
- **NuGet:** `dotnet restore` doesn't read `packages.config` ([dotnet restore](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-restore), [package restore](https://learn.microsoft.com/en-us/nuget/consume-packages/package-restore)).
- **Wine:** wine-mono ships a partial WPF ([WineHQ bug 24501](https://www.winehq.org/pipermail/wine-bugs/2021-June/557876.html)). That runs Windows binaries through a Windows compatibility layer ([porting guide](https://ccifra.github.io/PortingWPFAppsToLinux/Overview.html)), which dnvlf avoids.
- **Avalonia XPF:** a closed-source, commercial WPF that runs on Linux; see Track R.

## License

dnvlf and its forks are released under the GNU General Public License, version 3 (see `LICENSE`). The forks are built on Microsoft's and the .NET Foundation's MIT- and Apache-licensed repositories, so each fork keeps its upstream license: MIT as `LICENSE-MIT.TXT`, Apache 2.0 as `LICENSE-APACHE.txt` for NuGet.
