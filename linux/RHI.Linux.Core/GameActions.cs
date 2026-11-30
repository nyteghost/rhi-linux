// GameActions.cs -- install / uninstall / update for one game, without any console or UI code.
// The rhi CLI prints the results; the GUI shows them in its log and status bar.

using RenoDXCommander.Models;
using RenoDXCommander.Services;
using RhiLinux.Install;
using RhiLinux.Steam;

namespace RhiLinux.Core;

public enum InstallKind { RenoDx, Luma, ReShadeOnly }

/// <summary>What an install would do, worked out before anything is written. Problem is set when it can't go ahead.</summary>
public sealed class InstallPlan
{
    public required GameInfo Info { get; init; }
    public InstallKind Kind { get; init; }
    /// <summary>RenoDX mod with the snapshot URL for the game's bitness.</summary>
    public GameMod? Mod { get; init; }
    public LumaMod? Luma { get; init; }
    public string? Problem { get; init; }
    public List<string> Notes { get; } = new();

    public bool CanInstall => Problem == null;
    public LaunchSetup Launch => GameActions.LaunchSetupFor(Info.Game, Info.ReShadeDll);
    public string LaunchOption => Launch.Value;
}

/// <summary>How to make the game load ReShade: what to set, the value to copy, and where it goes.</summary>
public sealed record LaunchSetup(string Title, string Value, string Help);

public sealed class ActionResult
{
    public bool Ok { get; set; } = true;
    public string? Error { get; set; }
    public List<string> Lines { get; } = new();
    /// <summary>What to set after an install (Steam launch option, or Lutris DLL override).</summary>
    public LaunchSetup? Launch { get; set; }
    public string? LaunchOption => Launch?.Value;

    public static ActionResult Failed(string error) => new() { Ok = false, Error = error };
}

/// <summary>What RHI has installed in a game folder.</summary>
public sealed record InstalledState(ReShadeRecord? ReShade, InstalledModRecord? RenoDx, LumaInstalledRecord? Luma)
{
    public bool Any => ReShade != null || RenoDx != null || Luma != null;
}

public sealed class GameActions
{
    private readonly RhiContext _ctx;

    public GameActions(RhiContext ctx) => _ctx = ctx;

    /// <summary>Short label for a matched mod: "Generic UE", "Silent Hill f", "X (Nexus)".</summary>
    public static string DescribeMod(GameMod mod)
    {
        if (mod.IsGenericUnreal) return "Generic UE";
        if (mod.IsGenericUnity) return "Generic Unity";
        if (mod.SnapshotUrl != null) return mod.Name;
        if (mod.NexusUrl != null) return $"{mod.Name} (Nexus)";
        if (mod.DiscordUrl != null) return $"{mod.Name} (Discord)";
        return $"{mod.Name} (no download)";
    }

    /// <summary>The launch setup for a game, by where it comes from.</summary>
    public static LaunchSetup LaunchSetupFor(LibraryGame game, string reShadeDll)
    {
        if (game.Launcher != null) return LauncherSetup(game, reShadeDll);
        var setup = BaseSetup(game, reShadeDll);
        return game.Source != GameSource.Lutris && ProtonLaunch.LoadsWithoutOverride(reShadeDll)
            ? setup with { Help = setup.Help + " Proton also loads ReShade without this while " + reShadeDll +
                                  " is in the game folder, so to turn it off, remove it with RHI." }
            : setup;
    }

    private static LaunchSetup BaseSetup(LibraryGame game, string reShadeDll)
    {
        var dlls = new[] { reShadeDll };
        return game.Source switch
        {
            GameSource.Faugus => new LaunchSetup(
                "Faugus launch arguments",
                FaugusArguments(dlls, game.LaunchArguments),
                "In Faugus: select the game > Edit, and replace Launch Arguments with this whole line. It already " +
                "includes what the game had there" +
                (string.IsNullOrWhiteSpace(game.LaunchArguments) ? "" : $" ({game.LaunchArguments})") + ". " +
                "They apply when you start it from Faugus and from a Steam shortcut Faugus made. HDR needs a GE-Proton " +
                "or Proton-CachyOS runner. Turn HDR on for the monitor in KDE and in the game, then press Home in game " +
                "for the ReShade menu."),
            GameSource.Lutris => new LaunchSetup(
                "Lutris DLL override",
                ProtonLaunch.DllOverrides(dlls).Replace(";", "  "),
                $"In Lutris: right-click the game > Configure > Runner options > DLL overrides, add " +
                $"{ProtonLaunch.OverrideKey(reShadeDll)} with the value n,b. For HDR on a GE-Proton / UMU runner, also add " +
                "PROTON_ENABLE_WAYLAND=1 and PROTON_ENABLE_HDR=1 under System options > Environment variables."),
            GameSource.SteamShortcut => new LaunchSetup(
                "Steam launch option",
                ProtonLaunch.HdrLaunchOption(dlls),
                "Paste it into the shortcut's Properties > Launch Options in Steam, after anything already there. " +
                "Turn HDR on for the monitor in KDE and in the game, then press Home in game for the ReShade menu."),
            _ => new LaunchSetup(
                "Steam launch option",
                ProtonLaunch.HdrLaunchOption(dlls),
                "Paste it into the game's Properties > General > Launch Options in Steam. Turn HDR on for the monitor " +
                "in KDE and in the game, then press Home in game for the ReShade menu."),
        };
    }

    /// <summary>
    /// A game started from a launcher (Battle.net, Rockstar…): the override goes on the launcher's entry, and the
    /// launcher passes it on to every game it starts. Games without ReShade's DLL in their folder aren't affected.
    /// </summary>
    private static LaunchSetup LauncherSetup(LibraryGame game, string reShadeDll)
    {
        var dlls = new[] { reShadeDll };
        const string shared = " It applies to every game started from the launcher; games without ReShade in their " +
                              "folder aren't affected. Restart the launcher after changing it.";
        if (game.Source == GameSource.Faugus)
            return new LaunchSetup(
                $"Faugus launch arguments (on {game.Launcher})",
                FaugusArguments(dlls, game.LaunchArguments),
                $"This game starts from {game.Launcher}, so set them there. In Faugus: select {game.Launcher} > Edit, " +
                "and replace Launch Arguments with this whole line (it includes what was there already)." + shared);
        return game.Source == GameSource.Lutris
            ? new LaunchSetup(
                $"Lutris DLL override (on {game.Launcher})",
                ProtonLaunch.DllOverrides(dlls).Replace(";", "  "),
                $"This game starts from {game.Launcher}, so set it there. In Lutris: right-click {game.Launcher} > " +
                $"Configure > Runner options > DLL overrides, add {ProtonLaunch.OverrideKey(reShadeDll)} with the value n,b. " +
                "For HDR on a GE-Proton / UMU runner, also add PROTON_ENABLE_WAYLAND=1 and PROTON_ENABLE_HDR=1 under " +
                "System options > Environment variables." + shared)
            : new LaunchSetup(
                $"Steam launch option (on {game.Launcher})",
                ProtonLaunch.HdrLaunchOption(dlls),
                $"This game starts from {game.Launcher}, so paste it into the {game.Launcher} shortcut's Properties > " +
                "Launch Options in Steam, after anything already there." + shared);
    }

    /// <summary>
    /// The whole Launch Arguments line for Faugus: RHI's variables first, then everything the game already had
    /// (wrapper programs such as a custom launcher script, other variables). Faugus reads KEY=VALUE words as
    /// environment variables and runs the rest in front of the game, so a wrapper must not be lost. An existing
    /// WINEDLLOVERRIDES is merged with RHI's; no %command% in Faugus.
    /// </summary>
    public static string FaugusArguments(IEnumerable<string> dlls, string? existing = null)
    {
        var overrides = new List<string>();
        foreach (var o in ProtonLaunch.DllOverrides(dlls).Split(';', StringSplitOptions.RemoveEmptyEntries)) overrides.Add(o);
        var ourKeys = new HashSet<string>(StringComparer.Ordinal) { "PROTON_ENABLE_WAYLAND", "PROTON_ENABLE_HDR", "WINEDLLOVERRIDES" };

        var rest = new List<string>();
        foreach (var token in SplitArguments(existing ?? ""))
        {
            var eq = token.IndexOf('=');
            var key = eq > 0 ? token[..eq] : null;
            if (key == null || !System.Text.RegularExpressions.Regex.IsMatch(key, "^[A-Za-z_][A-Za-z0-9_]*$") || !ourKeys.Contains(key))
            {
                rest.Add(token);
                continue;
            }
            if (key != "WINEDLLOVERRIDES") continue; // RHI sets these to 1 itself
            foreach (var o in token[(eq + 1)..].Trim('"', '\'').Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var dll = o.Split('=')[0];
                if (!overrides.Any(x => x.Split('=')[0].Equals(dll, StringComparison.OrdinalIgnoreCase))) overrides.Add(o);
            }
        }
        var line = $"PROTON_ENABLE_WAYLAND=1 PROTON_ENABLE_HDR=1 WINEDLLOVERRIDES=\"{string.Join(';', overrides)}\"";
        return rest.Count == 0 ? line : line + " " + string.Join(' ', rest);
    }

    /// <summary>Splits like a shell: spaces separate words, quotes keep spaces inside a word.</summary>
    internal static List<string> SplitArguments(string s) =>
        System.Text.RegularExpressions.Regex.Matches(s, @"(?:[^\s""']+|""[^""]*""|'[^']*')+")
            .Select(m => m.Value).ToList();

    /// <summary>What to do about the launch option / DLL override once ReShade is gone.</summary>
    public static string AfterUninstallNote(LibraryGame game) =>
        (game.Source switch
        {
            GameSource.Lutris => "The DLL override",
            GameSource.Faugus => "The WINEDLLOVERRIDES launch argument in Faugus",
            _ => "The WINEDLLOVERRIDES launch option",
        }) +
        " is harmless now (Wine falls back to its own DLL); remove it whenever you like.";

    /// <summary>
    /// For mods named "DX11 Only" and the like: a note when the game can also run another DirectX version, because
    /// the mod doesn't load there. Null when the names don't say or the game only has that API.
    /// </summary>
    public static string? ApiOnlyNote(GameInfo info, GameMod? mod)
    {
        if (mod?.Name == null) return null;
        var m = System.Text.RegularExpressions.Regex.Match(mod.Name, @"\bDX\s?(9|10|11|12)[\s-]*only\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        var needed = m.Groups[1].Value switch
        {
            "9" => GraphicsApiType.DirectX9,
            "10" => GraphicsApiType.DirectX10,
            "11" => GraphicsApiType.DirectX11,
            _ => GraphicsApiType.DirectX12,
        };
        var others = info.Apis.Where(a => a != needed && a is GraphicsApiType.DirectX9 or GraphicsApiType.DirectX10
                                                         or GraphicsApiType.DirectX11 or GraphicsApiType.DirectX12
                                                         or GraphicsApiType.Vulkan).ToList();
        if (others.Count == 0) return null;
        var dx = $"DirectX {m.Groups[1].Value}";
        return $"This mod only works with {dx}, and the game can also run {string.Join(" / ", others.Select(Label))}. " +
               $"Set the game's renderer to {dx} in its options before playing, or RenoDX won't load.";

        static string Label(GraphicsApiType a) => a switch
        {
            GraphicsApiType.DirectX9 => "DirectX 9",
            GraphicsApiType.DirectX10 => "DirectX 10",
            GraphicsApiType.DirectX11 => "DirectX 11",
            GraphicsApiType.DirectX12 => "DirectX 12",
            _ => "Vulkan",
        };
    }

    /// <summary>A warning about how Steam runs the game, or null when it's fine for HDR.</summary>
    public static string? ProtonWarning(LibraryGame game, CompatTool? tool)
    {
        if (game.Source is GameSource.Lutris or GameSource.Faugus) return null;
        if (game.Source == GameSource.SteamShortcut && !SteamShortcuts.RunsWindowsExe(game)) return null;
        if (game.Source == GameSource.SteamShortcut && (tool == null || !tool.IsGameSetting))
            return (game.Launcher != null ? $"The {game.Launcher} shortcut" : "This shortcut") +
                   " has no Proton set, so Steam would start the .exe directly and it won't run. In Steam: " +
                   "the shortcut's Properties > Compatibility > Force a specific tool, then pick GE-Proton or Proton-CachyOS.";
        if (tool?.NeedsHdrWarning == true)
            return $"This game runs with {tool.Describe}. With Valve's Proton builds games often say \"hardware does not " +
                   "support HDR\". Pick GE-Proton or Proton-CachyOS under its Properties > Compatibility in Steam.";
        return null;
    }

    /// <summary>Badge text for how the game runs: the Proton build, or the Lutris Wine build.</summary>
    public static string RunnerLabel(LibraryGame game, CompatTool? tool) => game.Source switch
    {
        GameSource.Lutris => game.WineVersion != null ? $"Lutris · {game.WineVersion}" : "Lutris · default Wine",
        GameSource.Faugus => game.WineVersion != null ? $"Faugus · {game.WineVersion}" : "Faugus · default runner",
        GameSource.SteamShortcut when !SteamShortcuts.RunsWindowsExe(game) => "Linux launcher",
        GameSource.SteamShortcut when tool == null || !tool.IsGameSetting => "No Proton set",
        _ => tool?.Label ?? "Proton unknown",
    };

    public InstalledState Installed(GameInfo info) => new(
        ReShadeDeployer.FindRecord(info.InstallPath),
        _ctx.Mods.FindRecord(info.Game.Name, info.InstallPath),
        LumaService.GetRecordByPath(info.InstallPath));

    /// <summary>Installed RenoDX addon version as RHI shows it ("26.1124.2216"), or null.</summary>
    public static string? RenoDxVersion(GameInfo info, InstalledModRecord record) =>
        AuxInstallService.ReadInstalledVersion(ModInstallService.GetAddonDeployPath(info.InstallPath), record.AddonFileName);

    // ── install ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Checks what can be installed. RenoDX needs ctx.LoadModsAsync() first, Luma ctx.LoadLumaAsync().
    /// </summary>
    public InstallPlan Plan(GameInfo info, InstallKind kind, bool force)
    {
        if (!info.HasWindowsExe)
            return Problem(info, kind, "No Windows .exe found. This looks like a native Linux build; ReShade and RenoDX need the " +
                                       "Proton version (Properties > Compatibility > force Proton, let it download, then try again).");
        if (ProtonLaunch.IsVulkanOnly(info.Apis) && !force)
            return Problem(info, kind, "This game renders with Vulkan. ReShade has to be loaded as a Vulkan layer there, which " +
                                       "RHI for Linux doesn't do yet. Override the API if the game also has a DirectX mode.");

        GameMod? mod = null;
        LumaMod? luma = null;
        if (kind == InstallKind.Luma)
        {
            luma = _ctx.MatchLuma(info);
            if (luma == null) return Problem(info, kind, "No Luma mod found for this game.");
            if (luma.DownloadUrl == null)
                return Problem(info, kind, $"Luma for {luma.Name} has no direct download{(luma.NexusUrl != null ? $" (Nexus: {luma.NexusUrl})" : "")}.");
            if (luma.RequiresDgVoodoo)
                return Problem(info, kind, $"Luma for {luma.Name} needs dgVoodoo2, which RHI for Linux doesn't install yet.");
        }
        else if (kind == InstallKind.RenoDx)
        {
            mod = _ctx.MatchRenoDx(info);
            if (mod == null)
                return Problem(info, kind, "No RenoDX mod for this game. Install ReShade only, or look for a Luma mod.");
            if (mod.SnapshotUrl == null)
            {
                var where = mod.NexusUrl ?? mod.DiscordUrl ?? mod.NameUrl;
                return Problem(info, kind, $"The RenoDX mod for {mod.Name} isn't a direct download{(where != null ? $": {where}" : "")}. " +
                                           $"Download it, put the .addon64/.addon32 in {info.InstallPath}, then install ReShade only.");
            }
            mod = RhiContext.ForBitness(mod, info.Is32Bit);
            if (info.Is32Bit && mod.SnapshotUrl!.EndsWith(".addon64", StringComparison.OrdinalIgnoreCase))
                return Problem(info, kind, $"{mod.Name} only has a 64-bit addon, and this game's exe is 32-bit.");
        }

        var plan = new InstallPlan { Info = info, Kind = kind, Mod = mod, Luma = luma };
        if (ApiOnlyNote(info, mod) is { } apiNote) plan.Notes.Add(apiNote);
        AddInstallWarnings(plan, kind == InstallKind.Luma ? "luma" : "renodx");
        return plan;
    }

    private static InstallPlan Problem(GameInfo info, InstallKind kind, string problem) =>
        new() { Info = info, Kind = kind, Problem = problem };

    private void AddInstallWarnings(InstallPlan plan, string component)
    {
        var warnings = _ctx.Manifest?.InstallWarnings;
        if (warnings == null || !warnings.TryGetValue(plan.Info.Game.Name, out var perComponent)) return;
        foreach (var (key, text) in perComponent)
            if (key.Equals(component, StringComparison.OrdinalIgnoreCase) || key.Equals("all", StringComparison.OrdinalIgnoreCase))
                plan.Notes.Add(text);
    }

    /// <summary>ReShade (staged and deployed) plus the planned RenoDX or Luma mod.</summary>
    public async Task<ActionResult> InstallAsync(InstallPlan plan, bool force, IProgress<(string message, double percent)>? progress,
        bool shaders = true)
    {
        if (!plan.CanInstall) return ActionResult.Failed(plan.Problem!);
        var info = plan.Info;
        var game = info.Game;
        var result = new ActionResult();

        // 1. ReShade staged
        if (!ReShadeDeployer.IsStaged(info.Is32Bit))
        {
            progress?.Report(("Downloading ReShade (add-on build) from reshade.me", 0));
            await _ctx.ReShade.EnsureLatestAsync(progress).ConfigureAwait(false);
            if (!ReShadeDeployer.IsStaged(info.Is32Bit))
                return ActionResult.Failed("Couldn't download ReShade. See the log: " + CrashReporter.LogPath);
        }

        // 2. ReShade into the game folder
        ReShadeRecord rs;
        try { rs = ReShadeDeployer.Deploy(game.Name, game.AppId, info.InstallPath, info.ReShadeDll, info.Is32Bit, force); }
        catch (ForeignDllException ex) { return ActionResult.Failed(ex.Message); }
        result.Lines.Add($"Installed ReShade {rs.Version} as {rs.DllName}{(rs.CreatedIni ? " (+ ReShade.ini)" : "")}");
        if (shaders) result.Lines.Add(await InstallShadersAsync(info.InstallPath, progress).ConfigureAwait(false));

        bool compat = _ctx.Manifest?.LumaRenodxCompat?.Contains(game.Name, StringComparer.OrdinalIgnoreCase) == true;

        // 3. RenoDX or Luma
        if (plan.Mod != null)
        {
            var existingLuma = LumaService.GetRecordByPath(info.InstallPath);
            if (existingLuma != null && !compat)
            {
                _ctx.Luma.Uninstall(existingLuma);
                result.Lines.Add("Removed Luma (RenoDX and Luma don't run together in this game).");
            }
            var old = _ctx.Mods.FindRecord(game.Name, info.InstallPath);
            var record = await _ctx.Mods.InstallAsync(plan.Mod, info.InstallPath, progress, game.Name, game.StoreName).ConfigureAwait(false);
            if (old != null)
            {
                record.EngineIniHdr = old.EngineIniHdr;
                record.EngineIniLut = old.EngineIniLut;
                _ctx.Mods.SaveRecordPublic(record);
            }
            var ver = RenoDxVersion(info, record);
            result.Lines.Add($"Installed RenoDX {record.AddonFileName}{(ver != null ? $" {ver}" : "")}");
        }
        else if (plan.Luma != null)
        {
            var existingRdx = _ctx.Mods.FindRecord(game.Name, info.InstallPath);
            if (existingRdx != null && !compat)
            {
                _ctx.Mods.Uninstall(existingRdx);
                result.Lines.Add("Removed RenoDX (RenoDX and Luma don't run together in this game).");
            }
            var record = await _ctx.Luma.InstallAsync(plan.Luma, info.InstallPath, gameName: game.Name, progress: progress, store: game.StoreName)
                .ConfigureAwait(false);
            result.Lines.Add($"Installed Luma ({record.InstalledFiles.Count} files, build {record.InstalledBuildNumber})");
        }

        result.Launch = LaunchSetupFor(game, rs.DllName);
        return result;
    }

    /// <summary>ReShade's standard shaders into the game folder. Never fails the install: ReShade works without them.</summary>
    private async Task<string> InstallShadersAsync(string installPath, IProgress<(string message, double percent)>? progress)
    {
        if (!ShaderStore.IsStaged && !await ShaderStore.DownloadAsync(_ctx.Http, progress).ConfigureAwait(false))
            return "Couldn't download ReShade's shaders (see the log); ReShade works without them.";
        try
        {
            return ShaderStore.Deploy(installPath) == ShaderDeployResult.Installed
                ? "Installed ReShade's standard shaders (reshade-shaders)"
                : "Kept your own reshade-shaders folder";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            CrashReporter.Log($"[GameActions.InstallShadersAsync] {ex.Message}");
            return $"Couldn't copy the shaders: {ex.Message}";
        }
    }

    // ── uninstall ──────────────────────────────────────────────────────────────

    /// <summary>Removes RenoDX, Luma and ReShade that RHI installed. purgeIni also deletes a ReShade.ini RHI created.</summary>
    public ActionResult Uninstall(GameInfo info, bool purgeIni)
    {
        var result = new ActionResult();
        var state = Installed(info);

        if (state.RenoDx != null)
        {
            _ctx.Mods.Uninstall(state.RenoDx);
            result.Lines.Add($"Removed RenoDX {state.RenoDx.AddonFileName}");
        }
        if (state.Luma != null)
        {
            _ctx.Luma.Uninstall(state.Luma);
            result.Lines.Add("Removed Luma");
        }
        if (state.ReShade != null)
        {
            ReShadeDeployer.Remove(state.ReShade, purgeIni);
            result.Lines.Add($"Removed ReShade ({state.ReShade.DllName}){(purgeIni && state.ReShade.CreatedIni ? " and ReShade.ini" : "")}");
            if (!purgeIni && state.ReShade.CreatedIni)
                result.Lines.Add("ReShade.ini kept (your ReShade settings).");
        }
        try
        {
            if (ShaderStore.Remove(info.InstallPath)) result.Lines.Add("Removed the shaders RHI installed (any you added are kept)");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            result.Lines.Add($"Couldn't remove the shaders: {ex.Message}");
        }

        if (!state.Any) result.Lines.Add($"Nothing installed by RHI in {info.InstallPath}.");
        else if (state.ReShade != null) result.Lines.Add(AfterUninstallNote(info.Game));
        return result;
    }

    // ── update ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// Newer ReShade (redeployed to every game RHI installed it in), RenoDX addons and Luma builds.
    /// checkOnly reports without downloading. Ok is false when anything failed.
    /// </summary>
    public async Task<ActionResult> UpdateAllAsync(bool checkOnly, IProgress<(string message, double percent)>? progress)
    {
        var result = new ActionResult();
        int problems = 0;

        // ReShade
        var staged = ReShadeUpdateService.GetStagedVersion();
        if (checkOnly)
        {
            var latest = await _ctx.ReShade.CheckLatestVersionAsync().ConfigureAwait(false);
            result.Lines.Add(latest == null ? "ReShade: couldn't reach reshade.me"
                : latest.Value.version == staged ? $"ReShade: {staged} is current"
                : $"ReShade: {latest.Value.version} available (staged: {staged ?? "none"})");
        }
        else
        {
            bool updated = await _ctx.ReShade.EnsureLatestAsync(progress).ConfigureAwait(false);
            var now = ReShadeUpdateService.GetStagedVersion();
            result.Lines.Add(updated ? $"ReShade: staged {now}" : $"ReShade: {now ?? "not staged (reshade.me unreachable?)"}");
            if (updated)
            {
                foreach (var (r, error) in ReShadeDeployer.RedeployAll())
                {
                    result.Lines.Add(error == null ? $"  {r.GameName}: ReShade {r.Version}" : $"  {r.GameName}: {error}");
                    if (error != null) problems++;
                }
            }
        }

        // Shaders: downloaded again once a week, then copied into the folders RHI made
        if (checkOnly)
            result.Lines.Add(ShaderStore.StagedAt is { } at ? $"Shaders: downloaded {at.ToLocalTime():d}" : "Shaders: not downloaded");
        else if (ShaderStore.IsStaged && ShaderStore.IsStale)
        {
            if (await ShaderStore.DownloadAsync(_ctx.Http, progress).ConfigureAwait(false))
            {
                int n = 0;
                foreach (var r in ReShadeDeployer.LoadAll().Where(r => ShaderStore.IsRhiManaged(r.InstallPath)))
                {
                    try { ShaderStore.Deploy(r.InstallPath); n++; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        result.Lines.Add($"  Shaders {r.GameName}: {ex.Message}");
                        problems++;
                    }
                }
                result.Lines.Add($"Shaders: refreshed, updated in {n} game(s)");
            }
            else result.Lines.Add("Shaders: couldn't refresh (see the log)");
        }
        else if (ShaderStore.IsStaged) result.Lines.Add("Shaders: current");

        // RenoDX
        foreach (var r in _ctx.Mods.LoadAll())
        {
            if (!Directory.Exists(r.InstallPath)) continue;
            if (r.SnapshotUrl == null) { result.Lines.Add($"RenoDX {r.GameName}: installed by hand, not checked"); continue; }
            bool has;
            try { has = await _ctx.Mods.CheckForUpdateAsync(r).ConfigureAwait(false); }
            catch (HttpRequestException ex) { result.Lines.Add($"RenoDX {r.GameName}: check failed ({ex.Message})"); problems++; continue; }
            if (!has) { result.Lines.Add($"RenoDX {r.GameName}: up to date"); continue; }
            if (checkOnly) { result.Lines.Add($"RenoDX {r.GameName}: update available"); continue; }
            try
            {
                var mod = new GameMod { Name = r.GameName, SnapshotUrl = r.SnapshotUrl };
                var rec = await _ctx.Mods.InstallAsync(mod, r.InstallPath, progress, r.GameName, r.Store).ConfigureAwait(false);
                rec.EngineIniHdr = r.EngineIniHdr;
                rec.EngineIniLut = r.EngineIniLut;
                _ctx.Mods.SaveRecordPublic(rec);
                result.Lines.Add($"RenoDX {r.GameName}: updated {rec.AddonFileName}");
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                result.Lines.Add($"RenoDX {r.GameName}: update failed — {ex.Message}");
                problems++;
            }
        }

        // Luma
        foreach (var r in LumaService.GetAllRecords())
        {
            if (!Directory.Exists(r.InstallPath)) continue;
            bool has = await _ctx.Luma.CheckForUpdateAsync(r).ConfigureAwait(false);
            if (!has) { result.Lines.Add($"Luma {r.GameName}: up to date (build {r.InstalledBuildNumber})"); continue; }
            if (checkOnly || r.DownloadUrl == null) { result.Lines.Add($"Luma {r.GameName}: update available"); continue; }
            try
            {
                var mod = new LumaMod { Name = r.GameName, DownloadUrl = r.DownloadUrl };
                var rec = await _ctx.Luma.InstallAsync(mod, r.InstallPath, gameName: r.GameName, progress: progress, store: r.Store)
                    .ConfigureAwait(false);
                result.Lines.Add($"Luma {r.GameName}: updated to build {rec.InstalledBuildNumber}");
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                result.Lines.Add($"Luma {r.GameName}: update failed — {ex.Message}");
                problems++;
            }
        }

        result.Ok = problems == 0;
        if (!result.Ok) result.Error = $"{problems} update(s) failed";
        return result;
    }
}
