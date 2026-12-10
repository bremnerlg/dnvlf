# .NET Vendor Lock-In Free (dnvlf)

> **Plug and play WPF for Linux.**

The goal of dnvlf is that developing a WPF application on Linux is as easy as developing it on Windows. The same, unmodified project compiles on both, and gives the same build output and the same runtime behaviour on both.

Welcome! This project exists to solve the problem of not being able to work on a .NET application without resource-intensive virtualization or running Windows natively. dnvlf is meant as a way to natively develop, run, test, and debug [WPF](https://github.com/dotnet/wpf) applications as you would on windows, except of course, on Linux. This serves to promote the freedom of the developer and ease up the grip of the Vendor Lock-In caused by WPF applications. It is the creator's honest belief that nobody should have to suffer through the nightmare of using Windows 11 and VS as a native development environment against their will.

The ultimate goal of this project is such that a Linux user should be able to natively develop, compile, run, and test a .NET application exactly as they would on Windows, except with the tools and system of their choice. For now however, the main focus is getting WPF applications to play nice with Linux.

You'll likely notice that the organization of this repo seems rather... empty. This is because rather than having a large monolithic repo like [dotnet](https://github.com/dotnet/dotnet), this project is script based, simply relying on an `install.sh` to pull the relevant repos for the building of this toolchain.

## Quick start

You need Arch Linux or Debian, or a distribution based on either, with `git` and `bash`.

```sh
git clone https://github.com/bremnerlg/dnvlf.git
cd dnvlf
./install-deps.sh
./install.sh
```

`install-deps.sh` installs the system packages with `sudo`, including a Vulkan driver when you have none. `install.sh` runs as your own user.

Make sure `~/.local/bin` is on your `PATH`, then build your project the same way you would on Windows:

```sh
dnvlf build MyApp.sln
```

## Usage

`dnvlf` works like `dotnet`, and `msbvlf` works like `msbuild.exe`. Write switches with `-` instead of `/`:

```sh
msbvlf MyApp.csproj -restore -p:Configuration=Release -m
```

Projects that use `packages.config` restore on their own, just as in Visual Studio. If your projects use packages from another repository's `packages` folder, restore that repository first, as you would on Windows:

```sh
dnvlf restore ../OtherRepo/OtherRepo.sln
dnvlf build MyApp.sln
```

On Windows, Visual Studio lets builds find assemblies in its own folders, such as `Microsoft.mshtml` in `Common7\IDE\PublicAssemblies`, and copies them to the output when a referenced library depends on them. When a build here needs one of those, it warns `DNVLF0002` with the assembly's name. Copy the file from a Windows machine with Visual Studio into `~/.local/share/dnvlf/assembly-folders/` and the build finds and copies it as Windows does.

The [MSBuild VLF README](https://github.com/bremnerlg/msbuild/blob/dnvlf/10.0.4xx/README.md) lists what it does differently from stock MSBuild.

### Run

`dnvlf run` starts a WPF `.exe` unchanged, on .NET with [LibreWPF](https://github.com/wieslawsoltes/wpf) as the WPF implementation:

```sh
dnvlf run MyApp.exe
```

The window opens through X11, which on a Wayland desktop means XWayland. `DNVLF_WAYLAND=1 dnvlf run MyApp.exe` makes it a native Wayland window instead. `dnvlf desktop-entry MyApp.exe` adds the app to your application menu.

The folder of the exe is never written to. What the run needs goes into `~/.cache/dnvlf/`, including `<app>/missing.log`, which lists the assemblies and native libraries the app asked for and could not get.

`dnvlf run` needs GLFW, Vulkan with a driver for your graphics card, fontconfig and ICU. `install-deps.sh` installs them. On another distribution, install the equivalents of the package lists at the top of `install-deps.sh`.

## How it works

The installer fetches a stock .NET SDK, builds patched versions of MSBuild, the WPF XAML compiler and NuGet's restore tasks, and lays them over a copy of the SDK in `~/.dotnet-dnvlf`. Your own `dotnet` installation is left alone.

| Fork | What it is |
|---|---|
| [MSBuild VLF](https://github.com/bremnerlg/msbuild/tree/dnvlf/10.0.4xx) | The build engine and the .NET Framework targets |
| [WPF VLF](https://github.com/bremnerlg/wpf/tree/dnvlf/10.0.4xx) | The XAML compiler |
| [NuGet VLF](https://github.com/bremnerlg/NuGet.Client/tree/dnvlf/10.0.4xx) | `packages.config` restore |
| [.NET SDK VLF](https://github.com/bremnerlg/sdk/tree/dnvlf/10.0.4xx) | The .NET SDK |

Every .NET SDK band, such as 10.0.4xx, has its own branch in each fork, and [`bands.tsv`](bands.tsv) lists them. The columns `librewpf_version` and `librewinforms_version` are the LibreWPF and LibreWinForms releases that `dnvlf run` uses for that band. To update, `git pull` and run `./install.sh` again.

## Configuration

`install.sh` reads these environment variables:

| Variable | Default | Meaning |
|---|---|---|
| `DNVLF_BAND` | newest band | Which row of `bands.tsv` to install |
| `DNVLF_FORK_BASE` | `https://github.com/bremnerlg` | Where the forks are cloned from |
| `DNVLF_STOCK_DOTNET` | `~/.dotnet` | The stock SDK to copy |
| `DNVLF_PREFIX` | `~/.dotnet-dnvlf` | Where the VLF SDK goes |
| `DNVLF_BIN` | `~/.local/bin` | Where `dnvlf` and `msbvlf` go |
| `DNVLF_ASSEMBLY_FOLDER` | `~/.local/share/dnvlf/assembly-folders` | The folder builds search for assemblies that Visual Studio supplies on Windows; reinstalling keeps it |

## Contributing

Read [CONTRIBUTING.md](CONTRIBUTING.md) before sending a change. [design.md](design.md) describes the larger plan.

## License

GPL v3, see [LICENSE](LICENSE). Each fork also keeps its upstream license: MIT for msbuild, wpf and sdk, Apache 2.0 for NuGet.
