# Checkpoint: Week 1, MyPod on Debian and Arch

This checkpoint pauses the Week 1 work of [`Docs/Plan/Week1.md`](Docs/Plan/Week1.md) during step 1. It holds
the whole plan being carried out, what is done with its evidence, the findings, the task list with each
task's status, and the next steps in order.

The work continues in two places:

- **Windows 11 with WSL Debian: the build tooling.** On one machine, `msbuild` (Visual Studio) and
  `msbvlf` (WSL) can build the same fixtures, so Windows can act as the referee (CONTRIBUTING principle 6).
- **The native Arch machine: the `dnvlf run` tests,** once the build side works.

## Resume here

1. Pull `main`. `mid-work/week1-arch` points at the same commit.
2. Create the [task list](#task-list) in the task tracker, with the statuses shown.
3. Start with task 7, **before** running `install.sh` on WSL. `install.sh` deletes `$DNVLF_PREFIX`
   (`rm -rf "$PREFIX"`), and the WSL `~/.dotnet-dnvlf` holds hand patches that are in no commit.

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

### Results on native Arch (Omarchy, ICU 78, AMD GPU with RADV, Wayland)

| Check | Result |
|---|---|
| `install.sh` end to end from clean | Passes with `743c700` |
| Restore of `EZMetrology.sln`, `EZMetrology.EZAnything.sln` (snapshot fixtures, F3) | Pass: exit 0 |
| `dnvlf build DeviceConfiguration.sln -v:m --no-incremental` (snapshot fixtures) | **Fails**: exit 1 in 13 s, 1 error (F2) |
| ↳ `EZMetrology.dll`, `EZMetrology.EZAnything.dll` | Built |
| ↳ MyPod | Compiles: `obj/Debug/MyPod.exe` and 92 `.baml` files exist. It stops at satellite assembly generation (F2) |
| ↳ FirmwarePackager, MyPodTesting | Not built (the build stops first) |
| ↳ Warnings | 86 in the projects built (WSL full solution: 93). MSB3245 for `FluentFTP 48.0.3.0`, as on WSL. 0 MSB3277 in the projects built (WSL full solution: 46) |
| ↳ Case sensitivity | No errors from it on a case-sensitive filesystem |
| `dnvlf run` MyPod, ClassicWpf | Not run (tasks 2 and 3) |

## Findings

### F1. NuGet's live advisory data can stop `install.sh` (fixed)

The msbuild repository restores with `/warnaserror`, and NuGet's audit reads a live advisory database. An
advisory for `System.Text.Json` 10.0.8 (GHSA-jhxf-6qff-p2jg) turns NU1903 into a restore error, which stops
an unchanged band from installing. `743c700` passes `-p:NuGetAudit=false` to that build only. The VLF SDK
takes only the MSBuild assemblies from it, not `System.Text.Json`. User projects keep the audit, as on
Windows.

### F2. Satellite assemblies of non-SDK projects fail under `msbvlf` (blocks task 1)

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
- **Open question:** the WSL result records 0 errors for the full solution. Either the hand-patched WSL
  prefix avoids `AL`, or that build produced no satellite at all. Check whether `de/MyPod.resources.dll`
  exists in the WSL output (task 7). If it is missing, the WSL "0 errors" hid a silent difference from
  Windows.
- **Proposed fix**, targets before code; validate it against Windows:
  - When `MSBuildRuntimeType` is `Core`, default `GenerateSatelliteAssembliesForCore` to `true` for non-SDK
    projects.
  - Give the common targets a `Csc`-based satellite target equivalent to the SDK's.
  - The gate is `de/MyPod.resources.dll` with the same identity (name, version, culture, public key token)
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

## Task list

| # | Task | Status | Machine |
|---|---|---|---|
| 1 | Build MyPod (snapshot fixtures, F3) with dnvlf: 0 errors and the warnings compared with WSL | in progress, blocked by 8 | WSL, then confirm on Arch |
| 2 | Run `MyPod.exe` with `dnvlf run` to the WinForms stop; keep `missing.log` and `compat.log` | pending | Arch |
| 3 | Run ClassicWpf with `dnvlf run` (`tests/run/run-classicwpf.sh`, after F6) | pending | Arch |
| 4 | Record the step 1 evidence in the "What is proven" table of `Docs/Plan/Week1.md` | pending | build rows on WSL, run rows on Arch |
| 5 | Week 1 step 2: LibreWinForms in the run framework (F4) | pending, research done | Arch |
| 6 | Write this checkpoint and push | done | |
| 7 | Keep the hand-patched WSL prefix, run `install.sh` from clean, and carry every needed difference into the forks or `install.sh` | pending | WSL |
| 8 | Fix satellite assemblies of non-SDK projects in MSBuild VLF (F2) | pending | WSL and Windows |
| 9 | Windows reference build of the snapshot with `msbuild`, compared with the `msbvlf` output (module B4) | pending | Windows and WSL |

## Next steps on Windows 11 and WSL Debian

### Task 7: keep the hand patches, then install from clean

```sh
mv ~/.dotnet-dnvlf ~/.dotnet-dnvlf.handpatched
cd dnvlf && ./install.sh
diff -rq ~/.dotnet-dnvlf.handpatched ~/.dotnet-dnvlf
```

Ignore runtime folders that differ only because the stock SDK in `~/.dotnet` differs. Each other
difference is one of three things:

- a fix to carry into a fork (one commit, a `dnvlf:` comment, CONTRIBUTING principle 2),
- a fix to carry into `install.sh`,
- or obsolete.

Pay particular attention to the targets in `sdk/10.0.404/`, because of F2. Keep `~/.dotnet-dnvlf.handpatched`
until every difference is accounted for.

### Task 9: the Windows reference build

1. Export the F3 snapshot into a folder of its own.
2. With the Visual Studio MSBuild, restore the two library solutions first, as on Linux. Each
   `packages.config` project resolves `..\packages` relative to its own solution.
   - Run `msbuild <solution> -t:restore -p:RestorePackagesConfig=true` for `EZMetrology.sln`,
     `EZMetrology.EZAnything.sln` and `DeviceConfiguration.sln`.
   - Then build: `msbuild DeviceConfiguration.sln -p:Configuration=Debug`.
3. Keep the output folders, in particular `MyPod\bin\Debug\de\MyPod.resources.dll`, for the comparison.

### Task 8: fix F2

Follow the proposed fix in F2, in the msbuild fork's `dnvlf/10.0.4xx` branch. The gate is the F2 identity
check against the task 9 output, plus a MyPod build with 0 errors. Then task 1: build the snapshot with
`msbvlf` on WSL, and compare the warning list and the output folders with Windows.

### Then, on Arch

1. Pull, then run `DOTNET_SYSTEM_NET_DISABLEIPV6=1 ./install.sh`.
2. Confirm task 1.
3. Work through tasks 2, 3 and 5.
4. Finish with the run rows of task 4.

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
