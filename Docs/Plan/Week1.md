# Week 1: MyPod on Debian and Arch

The objective is a MyPod build that runs on Debian and Arch Linux with no change to the MyPod
sources, and a development loop that is usable every day. This file is the plan for the first two
weeks of that work: what is already proven, where the hard bottlenecks are, and the order the next
steps are taken in, each with a gate that decides whether it worked.

## Verdict

The project's centre of gravity has moved. MyPod already compiles on Debian unmodified and reaches
`MainWindow.InitializeComponent()` before dying on one missing assembly. The WinForms blocker that
the handoff calls "the blocker" is no longer a research problem: `LibreWinForms.System.Windows.Forms`
exists on NuGet, carries the identity DevExpress asks for, and the hook already has the insertion
point for it. What is unbounded now is DevExpress's private-member reflection into WPF internals,
and what is missing for daily work is reproducibility and a debugger, not a WinForms implementation.

The next steps are therefore not more compatibility patches. They are: reproduce the state off WSL,
drop in LibreWinForms, turn the reflection tail into a mechanical queue, and make the
edit-build-run-debug loop exist.

## What is proven

| Claim | Evidence | Status |
|---|---|---|
| The MyPod solution builds, unmodified, on Debian (WSL) | a full-solution build logs 0 errors, 93 warnings, 66 s, 5 outputs | proven |
| The build is close to Windows parity | only unresolved reference is `FluentFTP 48.0.3.0` (MSB3245); 46 MSB3277 conflicts | nearly |
| MyPod opens its main window | on native Arch from a clean `install.sh`: the main window with its ribbon, device panel and profile settings, no unhandled exception, every compatibility fallback in `compat.log` | proven |
| WinForms resolves through LibreWinForms | LibreWinForms restored with LibreWPF into the framework; `System.Private.Windows.Core` resolves to 11.0.0.0 for both, `Accessibility` keeps `b03f5f7f11d50a3a` | proven |
| The run layout is reproducible from `install.sh` | `install.sh` from clean on WSL Debian 13 and native Arch; the MyPod run above uses no hand patch | proven |
| It works on native Debian and Arch | Arch (Omarchy, a Hyper-V guest, software Vulkan through lavapipe): builds with 0 errors and opens the main window, without the `unshare` overlay. Native Debian is not run | Arch proven |
| UI handlers behave as on Windows | real X clicks on `tests/InputWpf`: the handler has the dispatcher's synchronization context, resumes on the UI thread after an `await`, and an exception reaches `DispatcherUnhandledException` instead of ending the process; MyPod starts with no unhandled exception. A click-through of MyPod's own menus is not automated: XTest does not reach XWayland windows under Hyprland | mechanism proven |
| Devices are reachable through Linux drivers | serial ports with Windows names, WMI port queries and device events, DTR/RTS and data against `socat` ports; Bluetooth discovery, PIN pairing, SPP data and device removal against a bluetoothd stand-in (design R8). No real pod is attached to the test machine | proven on simulators |
| It is debuggable | no portable PDBs, no attach, no wait-for-debugger switch | absent |
| The unit tests run on Linux | `MyPodUnitTesting.exe` is a net472 console app; it builds but cannot start | absent |

## The correction that changes the plan

The handoff says that no LibreWinForms package exists and that WinForms interop was not exercised.
That was true when it was written. `LibreWinForms.System.Windows.Forms 0.1.0-preview.69` is on
NuGet, and its assemblies are:

| Assembly | Name | Version | Token |
|---|---|---|---|
| `System.Windows.Forms.dll` | `System.Windows.Forms` | 11.0.0.0 | b77a5c561934e089 |
| `System.Windows.Forms.Primitives.dll` | same | 11.0.0.0 | b77a5c561934e089 |
| `LibreWinForms.Platform.dll` | same | 11.0.0.0 | b77a5c561934e089 |
| `System.Private.Windows.Core.dll` | same | 11.0.0.0 | b77a5c561934e089 |
| `ProGPU.System.Drawing.Common` | `System.Drawing.Common` | preview.70 | n/a |

Name and token are what `System.Windows.Forms, Version=4.0.0.0, PublicKeyToken=b77a5c561934e089`
asks for, and the binder accepts it the same way it accepts LibreWPF's WPF assemblies, which keep
the original names and tokens at version 11.0.0.0 for a 4.0.0.0 reference. The hook's
`AppAssemblyResolver` (`run/Dnvlf.Run.Hook/AppAssemblyResolver.cs:15,100`) probes a framework-level
`shims/` folder last, which is where these belong. Blocker one is therefore a vendoring job, and it
also closes the `System.Drawing.Common` gap that MyPod needs for the generated `Properties.Resources`
classes.

Two conflicts are real and are the content of that step:

- `System.Private.Windows.Core` exists in both: the framework has 10.0.0.0, LibreWinForms has
  11.0.0.0. It is the internal assembly shared by WPF and WinForms, so the higher version wins and
  WPF binds against a build LibreWPF did not ship.
- `Accessibility` is 4.0.0.0 in both but with different tokens: the framework's is
  b03f5f7f11d50a3a, LibreWinForms' is 31bf3856ad364e35.

That experiment decides the next two weeks. It is half a day of work, not a plan.

## Bottlenecks, ranked

| Rank | Bottleneck | Why it is the bottleneck | Uncertainty | Cost |
|---|---|---|---|---|
| 1 | DevExpress private-member reflection into WPF and `System.Xaml` internals | The only unbounded axis. Each gap is a `NullReferenceException` in a static constructor, and the current fix is a one-off IL hook per member. This is what makes "every new screen crashes" the normal experience. | high | days to instrument, weeks to exhaust |
| 2 | WinForms and `System.Drawing` identity | Blocks the window today. Bounded by LibreWinForms, but the Core and Accessibility conflicts are real. | medium | 1 to 2 days |
| 3 | The run environment is assembled by hand and only proven on WSL | No one else can reproduce the result. `dnvlf run` needs `prefix/dotnet` (`run/Dnvlf.Run/RunCommand.cs:58,75`), which is the whole VLF SDK. | low | 1 to 2 days |
| 4 | No debugger and no portable PDBs | This is what friction means daily: every failure costs a print-and-rerun cycle. It multiplies every item above. | low | 0.5 to 1 day |
| 5 | The native Win32 surface | Latent. The framework ships stand-ins for user32, uxtheme, dwmapi, gdi32, shell32, comdlg32 and kernel32. Missing are shcore, usp10, ole32, oleaut32, version, psapi, d2d1 and d3d11. App-side use is small: user32 monitor and cursor calls in `MyPod/View/Windows/LatchSessionWindow.xaml.cs:170-187` (answered from LibreWPF's monitor service, design R7), the keyboard hook in `EZMetrology/Utils/KeyboardHookInteraction.cs:39-62`, `BluetoothAPIs.dll` (BlueZ, design R8) and `kernel32`. `dnvlf audit` lists the rest without running the app. | medium | evidence-driven |
| 6 | Fidelity: fonts, DPI, screenshots | Does not stop a window; it makes every screenshot a false bug. Runs currently show DejaVu, and the installed prefix has no `dnvlf/fonts` at all. | medium | 2 to 3 days |
| 7 | Devices and transport | MyPod's function depends on its pods. InTheHand 32feet has only Windows stacks and `BluetoothAPIs.dll` is Windows-only; the startup hook adds a BlueZ stack and answers serial ports and WMI from sysfs (design R8). What remains is real hardware: pairing agents, RFCOMM timing and USB bridges have only been run against simulators. | medium | hardware time |
| 8 | Preview version coupling | LibreWPF, LibreWinForms and ProGPU move as a coordinated preview train. One upgrade can move the whole surface. | medium | pin and manifest |

## The next ten working days

Each step has a gate. If a gate fails, the fallback is written down, so no step becomes open-ended.

### 1. Reproduce the state off WSL (1 day)

Run `install.sh` end to end on a clean Debian 13 container and a clean Arch container, not WSLg,
build MyPod from the clean copy, and run it with `dnvlf run`. Expect fixups in the `shims/` copy,
the hook's dependency copy, the fonts and the `dnvlf` command on `PATH`.

Gate: the exact MyPod stop, on both distributions, from a documented script.

This comes first because everything below is unverifiable without it.

### 2. WinForms through LibreWinForms (1 to 2 days)

Extend the runtime step of `install.sh` (around line 153) to copy `LibreWinForms.System.Windows.Forms`,
`.Primitives`, `.Design`, `LibreWinForms.Platform`, `System.Private.Windows.Core`,
`System.Private.Windows.GdiPlus` and the `ProGPU.System.Drawing.Common` closure into the framework's
`shims/` folder, and log every binding decision to `compat.log`.

Gate: the MyPod window, or the next crash category.

Fallback: a small `System.Windows.Forms` shim behind an environment variable, providing
`Application`, `IMessageFilter`, `Keys` and `Screen`. That gets the window but loses the Bars message
filtering. It is acceptable for a day, not for a week.

### 3. Turn the reflection tail into a queue (2 days, highest leverage)

Two parts.

Instrumentation: log every failed non-public `GetField`, `GetMethod`, `GetProperty` and
`GetNestedType` with the declaring type, the member name and the requesting assembly, and every
`FileNotFoundException` and `MissingMethodException`, to a machine-readable log. Today the first
crash hides the next ten.

Mechanism: stop writing one IL hook per crash. Use two generic layers. A reflection alias table maps
.NET Framework private member names to their LibreWPF names and is applied where the lookups happen.
An install-time IL patch pass over the framework's own assemblies, with Cecil, covers members that
cannot be aliased because they were added or had their signature changed. The framework is an
artifact this project produces; patching it at install time is cleaner than detouring at run time, it
survives LibreWPF updates as a versioned patch set, and generic entries can go upstream.

Gate: no crash without a classified log entry, and every alias or patch entry has a test.

### 4. A run-only install (1 to 2 days, in parallel with step 3)

Write `install-run.sh`: a standalone runtime root with the host, `Microsoft.NETCore.App` 10, the
`Dnvlf.WindowsDesktop.App` framework and `shims/`, assembled from pinned NuGet packages with no
forks, no MSBuild and no `bands.tsv`. `Locations.GetPrefix()` loses its four-levels-up heuristic.

Gate: a container with no VLF SDK runs ClassicWpf and MyPod to the same stop in under five minutes.

This also gives CI jobs on Debian 12, Debian 13 and Arch for the first time.

### 5. A debugging loop (0.5 to 1 day)

Emit portable PDBs from the build; the net472 output currently has Windows PDBs, so CoreCLR has
nothing to map. Add `dnvlf run --debug` and a wait-for-debugger switch, then verify a breakpoint in
`App.xaml.cs` under netcoredbg or VS Code.

Gate: a breakpoint in MyPod source hit on Linux, twice in a row.

### 6. MyPod to a main window and a first screen (2 to 4 days)

Work the queue from step 3.

Gate: the main window, 60 seconds without crashing, a screenshot on both distributions, and an
edit-to-run loop under 60 seconds. That is the first honest "MyPod runs on Linux" result, and it is
defensible because step 1 made it reproducible.

### Then, weeks 3 and 4, in this order

- Backslashes, drive letters and case in file paths: done (design R9). Pack-URI resource names were
  already matched without regard to case, as on Windows.
- `CommonApplicationData` without the `unshare` overlay: done (a stand-in folder, design R1).
- Add Selawik and the font configuration, and record DPI baselines.
- Try `MyPodTesting.exe` under `dnvlf run`. If the NUnit runner starts, the whole test suite becomes
  usable on Linux.
- Then the kiosk P/Invokes (the low-level keyboard hook has no Wayland equivalent).

## Edge cases that will bite a MyPod-only development cycle

Build:

- `FluentFTP` is unresolved and compiles only because nothing touches it yet.
- 46 MSB3277 conflicts hide which copy of an assembly actually binds.
- `--no-incremental` was used, so incremental XAML and resx builds are unproven.
- The recorded build ran with `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1`, but Debian and Arch have
  ICU, so the first native build is not the configuration that was proven.
- Debian 13 has the known `netstandard-targeting-pack-2.1` packaging gap for SDKs below 10. SDK 10
  is unaffected, but pinning an older band reintroduces it.

Run:

- Windows PDBs mean no source debugging.
- `Microsoft.Win32.Registry` (11 files) and `SystemEvents.PowerModeChanged` may throw rather than
  return defaults.
- X11 clipboard contents are lost when the owning process exits.
- There are two file-dialog implementations, the WPF one and the WinForms one, and only one is
  likely tested.
- `System.Drawing.Common` throws `PlatformNotSupportedException` on .NET 7 and later unless the
  ProGPU replacement is used. That is another reason step 2 is one job.
- Printing has no CUPS story: `DevExpress.XtraCharts` in
  `MyPod/Reports/SpeedBayVerificationReport.Designer.cs` and `System.Drawing.Printing`. Treat it as
  a named non-goal until a workflow needs it.

Environment:

- Debian 12, with ICU 72, Mesa 22 and lavapipe, is the weakest renderer. Debian 13, with ICU 76, and
  Arch, rolling, are easier but untested.
- XWayland and native Wayland diverge; native Wayland is opt-in and lower fidelity.
- Monitor and DPI APIs behave differently under X11 multi-head, which affects the latch window's
  `MonitorFromPoint`.

Testability:

- The pods are BLE. Nothing in EZAnything works without them, so "it runs" and "it is usable" are far
  apart until a simulator or a transport bridge exists.
- There is no UI automation and no Windows screenshot reference, which makes "looks right"
  unfalsifiable.

## What not to do now

Do not split the repositories, do not write AUR or `.deb` packaging, do not add Win32 stand-ins
speculatively, do not chase native Wayland, do not write another per-crash IL hook before the alias
and patch mechanism exists, and do not treat WinForms as a project. It is one afternoon of vendoring
unless the identity conflicts say otherwise.

## Decisions

1. WinForms: vendor LibreWinForms as the answer, with a temporary detour only if the Core and
   Accessibility conflicts cannot be resolved in a day.
2. Framework fixes: an install-time Cecil patch set and a reflection alias table over LibreWPF's
   assemblies, rather than a LibreWPF source fork, until a gap genuinely needs a source change.
3. Run-only install before the window: accept the one-day detour so that later results are
   reproducible and CI can run.
4. Definition of success: MyPod opens, shows the device list, runs for 10 minutes, an edit-to-run
   loop takes under 60 seconds, and a breakpoint works. Printing, BLE without a simulator, kiosk
   hooks and native Wayland are published non-goals.
5. Devices: a simulator, a transport shim, or accepting that MyPod on Linux is UI-only for this
   version. This decides whether the result is a usable tool or a demo.

Steps 1 and 2 are the critical path and start immediately.
