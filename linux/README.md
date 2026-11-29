# RHI for Linux (`rhi`)

A command-line port of RHI's install core for Steam games running under Proton on Linux:
**ReShade (add-on build) + RenoDX**, or **ReShade + Luma**, put into the game folder the same way RHI does on Windows.

Two front ends share one core:

| Project | What it is |
|---|---|
| `RHI.Linux.Core` | RHI's install logic plus the Linux shims, Steam scanner and ReShade deployer (library) |
| `RHI.Linux` | `rhi`, the command line |
| `RHI.Linux.Gui` | `rhi-gui`, a desktop app (Avalonia): game list, details, install / remove / update buttons |
| `RHI.Linux.Tests` | xUnit tests |

It doesn't fork RHI's logic. `RHI.Linux.Core.csproj` compiles RHI's own portable services straight from
`../RenoDXCommander` (linked files): `ManifestService`, `RenoDXDbService`, `WikiService`, `ModInstallService`,
`LumaService`, `ReShadeUpdateService`, `GraphicsApiDetector`, `PeHeaderService`, `GameDetectionService`
(engine detection + name matching), `RenoDxZipPackage`, `GitHubETagCache` and helpers. Merging upstream RHI
brings their fixes along. The Windows-only parts they depend on are small shims in `RHI.Linux.Core/Shims/`.

## Build and test

Needs the .NET SDK 8 or newer (it runs on a newer runtime too: `RollForward=Major`).

```fish
sudo pacman -S --needed dotnet-sdk-8.0 7zip # CachyOS / Arch (7zip only needed for .7z Luma archives)
cd ~/Projects/rhi-linux
dotnet test linux/RHI.Linux.Tests/RHI.Linux.Tests.csproj
dotnet publish linux/RHI.Linux/RHI.Linux.csproj -c Release -o ~/.local/share/rhi-linux
ln -sf ~/.local/share/rhi-linux/rhi ~/.local/bin/rhi

dotnet run --project linux/RHI.Linux.Gui                 # the desktop app
dotnet publish linux/RHI.Linux.Gui/RHI.Linux.Gui.csproj -c Release -o ~/.local/share/rhi-linux-gui
```

## The desktop app

`rhi-gui` shows your Steam games on the left (search, and a switch for native Linux games) and the selected
game's details on the right: engine, API, bitness, Proton, a warning when the Proton build hides HDR, what
RHI installed, buttons for ReShade + RenoDX / ReShade + Luma / ReShade only / Remove, and the launch option
with a Copy button. Refresh re-reads Steam and the mod lists; Update all updates everything RHI installed.
Progress and results go to the log at the bottom. It uses the same records as `rhi`, so both can be used.

## Use

```fish
rhi scan                      # Steam games: engine, API, bitness, matching RenoDX mod, what's installed
rhi scan --luma               # also look for Luma mods
rhi info "elden ring"         # details + the launch option for one game
rhi install 1245620 --dry-run # what would be installed
rhi install "elden ring"      # ReShade + RenoDX
rhi install "game" --luma     # ReShade + Luma instead
rhi uninstall "elden ring"    # remove what rhi installed (sentinel restore of any backed-up DLL)
rhi update                    # newer ReShade / RenoDX addons / Luma builds for everything rhi installed
```

`<game>` is a Steam app id, the name, or a unique part of it. Steam libraries come from
`libraryfolders.vdf`; `/mnt/Games` is scanned too when it exists, and `--library <dir>` (or
`RHI_STEAM_LIBRARIES=a:b`) adds more.

After an install, add the printed launch option in Steam (game › Properties › Launch Options), e.g.

```
PROTON_ENABLE_WAYLAND=1 PROTON_ENABLE_HDR=1 WINEDLLOVERRIDES="dxgi=n,b" %command%
```

The override makes Proton load ReShade from the game folder instead of its own builtin DLL; the two
`PROTON_` variables let the game see HDR (they're spelled out because variables set in a shell config
usually don't reach Steam). Then turn HDR on for the monitor in KDE and in the game; ReShade's menu is on Home.

**HDR needs GE-Proton or Proton-CachyOS.** With Valve's builds (Proton Experimental, the default) games
typically say "hardware does not support HDR". `rhi info` / `rhi install` read the game's Proton from
Steam's `config/config.vdf` and warn about this. Steam saves that file when it closes, so a just-made
change may not show yet.

## What it does per game

1. Finds the exe folder (Unreal: `Binaries/Win64`; Unity: next to `UnityPlayer.dll`) and the game exe.
2. Reads bitness and graphics APIs from the PE header and import table (RHI's detectors). Manifest
   `graphicsApiOverrides`, `thirtyTwoBitGames` / `sixtyFourBitGames` apply; `--api` overrides.
3. ReShade name per API, same rule as RHI: DX10/11/12 → `dxgi.dll`, DX9 → `d3d9.dll`, DX8 → `d3d8.dll`,
   OpenGL only → `opengl32.dll`. `ReShade64.dll` / `ReShade32.dll` from reshade.me's add-on installer,
   staged in `~/.local/share/RHI/reshade/`.
4. RHI's `.original` sentinel rules: a 0-byte `<dll>.original` marks a file rhi placed; a DLL that isn't
   ReShade is never overwritten unless `--force` (then it's kept as `<dll>.original` and restored on uninstall).
5. `ReShade.ini` from RHI's template when the game has none (an existing one is never changed).
6. RenoDX: RHI's database (default source; `--wiki` for the wiki), name matching with the manifest's
   `wikiNameOverrides` / `wikiUnlinks`, generic Unreal / Unity addon as fallback, `SnapshotUrl32` for 32-bit.
   Luma: wiki + release list, `lumaNameOverrides`; RenoDX and Luma replace each other unless the manifest's
   `lumaRenodxCompat` lists the game.

Data lives in `~/.local/share/RHI/` (`installed.json`, `luma_installed.json`, `linux_reshade.json`,
`downloads/`, `Logs/`), the same layout as `%LocalAppData%\RHI\` on Windows.

## Not ported (on purpose or not yet)

- Left out: NVIDIA profile / driver settings, RTX HDR, Auto HDR, DLDSR, Xbox / Game Pass, the overlay,
  DLSS swaps, OptiScaler, DXVK management, ReLimiter / Display Commander, frame-generation mods.
- Not yet: Vulkan-only games (need ReShade's Vulkan layer), ReShade shader packs (RenoDX / Luma don't need
  them), Source engine RenoDX mod, Engine.ini HDR keys, dgVoodoo2 for Luma, stores other than Steam,
  writing the launch option into Steam's `localconfig.vdf` (printed for now).
- A `reshade.ini` `AddonPath` written with Windows backslashes (`.\addons`) isn't resolved on Linux.
