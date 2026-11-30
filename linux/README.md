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

`<game>` is the name, a unique part of it, a Steam app id, or the ID `rhi scan` shows
(`shortcut:3060399406`, `lutris:some-game`).

**Where games come from**
- Steam: every library in `libraryfolders.vdf` (`/mnt/Games` too when it exists; `--library <dir>` or
  `RHI_STEAM_LIBRARIES=a:b` add more). A library on a drive that isn't mounted is skipped.
- Non-Steam shortcuts ("Add a game"): `userdata/<account>/config/shortcuts.vdf`. They run through Proton only
  when a compatibility tool is set for them (shortcut › Properties › Compatibility); rhi warns when none is.
- Lutris Wine games: `~/.local/share/lutris/pga.db` and each game's YAML (Flatpak Lutris too). Lutris has no
  launch options box, so rhi tells you the DLL override to add in Configure › Runner options › DLL overrides.
- Faugus Launcher games: `~/.local/share/faugus-launcher/games.json` (older `~/.config` location and Flatpak too). A Steam shortcut Faugus made
  (`faugus-launcher --game <id>`) is listed once, as the Faugus game. The DLL override and HDR variables go in the
  game's Launch Arguments in Faugus, which apply from Faugus and from that shortcut.
- Games inside a launcher (Battle.net, Rockstar, EA app/Origin, Ubisoft Connect, Epic, GOG Galaxy, Amazon) that
  runs from Lutris or a Steam shortcut: rhi looks in the launcher's Wine prefix (`drive_c/Program Files…`) and
  lists each game by its folder name. The launcher itself isn't listed. The DLL override or launch option goes on
  the launcher's entry; it applies to every game started from it, and games without ReShade aren't affected.

After an install, add the printed launch option in Steam (game › Properties › Launch Options), e.g.

```
PROTON_ENABLE_WAYLAND=1 PROTON_ENABLE_HDR=1 WINEDLLOVERRIDES="dxgi=n,b" %command%
```

The override makes Wine load ReShade from the game folder instead of its own builtin DLL; the two
`PROTON_` variables let the game see HDR (they're spelled out because variables set in a shell config
usually don't reach Steam). Then turn HDR on for the monitor in KDE and in the game; ReShade's menu is on Home.

Proton already loads `dxgi.dll`, `d3d9.dll` and `d3d8.dll` from the game folder without the override (its own
DXVK uses the same names), so ReShade stays active as long as the file is there. To turn it off, use
`rhi uninstall`; taking the override out of the launch options isn't enough. The override is still needed for
`opengl32.dll` and in Lutris.

Installs also copy ReShade's standard shaders (crosire/reshade-shaders, slim) into `<game>/reshade-shaders`,
where RHI's ReShade.ini looks. They're downloaded once to `~/.local/share/RHI/shaders` and refreshed by
`rhi update` once a week. A `reshade-shaders` folder you made yourself is left alone; in one RHI made,
uninstall removes only the files RHI copied, so shaders you add there stay. `--no-shaders` (or the GUI tick)
skips them.

Some RenoDX mods only work with one DirectX version ("DX11 Only"). When the game can run another one, rhi
says so: set the game's renderer to that version before playing, or the mod won't load.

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
  them), Source engine RenoDX mod, Engine.ini HDR keys, dgVoodoo2 for Luma, Heroic and other launchers,
  writing the launch option into Steam's `localconfig.vdf` or the override into Lutris (printed for now).
- A `reshade.ini` `AddonPath` written with Windows backslashes (`.\addons`) isn't resolved on Linux.
