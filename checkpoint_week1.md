# Checkpoint: Week 1, MyPod on Debian and Arch

This checkpoint pauses the Week 1 work of [`Docs/Plan/Week1.md`](Docs/Plan/Week1.md) during step 1, with the WSL build tooling done. It holds
the whole plan being carried out, what is done with its evidence, the findings, the task list with each
task's status, and the next steps in order.

The work continues in two places:

- **Windows 11 with WSL Debian: the build tooling.** On one machine, `msbuild` (Visual Studio) and
  `msbvlf` (WSL) can build the same fixtures, so Windows can act as the referee (CONTRIBUTING principle 6).
- **The native Arch machine: the `dnvlf run` tests,** once the build side works.

## Resume here

MyPod opens its main window on native Arch from a clean `install.sh` (see
[Results on native Arch](#results-on-native-arch-omarchy-icu-78-hyper-v-guest-software-vulkan)), and the crashes and
Windows-only device and shell calls met when interacting with it are fixed (F16). The R phase continues from the
[Next steps](#next-steps).

1. Pull dnvlf `mid-work/week1-arch`, then `DOTNET_SYSTEM_NET_DISABLEIPV6=1 ./install.sh` on Arch (the variable for F5).
2. On a machine without a GPU on the PCI bus, run `./install-deps.sh` once more: it installs lavapipe (F13).
3. Build the snapshot (F3) with the Troubleshoot icon repair (F14), then `dnvlf run MyPod.exe`.

## The plan being carried out

The objective, from `Week1.md`: MyPod builds and runs on Debian and Arch with no change to its sources,
with a development loop that is usable every day.

- **Part A: system packages.** Add `install-deps.sh` for the packages of `install.sh` and `dnvlf run`,
  supporting Arch (pacman) and Debian (apt). CI and the README use it. Done.
- **Part B: Week 1 step 1, reproduce the state off WSL on native Arch.**
  1. Run `install.sh` end to end from a clean machine, fixing it until it completes.
  2. Build the MyPod fixtures with `dnvlf`, and record errors, warnings and time against the WSL baseline
     (0 errors, 93 warnings, 66 s, 5 outputs, MSB3245 for FluentFTP, 46 MSB3277).
  3. Run `dnvlf run MyPod.exe`. The gate is the WSL stop: `FileNotFoundException` for
     `System.Windows.Forms, Version=4.0.0.0` at `Application.AddMessageFilter`.
  4. Run ClassicWpf with `dnvlf run` as a sanity check.
  5. Record the evidence in the "What is proven" table of `Week1.md`.
- **Part C: Week 1 step 2, LibreWinForms in the run framework.**
  - Add `LibreWinForms.System.Windows.Forms` to the runtime that `install.sh` assembles, with its version
    pinned in a new `bands.tsv` column.
  - Resolve the `System.Private.Windows.Core` and `Accessibility` conflicts.
  - The gate is the MyPod window, or the next crash category, written down.
- **Order:** build tooling first, on Windows with WSL (tasks 7, 9, 8, then 1). Then the run work on Arch
  (tasks 1 to confirm, then 2, 3, 5 and 4).

Fixes follow CONTRIBUTING:

- One change per commit, marked `dnvlf:` in fork code.
- Targets before code.
- Never edit the fixtures. The EZM checkouts are read-only test inputs.

## Done

| Change | Commit | Evidence |
|---|---|---|
| README masthead and project goal | `1088ed9` | |
| `install-deps.sh` | `c7278b3` | Exit 0 as root in clean `archlinux`, `debian:12`, `debian:13` and `ubuntu:24.04` containers. Afterwards, `libglfw.so.3`, a Vulkan ICD (lavapipe when no GPU is visible), `cc`, `python3` and `git` are present. It is not run on the Arch host itself, because it needs `sudo`; the host's packages are installed by hand. |
| CI installs the run packages with `install-deps.sh` | `50f8320` | Runs in the `run-classicwpf` job of this push |
| README quick start uses `install-deps.sh` | `a6b9eae` | |
| `install.sh` builds MSBuild VLF without the NuGet audit (finding F1) | `743c700` | `install.sh` exits 0 on native Arch from a machine with no .NET. Every step runs through "Done", `msbvlf -version` prints `18.9.27.61001`, and Selawik is installed in `sdk/10.0.404/dnvlf/fonts` |
| msbuild fork: Windows targeting by default off Windows (F8, E2) | `7190df94a` | The `net6.0`, `net8.0` and `net10.0-windows` WPF and WinForms projects of the edge matrix build with 0 errors instead of NETSDK1100 |
| msbuild fork: satellite assemblies of non-SDK projects on .NET MSBuild (F2) | `f785f88c1` | `de/MyPod.resources.dll` from the snapshot has the identity and resource names of the Windows build; C# and VB projects of the edge matrix build their satellites |
| msbuild fork: `System.Resources.Extensions` only for .NET Framework 4.6.1 and later (F8, E3) | `5d491354c` | The .NET Framework 4.0 and 4.5 projects of the edge matrix build without MSB3274 and MSB3258 |
| `install.sh` bundles the reference assemblies of .NET Framework 2.0 to 4.8.1 (F8, E1) | `6ed6ed8` | `install.sh` exits 0 on WSL; `dnvlf/ReferenceAssemblies/.NETFramework` holds v2.0 to v4.8.1 (549 MB without the IntelliSense files); the 4.0 to 4.8.1 projects of the edge matrix build |
| ClassicWpf builds a German satellite assembly, checked by CI | `2f69e96` | Local build: `de/ClassicWpf.resources.dll` with the resource `ClassicWpf.Resources.de.resources`, 0 warnings |
| `install.sh`, `msbvlf` and `dnvlf` stop without ICU (F7) | `438c4d5` | `dnvlf` with the ICU paths of its check pointed elsewhere prints the message and exits 1; the normal wrapper runs |
| msbuild fork: cmd.exe build events and Exec commands run through a `/bin/sh` translation (B6, E5) | `f926b6d1e` | 44 unit tests of `DnvlfCmdScript_Tests` pass, 13 of them running translated scripts or `Exec` with `/bin/sh`; the build-event project of the edge matrix runs its pre- and post-build events; the snapshot still builds with 0 errors and 93 warnings |
| design.md describes B6 as built | `a996f2a` | |
| The edge matrix as a public test, run by CI (`tests/build/edge-matrix.sh`) | `8397c40` | 17 projects pass on WSL; with `DNVLF_CMD_TRANSLATION=0` it fails on the build-event project, as it should |
| msbuild fork: warning `DNVLF0002` for a missing dependency that Visual Studio supplies on Windows (E6) | `8fc361cec` | 9 unit tests of `DnvlfVisualStudioAssemblies_Tests` pass (53 dnvlf tests in all); MyPod snapshot as in F9 |
| `install.sh` writes `AssemblyFolders.config` for `~/.local/share/dnvlf/assembly-folders/`; README, design B4; edge-matrix project `old-wpf-vs-dependency` expects `DNVLF0002` | `e6536f9` | 18 projects pass; without `AssemblyFolders.config` the new project fails with "no DNVLF0002 warning", as it should |

The msbuild fork commits are on the local `dnvlf/10.0.4xx` branch of `~/source/dnvlf-workspace/msbuild` (WSL)
until they are pushed.

### Results on WSL Debian 13 (ICU 76), with the commits above

| Check | Result |
|---|---|
| `install.sh` end to end from clean (task 7) | Passes: exit 0 in 204 s, `msbvlf -version` prints `18.9.27.61001` |
| Windows reference build of the snapshot, VS 2022 MSBuild (task 9) | Exit 0 in 22 s, `MyPod\bin\Debug\de\MyPod.resources.dll` present |
| `dnvlf build DeviceConfiguration.sln -v:m --no-incremental` (snapshot, task 1) | Exit 0 in 16 s: 0 errors, 93 warnings, 5 outputs |
| ↳ Satellite (task 8 gate) | `MyPod.resources` 1.0.0.0, culture `de`, no public key, resource `MyPod.Properties.strings.de.resources`: identical to Windows. `MyPod.exe` no longer embeds `strings.de.resources` |
| ↳ Identities and resource names of `MyPod.exe`, `EZMetrology.dll`, `EZMetrology.EZAnything.dll` | Identical to Windows |
| ↳ Warnings by code against Windows | Identical counts for every code except CS1998 (Windows 32, WSL 0; F10) and MSB3245 for `FluentFTP 48.0.3.0` (WSL only). MSB3277: 23 on both |
| ↳ Output folders against Windows (case-insensitive, without `.pdb`) | `MyPodUnitTesting` identical. Linux adds `System.Resources.Extensions.dll` to the other four (F11); Windows adds `Microsoft.mshtml.dll` to `EZMetrology` (F9) |

### Results on native Arch (Omarchy, ICU 78, Hyper-V guest, software Vulkan)

The machine is a Hyper-V guest: its display is `hyperv_drm` on VMBus, with no PCI GPU and no DRM render
node, so Vulkan runs on Mesa's lavapipe (F13). Commits `ef92537` to `825d7e8`.

| Check | Result |
|---|---|
| `install.sh` end to end from clean, at `825d7e8` | Passes: `msbvlf -version` prints `18.9.27.61001` |
| `dnvlf build DeviceConfiguration.sln -v:m --no-incremental` (snapshot, task 1) | Exit 0 in 20 s: 0 errors, 94 warnings, 5 outputs, `de/MyPod.resources.dll`. The 94th warning against WSL is `DNVLF0002` for `Microsoft.mshtml` (F9): the assembly folder of this machine is empty |
| Incremental solution build after a XAML change | 12 s |
| ClassicWpf with `dnvlf run` and lavapipe (task 3) | Renders and exits 0. The screenshot comparison needs Xvfb (F6) |
| MyPod with `dnvlf run` (tasks 2 and 5) | Main window with its ribbon (Device, Measurement, Profiles, View, About), device panel and profile settings; no unhandled exception in 50 s; runs until stopped |
| ↳ `compat.log` | `DXSplashScreen.Show` not shown, `DXWindow.PatchIcon` no decoder, `GetFolderPath` mappings; no `FAILED` |
| ↳ Bluetooth | `PlatformNotSupportedException` from InTheHand, caught by MyPod ("Please ensure your Bluetooth adapter is enabled") |
| ↳ Licensing | No key: MyPod's own no-licence path, rechecked every 15 s |

## Findings

### F1. NuGet's live advisory data can stop `install.sh` (fixed)

The msbuild repository restores with `/warnaserror`, and NuGet's audit reads a live advisory database. An
advisory for `System.Text.Json` 10.0.8 (GHSA-jhxf-6qff-p2jg) turns NU1903 into a restore error, which stops
an unchanged band from installing. `743c700` passes `-p:NuGetAudit=false` to that build only. The VLF SDK
takes only the MSBuild assemblies from it, not `System.Text.Json`. User projects keep the audit, as on
Windows.

### F2. Satellite assemblies of non-SDK projects fail under `msbvlf` (fixed, `f785f88c1`)

```
Microsoft.Common.CurrentVersion.targets(4141,9): error MSB4064: The "EnvironmentVariables" parameter is not
supported by the "AL" task loaded from assembly: Microsoft.Build.Tasks.Core ... /sdk/10.0.404/Microsoft.Build.Tasks.Core.dll
Microsoft.Common.CurrentVersion.targets(4132,5): error MSB4063: The "AL" task could not be initialized with
its input parameters. [deviceconfiguration/MyPod/MyPod.csproj]
```

- **Input:** `MyPod/Properties/strings.de.resx`, the German satellite. It has been in the tree since long
  before the WSL result.
- **Where it fails:** the `GenerateSatelliteAssemblies` target of the fork's
  `src/Tasks/Microsoft.Common.CurrentVersion.targets` runs `AL` whenever
  `GenerateSatelliteAssembliesForCore` is not `true` (condition at line 4123).
- **Why `AL` can't run:** on .NET, `AL` is `AL : TaskRequiresFramework` (`src/Tasks/Al.cs:412`). That stub
  has none of the `ToolTask` parameters, such as `EnvironmentVariables`, so MSBuild cannot initialise it.
- **Why the working path is skipped:** the .NET SDK sets `GenerateSatelliteAssembliesForCore=true`
  (`Sdks/Microsoft.NET.Sdk/targets/Microsoft.NET.Sdk.targets:41`) and defines the `Csc`-based satellite
  target (`:1143`). Only SDK-style projects import that file, and old-format projects never reach either.
- **The WSL "0 errors" result:** that build produced no satellite. Its `MyPod.exe` embeds
  `MyPod.Properties.strings.de.resources` as a neutral resource, and no `de/MyPod.resources.dll` exists
  (F7). On WSL with ICU 76, the same build stops at `AL` as on Arch.
- **Fix**, targets only, validated against Windows:
  - When `MSBuildRuntimeType` is `Core`, `GenerateSatelliteAssembliesForCore` defaults to `true` for non-SDK
    projects.
  - The common targets carry the SDK's `Csc`-based `CoreGenerateSatelliteAssemblies` and
    `_GetAssemblyInfoFromTemplateFile` for non-SDK projects, with `GetAssemblyAttributes` from the SDK's
    `Microsoft.NET.Build.Tasks.dll`. Visual Basic projects, whose references hold no `mscorlib`, get it from
    `$(FrameworkPathOverride)`.
  - Gate (passed): `de/MyPod.resources.dll` with the same identity (name, version, culture, public key token)
    and the same resource names as the Windows `msbuild` output.
  - Add a culture resx to `tests/ClassicWpf`, so public CI covers satellites (CONTRIBUTING principle 7).

### F3. The fixtures' current heads don't build together; use the snapshot

The current `master` heads of `deviceconfiguration` and `ezmetrology.anything` fail on every platform:

- `deviceconfiguration` `master` uses 10 `DynamicSettingKeys` members that no branch of
  `ezmetrology.anything` on the remote defines (CS0117, 10 times).
- `deviceconfiguration` `8aaf7572`, the newest `master` without those members, fails against
  `ezmetrology.anything` `master` with CS1061.

The snapshot below builds through to F2. It is each repository's `master` at the time of dnvlf `401c33d`,
the commit of the Week 1 plan:

| Repository | Commit |
|---|---|
| `ezmetrology` | `ac6a5ed` |
| `ezmetrology.anything` | `cfa2afb` |
| `deviceconfiguration` | `852695d8` |

Export the snapshot rather than checking it out, so that the working clones stay untouched. Do this on
both Windows (in Git Bash) and WSL:

```sh
# from the folder that holds the three clones; the export goes to ../fixtures-401c33d
for pair in ezmetrology:ac6a5ed ezmetrology.anything:cfa2afb deviceconfiguration:852695d8; do
	repo=${pair%%:*}; commit=${pair#*:}
	mkdir -p ../fixtures-401c33d/$repo && git -C $repo archive $commit | tar -x -C ../fixtures-401c33d/$repo
done
```

Build it with the README flow: restore the two libraries first, then build MyPod.

```sh
(cd ezmetrology && dnvlf restore EZMetrology.sln)
(cd ezmetrology.anything && dnvlf restore EZMetrology.EZAnything.sln)
(cd deviceconfiguration && dnvlf build DeviceConfiguration.sln -v:m --no-incremental)
```

### F4. LibreWinForms against the run framework (input for task 5)

Identities read with the reader at the [end of this file](#assembly-identity-reader):

| Assembly | `Dnvlf.WindowsDesktop.App` 0.1.0-preview.69 | `LibreWinForms.System.Windows.Forms` 0.1.0-preview.69 |
|---|---|---|
| `System.Private.Windows.Core` | 10.0.0.0, `b77a5c561934e089` (from `LibreWPF.Transport`) | **11.0.0.0**, `b77a5c561934e089` |
| `Accessibility` | 4.0.0.0, **`b03f5f7f11d50a3a`** | 4.0.0.0, **`31bf3856ad364e35`** |
| `System.Windows.Forms`, `.Primitives`, `.Design`, `LibreWinForms.Platform`, `System.Private.Windows.GdiPlus` | absent | 11.0.0.0, `b77a5c561934e089` |
| `System.Formats.Nrbf`, `System.Windows.Extensions`, `System.Configuration.ConfigurationManager` | 10.0.0.0 | package dependencies, 10.0.10 |

- **Version match:** LibreWinForms 0.1.0-preview.69 is the band's `librewpf_version`.
- **Dependencies:** `ProGPU.System.Drawing.Common` 0.1.0-preview.69, `System.CodeDom`,
  `System.Configuration.ConfigurationManager`, `System.Resources.Extensions`, `System.Windows.Extensions` and
  `System.Formats.Nrbf` (all 10.0.10), and `Silk.NET.GLFW`, `Silk.NET.Input.Glfw` and
  `Silk.NET.Windowing.Glfw` (2.23.0).
- **Where it belongs:** in the throwaway LibreWPF.Sdk project's restore in `install.sh` ("Assembling the WPF
  runtime"), not in `shims/`. NuGet's conflict resolution then picks one `System.Private.Windows.Core` for
  both stacks. This follows from how the framework is attached:
  - `dnvlf run` writes a runtimeconfig that references `Dnvlf.WindowsDesktop.App` as a shared framework
    (`run/Dnvlf.Run/RunCommand.cs:92-101`), so every asset in the framework's `deps.json` is on the TPA
    list.
  - The `shims/` folder is probed only after the TPA list fails (`run/Dnvlf.Run.Hook/AppAssemblyResolver.cs:73-114`),
    and a resolver never runs for an assembly that is already loaded.
- **Still open, to test with MyPod after the change:**
  - Does LibreWPF's WPF work against `System.Private.Windows.Core` 11.0.0.0?
  - Does the runtime accept the `Accessibility` token mismatch?

### F5. The Arch machine's network doesn't route IPv6

The network gives out IPv6 addresses but doesn't route them. `dotnet` sits in `SYN-SENT` to IPv6 addresses
on every NuGet request and does not fall back to IPv4 the way `curl` does. On that machine, set
`DOTNET_SYSTEM_NET_DISABLEIPV6=1` for `install.sh` and for `dnvlf` restores. This needs no dnvlf change.

### F6. Test-harness packages

`tests/run/run-classicwpf.sh` needs `xvfb-run` and `xwininfo`: `xorg-server-xvfb` and `xorg-xwininfo` on
Arch, `xvfb` and `x11-utils` on Debian. `install-deps.sh` covers only the build and run packages, and the
Arch machine has neither tool installed.

### F7. Without a recognised culture, a culture resx becomes a neutral resource

The WSL baseline (0 errors, 93 warnings) is a build in which `strings.de.resx` was not recognised as
German: `MyPod.exe` embeds `MyPod.Properties.strings.de.resources`, and there is no satellite. The
build reported no error and no warning for it. A machine without ICU runs `dnvlf` in invariant
globalization mode (`install.sh`, the `dnvlf` wrapper), where .NET knows no culture but the invariant one.
Reproduced on WSL: ClassicWpf with `Resources.de.resx`, built with `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1`,
logs 0 warnings, has no `de/` folder and embeds `ClassicWpf.Resources.de.resources` in `ClassicWpf.exe`.
The CI check of `2f69e96` fails in that case.
`438c4d5` makes `install.sh`, `msbvlf` and `dnvlf` stop without ICU, so that build cannot happen.

### F8. Edge matrix: other .NET and WPF project kinds

Small projects, each exercising one kind of Windows project, built with `dnvlf build` on WSL. The public
test `tests/build/edge-matrix.sh` builds E1 to E5 and E8 and checks each result. Results with the commits in
[Done](#done):

| # | Project kind | Before | With the fixes | Priority |
|---|---|---|---|---|
| E1 | Old-format WPF for .NET Framework 4.0, 4.5, 4.6.1, 4.8, 4.8.1 | MSB3644: only v4.7.2 reference assemblies bundled | Builds (`6ed6ed8`) | P1, fixed |
| E2 | SDK-style WPF and WinForms, `net6.0`/`net8.0`/`net10.0-windows` | NETSDK1100 | Builds (`7190df94a`); `net6.0` adds NETSDK1138, as on Windows | P1, fixed |
| E3 | Old-format WPF for .NET Framework 4.0 and 4.5, and `ToolsVersion="4.0"` with `$(MSBuildBinPath)` imports | MSB3274/MSB3258 for the automatic `System.Resources.Extensions` reference | 0 warnings (`5d491354c`) | P1, fixed |
| E4 | Old-format Visual Basic WPF with a culture resx | CS0246/CS0518 in the satellite compile | Builds, satellite produced (`f785f88c1`) | P1, fixed |
| E5 | `PreBuildEvent`/`PostBuildEvent` in `cmd` syntax (`if not exist`, `mkdir`, `copy /Y`, `xcopy`, `for %%f`, `if`/`else` blocks) | MSB3073, exit code 2 from `/bin/sh` | Runs (`f926b6d1e`, design B6) | P2, fixed |
| E6 | References whose dependencies Windows finds in registry folders (`AssemblyFolders`, Primary Interop Assemblies) | Dependency silently missing (F9) | Warning `DNVLF0002`, and found from `~/.local/share/dnvlf/assembly-folders/` (`8fc361cec`) | P2, fixed |
| E7 | Old-format WPF for .NET Framework 3.5 | MC1000: `Known type value 275='IAddChildInternal' is not a valid known type` | Unchanged: the .NET XAML compiler's known-type table does not match WPF 3.x | P3, backlog |
| E8 | Old-format WPF 4.7.2 and 4.6.1 to 4.8.1, WinForms, `ApplicationIcon` with `ApplicationManifest`, `.snk` signing, SDK-style `net48` WPF | Build | Build | none |

Not in the matrix, from design module B7 and B9 and `TARGET_PROBLEMS.MD`: `<COMReference>`, `.pfx` signing
keys, ClickOnce publishing, `sgen`, T4 templates and C++/CLI. The EZM fixtures use none of them, nor
E5 to E7 (their only `PostBuildEvent` is empty).

### F9. Dependencies from Visual Studio's assembly folders are silently missing (fixed)

`DevExpress.ExpressApp.HtmlPropertyEditor.Win.v22.1.dll` depends on `Microsoft.mshtml` 7.0.3300.0. On
Windows, ResolveAssemblyReference finds it through the search path
`{AssemblyFoldersFromConfig:...\MSBuild\Current\Bin\AssemblyFolders.config}`, Visual Studio's file that
lists `Common7\IDE\PublicAssemblies` and `Common7\IDE\ReferenceAssemblies\v2.0`, `v4.0`, `v4.5`, and copies
it to `EZMetrology\bin\Debug`. It is not the registry: the `AssemblyFolders` registry key of this machine
lists other folders. On Linux there was no `AssemblyFolders.config`, so the dependency was absent from the
output with no warning. MyPod needs it only if that DevExpress editor is loaded.

MyPod's detailed build log lists 53 unresolved dependencies on Linux and 52 on Windows; `Microsoft.mshtml` is
the only one Windows resolves. The other 52, optional dependencies of DevExpress, Google, Roslyn and other
libraries, are unresolved on both sides, so a warning for every unresolved dependency would be noise.
Matching the names of Visual Studio's 169 assemblies alone would also warn about `System.Memory`,
`System.Collections.Immutable` and `System.Security.Principal.Windows`, which Visual Studio holds in other
versions; matching name and version leaves `Microsoft.mshtml` only.

The fix, as chosen:
- msbuild fork `8fc361cec`: off Windows, ResolveAssemblyReference warns `DNVLF0002` about a dependency that
  was not found and whose name and version are those of an assembly in Visual Studio 2022's folders
  (`DnvlfVisualStudioAssemblies`, 169 identities read from VS 2022 Community 17.14), when the search paths
  read an `AssemblyFolders.config`, as they do on Windows.
- dnvlf: `install.sh` writes `AssemblyFolders.config` into the SDK folder, listing
  `~/.local/share/dnvlf/assembly-folders/` (`DNVLF_ASSEMBLY_FOLDER`), which reinstalling keeps. The README
  says to copy such assemblies there from a Windows machine with Visual Studio.

Verified on the snapshot: with the folder empty, one `DNVLF0002` for EZMetrology naming
`Microsoft.mshtml, Version=7.0.3300.0` and `DevExpress.ExpressApp.HtmlPropertyEditor.Win.v22.1`; with VS's
`Microsoft.mshtml.dll` in the folder, no warning and the file is copied to `EZMetrology/bin/Debug` only, as on
Windows.

### F10. CS1998 depends on the compiler version, not on the platform

The VS 2022 compiler reports CS1998 32 times; the .NET 10 SDK compiler (used by `dnvlf`) reports none.
It is the compiler version, so it is no dnvlf difference.

### F11. `System.Resources.Extensions.dll` in the Linux outputs

The preserialized resx route (design B0) adds a `System.Resources.Extensions` reference to .NET Framework
4.6.1+ projects with resx files, and it is copied to the output. Windows MSBuild embeds such resources
without it. The difference is inherent to that route; .NET Framework needs the assembly at run time to read
preserialized resources.

### F12. The run stops of MyPod after the build, in order, and their fixes

Each stop is fixed in its own commit; every fallback that differs from Windows writes a line to `compat.log`.

| Stop | Cause | Fix |
|---|---|---|
| "Unable to create a Device ID file" in licensing | `CommonApplicationData` is `/usr/share` on Linux, not writable | `ef92537`: `~/.local/share/dnvlf/common/ProgramData`, which replaces the `unshare` overlay |
| `System.Management` 4.0.0.0 not found in `SerialPortService` | no WMI assembly in the framework | `9772d3d`: `System.Management` 10.0.0, which throws `PlatformNotSupportedException` off Windows; MyPod catches it |
| `System.Windows.Forms` 4.0.0.0 in `EventListenerDecorator.Attach` (the WSL stop) | no WinForms in the framework | `e58a870`: LibreWinForms, version in `bands.tsv` (F4) |
| `NullReferenceException` in `DXWindow.PatchIcon` | LibreWPF gives a XAML icon as `BitmapFrameEncode` without a decoder | `0ee02c0`: `SmallIcon` is the icon, DevExpress's own no-frame result |
| `EntryPointNotFoundException: GetDoubleClickTime` in `user32` | LibreWPF's stand-ins lack 53 functions the WPF side imports | `fc50773`: `run/shims/win32extra.c` |
| `NullReferenceException` in `BarPopupBase.GetPopupRoot` | `Popup._popupRoot` is `PopupRoot`, not .NET Framework's wrapper struct | `b3f3baa`: the field's value |
| "Cache raster policy belongs to its creating source thread" | `DXSplashScreen` runs its window on a second UI thread; GLFW delivers events on the main thread | `5bd21ab`: no splash screen |
| `DllNotFoundException` for `UxTheme`, `User32`, `gdi32` | the runtime probes the exact spelling; the stand-ins are `<lower-case>.dll.so` | `775a6d3`: the hook resolves every spelling |

### F13. Without a GPU on the PCI bus, Vulkan needs lavapipe

A Hyper-V guest has no hardware Vulkan; with only `vulkan-radeon` installed, ProGPU reports "Failed to
obtain WebGPU Adapter: No suitable adapter found". `825d7e8` makes `install-deps.sh` install the software
renderer whenever no PCI GPU exists, whatever other drivers are installed. The runs above use
`vulkan-swrast` 26.3.1 unpacked into a scratch folder through `VK_DRIVER_FILES`, because the host's
`install-deps.sh` needs `sudo`; `sudo ./install-deps.sh` installs it properly.

### F14. The snapshot references a Troubleshoot icon from an unpushed commit

`deviceconfiguration` `deb0220d` moved `TroubleshootDrawingImage` from `MyPod/App.xaml` into the EZMetrology
About images, but no `ezmetrology` commit on the remote defines it, so `MainWindow.xaml` line 631 fails at
run time on every platform (XAML resolves `StaticResource` only at run time). The same holds for
`SoftwareAdminWindow.AddActionButton`, used by `deviceconfiguration` `12fae036`. The runs above repair the
exported snapshot only, never the clones:

```sh
git -C deviceconfiguration diff deb0220d deb0220d^ -- MyPod/App.xaml | (cd ../fixtures-401c33d/deviceconfiguration && patch -p1)
```

### F15. Differences from Windows that remain in the run

- No DevExpress splash screen (F12).
- The title-bar icon is not scaled to the small-icon size (F12).
- Win32 functions without a default return their failure value; none is called in the runs above (no
  `dnvlf: Win32 stand-in` line on stderr).
- MyPod's own reports call the managed DTR/RTS path "slower": its native-handle read expects a
  `SafeFileHandle`, and the Unix serial stream holds a `SafeSerialDeviceHandle`. On Linux both paths are one
  `ioctl` each.
- Printing and calibration reports (XtraReports) are untested: LibreWPF's `PrintDialog` returns false.
- The kiosk keyboard hook has no Wayland equivalent.
- Images copied in other apps do not reach the app: LibreWPF's clipboard interface reads text only.

### F16. Interacting with MyPod: the crashes and the Windows device and shell calls

Clicking MyPod's menu toggles crashed it: the click handlers are `async void` and touch the UI after an
`await`, and GLFW delivered input with no `DispatcherSynchronizationContext`, so the continuation ran on a
pool thread; any handler exception then ended the process inside a native callback. `dnvlf audit` and the
MyPod source gave the rest of the list. Each fix is its own commit with a test against a simulator
(design R1, R7, R8, R9):

| Problem | Fix |
|---|---|
| UI touched off the UI thread after `await`; a handler exception ends the process | `9fc1a34`, `fd20dd0`: GLFW events run as dispatcher work |
| `Encoding.GetEncoding(1258)` fails, so every device connection fails; `Thread.Abort` throws | `9fc1a34`, `e193c10` |
| "No LibreWinForms platform backend is registered" (DevExpress `AddMessageFilter`) | `95844f8` |
| `SerialPort` not found | `7995aef`: System.IO.Ports in the framework |
| WMI port listing throws; COM names, Windows error messages | `27ffdb5`, `7daaa92`, `2d6815f` |
| Bluetooth: "ensure your adapter is enabled"; `BluetoothRemoveDevice` missing | `0e88143`: a BlueZ stack |
| Logs in files named `MyPod\Logging\…`; `C:\Users\Public\…` not found | `83f18b9` |
| `Process.Start(folder)`, documents and URLs throw; explorer, notepad, the kiosk restart | `e8f59a9` |
| File dialogs always cancelled (no zenity or kdialog); their prompts end the app | `1509787`, `7da270d`: the XDG desktop portal |
| Paste never sees text copied in other apps | `bfdae4f` |
| DevExpress licence keys unread (BinaryFormatter) | `28d8a67` |
| A maximized window dragged to the screen's corner (`GetCursorPos` (0, 0), no monitor information) | `3f1ff3a` |
| Dialogs throw under Xvfb and window managers without the EWMH modal state (Connect dialog) | `d51fa5a` |
| Ribbon pushed beyond the window's right edge (`GetWindowRect` empty; a maximized DXWindow that the window manager did not maximize) | `722ea3a`, `6a76c2e` |
| An image copy empties the system clipboard | `d91ea26`: PNG through `wl-copy` or `xclip` |
| Two COM names for one device in `DNVLF_COM_PORTS` | `d5f0812` |
| `dnvlf audit` on a missing or non-.NET file: usage line, or a clean report | `3c06b2b` |

MyPod now starts with no unhandled exception and no `PlatformNotSupportedException` from WMI. The
first-chance exceptions left in `exceptions.log` all happen, or are caught, the same way on Windows, or come
from the test machine:

- no BlueZ service or adapter on the test machine, so 32feet falls back to its Windows stacks and finds none;
- the runtime probing for a `MyPod.deps.json`, the optional SDL backends of Silk.NET, a DevExpress theme
  assembly that does not exist (DevExpress falls back), and a ProGPU path-atlas retry;
- the DevExpress icon `NullReferenceException` that the F12 detour handles;
- `EZAnythingConsole.txt` "used by another process": `EZMetrology.EZAnything/Console.cs` calls
  `File.Create` without disposing the stream, which holds the file with `FileShare.None` until it is
  finalized, so the `AppendAllText` after it is refused, as on Windows, and caught ("FileLock Error").

## Task list

| # | Task | Status | Machine |
|---|---|---|---|
| 1 | Build MyPod (snapshot fixtures, F3) with dnvlf: 0 errors and the warnings compared with WSL | done on WSL and Arch | |
| 2 | Run `MyPod.exe` with `dnvlf run` to the WinForms stop; keep `missing.log` and `compat.log` | done, and past it (F12) | Arch |
| 3 | Run ClassicWpf with `dnvlf run` (`tests/run/run-classicwpf.sh`, after F6) | done: renders and exits 0; the screenshot comparison needs Xvfb | Arch |
| 4 | Record the step 1 evidence in the "What is proven" table of `Docs/Plan/Week1.md` | done | |
| 5 | Week 1 step 2: LibreWinForms in the run framework (F4) | done: `e58a870` | Arch |
| 6 | Write this checkpoint and push | done | |
| 7 | Keep the hand-patched WSL prefix, run `install.sh` from clean, and carry every needed difference | done: every difference is rebuild noise (below) | WSL |
| 8 | Fix satellite assemblies of non-SDK projects in MSBuild VLF (F2) | done, push pending | WSL |
| 9 | Windows reference build of the snapshot with `msbuild`, compared with the `msbvlf` output (module B4) | done | Windows |
| 10 | Build events in `cmd` syntax (E5, design B6) | done, push pending | WSL |
| 11 | Dependencies from Visual Studio's assembly folders (E6, F9): a warning naming the missing dependency, and a folder to supply it | done, push pending | WSL |
| 12 | A culture resx without ICU (F7): fail or warn instead of embedding it as neutral | done: stop without ICU | WSL |
| 13 | The edge matrix (F8) as a public test with expected results, run by CI | done | WSL |
| 15 | Push the msbuild fork's `dnvlf/10.0.4xx` and dnvlf `mid-work/week1-arch` | done: `f926b6d1e` and `686c987` | WSL |
| 16 | MyPod's main window on native Arch (F12) | done | Arch |
| 17 | Interact with MyPod: every tab, dialog and window, with `compat.log` and the stderr reports as the work list | in progress: the crash causes and device calls are fixed (F16); a manual click-through on the desktop remains | Arch |
| 18 | Backslash paths | done: `83f18b9` | Arch |
| 19 | A debugging loop: portable PDBs, `dnvlf run --debug`, a breakpoint in MyPod source (Week 1 step 5) | pending | Arch |

### Task 7: the differences between the hand-patched prefix and `install.sh`

`diff -rq ~/.dotnet-dnvlf.handpatched ~/.dotnet-dnvlf`, 75 lines:

| Difference | Lines | Verdict |
|---|---|---|
| `TelemetryStorageService/` | 47 | obsolete: CLI telemetry caches |
| `sdk-advertising/10.0.400/...workloadset.json`, `workloadVersion.txt` | 2 | obsolete: workload state of the stock SDK |
| MSBuild and NuGet assemblies in `sdk/10.0.404/` | 21 | rebuild noise: same `AssemblyInformationalVersion` commits (msbuild `c0149244`, NuGet `70d3ff99`) |
| `PresentationBuildTasks.dll` | 1 | rebuild noise: same size; only the path-derived names of generated regex classes differ |
| `Dnvlf.Run.dll`/`.pdb`, `Dnvlf.Run.Hook.dll`, `shims/System.Web.Extensions.dll` | 4 | rebuild noise: same sizes; only the embedded source commit differs |
| `Microsoft.Common.CurrentVersion.targets`, `Microsoft.NETFramework.CurrentVersion.targets`, `Microsoft.WinFx.targets` | 0 | identical to the fork |

Nothing needs carrying into a fork or `install.sh`.

### Backlog: nice to have

Work that no known project needs, taken up when nothing above is open.

| Item | Why it waits |
|---|---|
| WPF 3.x XAML (E7): build old-format WPF for .NET Framework 3.5 | Needs the XAML compiler's WPF 3.x known-type table; no EZM project targets 3.5 |

## Next steps

On Arch, in order:

1. Task 17: open every tab, dialog and window of MyPod on the desktop (XTest cannot drive XWayland under
   Hyprland, so this is by hand). Each new stop or fallback goes into F12, F15 or F16 with its commit. Watch
   stderr for `dnvlf: Win32 stand-in` lines and run `dnvlf audit MyPod.exe` after each fix.
2. Connect a real pod over USB serial and over Bluetooth, and flash one ESP: the simulators prove the
   Windows API answers, not the hardware's timing.
3. Task 19: the debugging loop, which makes every later stop cheaper.
4. Native Debian: `install-deps.sh`, `install.sh`, the snapshot build and the run, to close the last row
   of "What is proven".

The dev loop used for the run work rebuilds only what changed instead of running `install.sh`:

- the startup hook: build `run/Dnvlf.Run.Hook` as `install.sh` does and copy its DLLs into the framework
  folder;
- the Win32 stand-ins: the two `cc` lines of `install.sh`, the copy of `win32compat.so` and its 18 links;
- the framework's packages: the "Assembling the WPF runtime" step with the extra `PackageReference`.

## Assembly identity reader

A file-based C# app, run with `dotnet run asmid.cs -- <files>`. It reads metadata only and never loads the
assemblies for execution.

```csharp
using System.Reflection;

foreach (string path in args)
{
    try
    {
        AssemblyName name = AssemblyName.GetAssemblyName(path);
        byte[] token = name.GetPublicKeyToken() ?? [];
        Console.WriteLine($"{Path.GetFileName(path),-48} {name.Version,-12} {Convert.ToHexString(token).ToLowerInvariant()}");
    }
    catch (BadImageFormatException)
    {
        Console.WriteLine($"{Path.GetFileName(path),-48} (not managed)");
    }
}
```
