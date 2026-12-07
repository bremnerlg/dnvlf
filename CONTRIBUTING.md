# Contributing to dnvlf: principles

dnvlf is a small patch set laid over each new .NET release, not a set of forks that drift away on their own. The principles below are how contributors keep it that way; each one keeps the patch set small enough to carry forward release after release.

## Principle 1: Never touch the project

If a Windows project needs editing before it builds on Linux, the fix belongs in the toolchain. A project that has to change is a dnvlf bug, not a user's problem.

## Principle 2: One change, one commit, one `dnvlf:` comment

- Each change does one thing, lives in its own commit and is marked `dnvlf:` in the code.
- Then a new .NET release means replaying a short list of commits, not untangling a merged history.
- If a commit message needs the word "and", split the commit.

## Principle 3: Targets before code

- Reach for `.targets` and `.props` first: they rebase easily and need no rebuild.
- Change C# only when MSBuild's language can't express the fix, as with path case or the license compiler.

## Principle 4: Follow the SDK band

- A fork has to match the SDK it is laid over. SDK 10.0.4xx means MSBuild 18.9, WPF `release/10.0` and NuGet 7.9.
- Each band gets its own branch in every fork, named after the band: `dnvlf/10.0.4xx`, `dnvlf/11.0.1xx`.
- `install.sh` picks the branches for an SDK from one version table in this repository, never from hard-coded versions.
- Follow the LTS releases, plus the newest STS if it's worth it. Fewer bands means less to carry.
- When upstream's exact commit isn't public (NuGet's SDK builds come from an internal mirror), use the closest public release branch and say so in the table.

## Principle 5: Replay, don't merge

A new band starts from upstream's release branch, with the previous band's dnvlf commits cherry-picked on top. A commit that no longer applies cleanly is the moment to ask whether it is still needed.

## Principle 6: Windows is the referee

- "It builds" catches the loud breakages. Comparing the output with a Windows build catches the silent ones: a resource renamed, a reference dropped, a BAML file missing.
- A difference from Windows counts as a bug, even when the Linux output works.

## Principle 7: Test in public what can be public

- The public test suite uses open-source projects that dnvlf can clone freely: old-format WPF, resx with images, `packages.config`, licx.
- Private projects, such as the EZMetrology solutions dnvlf was first built for, are tested privately and never cloned by public CI.
- Every new kind of project that breaks earns a place in the suite.

## Principle 8: Let the robot notice

- Scheduled CI watches for new upstream release branches and SDK versions.
- It replays the dnvlf commits onto them, runs `install.sh` and runs the test suite.
- People step in only when a commit conflicts or a test fails.

## Principle 9: Give back what's generic

- A fix that is simply a bug fix (the facade glob that sweeps up every DLL, the missing trailing slash) goes upstream.
- An opt-in feature with a fair chance of acceptance (the XAML compiler skipping native DLLs, packages.config restore on .NET MSBuild) can be offered upstream too.
- Every patch upstream accepts is one less to carry.

## Principle 10: Keep every license

- dnvlf is GPL v3, and each fork keeps its upstream license beside it: `LICENSE-MIT.TXT` for msbuild, wpf and sdk, `LICENSE-APACHE.txt` for NuGet.
- Upstream's notices travel with upstream's code.
