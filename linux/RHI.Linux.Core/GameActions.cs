// GameActions.cs -- install / uninstall / update for one game, without any console or UI code.
// The rhi CLI prints the results; the GUI shows them in its log and status bar.

using RenoDXCommander.Models;
using RenoDXCommander.Services;
using RhiLinux.Install;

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
    public string LaunchOption => ProtonLaunch.HdrLaunchOption(new[] { Info.ReShadeDll });
}

public sealed class ActionResult
{
    public bool Ok { get; set; } = true;
    public string? Error { get; set; }
    public List<string> Lines { get; } = new();
    /// <summary>Launch option to set in Steam after an install.</summary>
    public string? LaunchOption { get; set; }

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
    public async Task<ActionResult> InstallAsync(InstallPlan plan, bool force, IProgress<(string message, double percent)>? progress)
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
            var record = await _ctx.Mods.InstallAsync(plan.Mod, info.InstallPath, progress, game.Name, "Steam").ConfigureAwait(false);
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
            var record = await _ctx.Luma.InstallAsync(plan.Luma, info.InstallPath, gameName: game.Name, progress: progress, store: "Steam")
                .ConfigureAwait(false);
            result.Lines.Add($"Installed Luma ({record.InstalledFiles.Count} files, build {record.InstalledBuildNumber})");
        }

        result.LaunchOption = ProtonLaunch.HdrLaunchOption(new[] { rs.DllName });
        return result;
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

        if (!state.Any) result.Lines.Add($"Nothing installed by RHI in {info.InstallPath}.");
        else result.Lines.Add("Remove the WINEDLLOVERRIDES part from the game's Steam launch options.");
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
