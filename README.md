# .NET Vendor Lock Free (dnvlf)

dnvlf builds Windows .NET projects on Linux, unchanged, with the same result MSBuild gives on Windows. It starts with old-format .NET Framework WPF applications, the case Microsoft's Linux toolchain doesn't cover. The design, including the work to run those applications natively on Linux, is in [design.md](design.md).

This repository ties the forks together. Each SDK band has one branch, `dnvlf/<band>`, in every fork; `bands.tsv` lists the bands, the SDK version of each and the branches to build.

| Fork (branch of the band 10.0.4xx) | dnvlf title |
|---|---|
| [bremnerlg/msbuild](https://github.com/bremnerlg/msbuild/tree/dnvlf/10.0.4xx) | MSBuild VLF |
| [bremnerlg/wpf](https://github.com/bremnerlg/wpf/tree/dnvlf/10.0.4xx) | WPF VLF |
| [bremnerlg/NuGet.Client](https://github.com/bremnerlg/NuGet.Client/tree/dnvlf/10.0.4xx) | NuGet VLF |
| [bremnerlg/sdk](https://github.com/bremnerlg/sdk/tree/dnvlf/10.0.4xx) | .NET SDK VLF |

## Installation

Requirements: a Linux distribution that runs the .NET SDK, plus `git`, `curl` and `bash`. ICU (`libicu`) is optional: without it, .NET runs in invariant globalization mode.

```sh
git clone https://github.com/bremnerlg/dnvlf.git
cd dnvlf
./install.sh
```

`install.sh` does the following:

1. Reads the band from `bands.tsv` (the last row, or the one named by `DNVLF_BAND`) and installs that band's stock .NET SDK, 10.0.404 for the band 10.0.4xx, in `~/.dotnet`, if it isn't there already.
2. Clones the band's branches of the `msbuild`, `wpf` and `nuget` forks into `.build/<band>/`.
3. Builds MSBuild VLF, the WPF VLF XAML compiler and the NuGet VLF restore tasks from them.
4. Downloads the .NET Framework 4.7.2 reference assemblies and `System.Resources.Extensions` from NuGet, plus the .NET packages that license providers need (`System.Security.Permissions`, `System.Drawing.Common`, `System.Windows.Extensions`).
5. Assembles the VLF SDK in `~/.dotnet-dnvlf`: a copy of the stock SDK with all of the above laid over it.
6. Installs the `msbvlf` and `dnvlf` commands in `~/.local/bin`.

The stock SDK in `~/.dotnet` is never modified, so `dotnet` keeps working as before. Running `./install.sh` again after `git pull` rebuilds the VLF SDK.

Environment variables: `DNVLF_BAND` (the band), `DNVLF_FORK_BASE` (where the forks are cloned from), `DNVLF_STOCK_DOTNET` (the stock SDK), `DNVLF_PREFIX` (the VLF SDK) and `DNVLF_BIN` (the commands).

The principles that keep the patch set small are in [CONTRIBUTING.md](CONTRIBUTING.md).

`~/.local/bin` has to be on `PATH`. Check the installation with:

```sh
msbvlf -version
```

## Usage

- `msbvlf` takes the same arguments as `msbuild.exe` on Windows, written with `-` or `--` instead of `/`. The [MSBuild VLF README](https://github.com/bremnerlg/msbuild/blob/dnvlf/10.0.4xx/README.md#usage) covers the syntax and the differences from stock MSBuild.
- `dnvlf` takes the same arguments as `dotnet`.

```sh
msbvlf MyApp/MyApp.csproj -restore -p:Configuration=Debug -m -v:minimal
dnvlf build MyApp/MyApp.csproj
```

Projects that use `packages.config` are restored automatically, as Visual Studio restores them on Windows. Packages go to the `packages` folder next to the solution being restored, so a solution whose projects point at another repository's `packages` folder needs that repository's solution restored too, exactly as on Windows:

```sh
dnvlf restore ../OtherRepo/OtherRepo.sln
dnvlf build MyApp.sln
```

## License

dnvlf and its forks are released under the GNU General Public License, version 3 ([LICENSE](LICENSE)). Each fork keeps its upstream license: MIT as `LICENSE-MIT.TXT` (msbuild, wpf, sdk), Apache 2.0 as `LICENSE-APACHE.txt` (NuGet.Client).
