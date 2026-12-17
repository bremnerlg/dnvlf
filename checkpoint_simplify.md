# Checkpoint: MyPod speed under dnvlf run

## Plan
1. Measure where MyPod's time goes under `dnvlf run` (Xvfb, lavapipe, 1280x800) instead of estimating.
2. Commit the code-review fixes one at a time.
3. Add an opt-in switch for the largest cost the hook can influence (drop-shadow effect passes).
4. Apply the clean-ups the simplification review found in `run/Dnvlf.Run.Hook` and `run/shims/win32extra.c`,
   one commit each.
5. Rerun the run suites and MyPod, review the branch diff, push to `origin/main` and `mid-work/week1-arch`.

## Measured
- Startup to a settled screen: about 17 s (16-20 s). Ribbon tab repaint: 170-600 ms by default.
- Main thread during tab clicks: 87 % LibreWPF rendering (WgpuContext.Submit 43 %, effect passes 26 %,
  SurfacePresent 16 %, lock contention 10 %, bitmap hashing 6 %, path-atlas retries 6 %). No hook patch
  reaches 0.5 %.
- `DNVLF_DROP_SHADOWS=off`: repaint 130-225 ms against 170-355 ms by default on the same run of clicks.
- ReadyToRun (crossgen2) of the framework and the app: half the JIT work, no change in startup or repaint.
- These figures are in design.md ("Speed without a GPU").

## Done (on origin/main and mid-work/week1-arch, 6629c87)
- Code-review fixes: aa6d775..194b6af.
- `DNVLF_DROP_SHADOWS=off` (`EffectPassesPatch`): 39b59b6.
- Clean-ups: one log-once helper (`Diagnostics.AppendOnce`), the log folder found once, the exception log
  walks the stack only for entries it writes, one assembly-load mechanism that unsubscribes (DevExpress
  Xpf.Core patches included), a relative Windows path checked once, `DNVLF_COM_PORTS` parsed once, WQL
  LIKE compiled at parse time, clipboard PNG written off the UI thread, one D-Bus call for the radio
  address, ports without modem lines asked once, the pump's dispatcher looked up once, one setter export
  for the four screen functions, unreachable install guards removed, the COM-number file written only
  when a number is assigned, the WMI event queue only for `WaitForNextEvent`.
- Verified: inputwpf PASS (4 runs), serialwmi 14/14, bluetooth 9/9, windowsshell 17/17, filedialogs 10/10,
  licensekeys 1/1, classicwpf PASS; `WaitForNextEvent` returned a new port's arrival through the probe app;
  MyPod under Xvfb with and without shadows: all 21 patches installed, 0 unhandled exceptions.

## Left
- Skipped from the review as large and without a speed effect: a shared detour helper, `Func`/`Action`
  instead of named delegate types, one resolver handler for the hook and the app.
- Upstream LibreWPF candidates (report only with the owner's OK): bitmap pixels hashed every frame
  (`WpfBitmapSourceImageAdapter.HashBytes`), lock contention in rendering, path-atlas render retries.
- Known bugs left for later: `EnsureProfile` registration; `GetWindowRect` for a really maximised window;
  Restore does nothing without a window manager; `dnvlf audit` on a folder says "does not exist";
  wl-copy's stderr reaches the app's console.
