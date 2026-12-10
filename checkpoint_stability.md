# Checkpoint: MyPod stability and Linux-native device I/O

Full plan: stability and Linux-native device I/O (root causes C1–C18, phases A–E, tests). Summary:
- A: crash fixes (dispatcher context and exception routing at GLFW entry points, legacy code pages and
  Thread.Abort, LibreWinForms backend, System.IO.Ports).
- B: `dnvlf audit <app.exe>` static scan.
- C: serial (COM names to /dev/tty*, ioctl modem lines, a System.Management replacement fed by sysfs/udev).
- D: a BlueZ stack for 32feet, and a bluetoothapis stand-in.
- E: Windows paths, Process.Start, portal file dialogs, user32 cursor and monitor calls, clipboard,
  DevExpress licence.

## Done (built into ~/.dotnet-dnvlf by the scratch dev scripts)
- A1 `run/Dnvlf.Run.Hook/CompatPatches/DispatcherInputPatch.cs`, registered in `CompatPatches.cs`; hook csproj
  references Silk.NET.Maths.
- A2 `CompatPatches/FrameworkDefaultsPatch.cs` (CodePagesEncodingProvider, Thread.Abort -> Interrupt).
- A3 `install.sh` adds LibreWinForms.ProGPU and LibreWinForms.WindowsFormsIntegration;
  `LibreWinFormsRegistration.cs` is called before `LibreWpfRegistration` in `StartupHook.cs`.
- A4 `install.sh` adds System.IO.Ports (the deps.json already picks the Unix build; make-framework.py needs
  no change).
- Test app `tests/InputWpf` (real-click checks for the context and exception routing, code page 1258,
  Thread.Abort); `tests/run/xclick.py` (XTest clicks); `tests/run/run-inputwpf.sh` (Xvfb).

## Not yet verified
- run-inputwpf.sh: XTest input does not reach XWayland windows under Hyprland. It needs Xvfb:
  `sudo pacman -S --needed xorg-server-xvfb xorg-xwininfo python-dbusmock`.
- MyPod has not been rerun with A1–A4.

## Next
1. Install the packages above. Run `tests/run/run-inputwpf.sh`, then MyPod (toggles, menus, DevExpress bars).
2. Commit A1–A4 one by one, and add run-inputwpf.sh to the band workflow (xvfb, libxtst).
3. Phases B, C, D and E as in the plan; then update design.md R7–R9, Week1.md and checkpoint_week1.md, and push.
