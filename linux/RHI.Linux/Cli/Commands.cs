// Commands.cs -- scan / info / install / uninstall / update.

using System.Text.Json;
using RenoDXCommander.Models;
using RenoDXCommander.Services;
using RhiLinux.Install;
using RhiLinux.Steam;

namespace RhiLinux.Cli;

public sealed class CliOptions
{
    public List<string> Libraries { get; } = new();
    public string? SteamDir { get; set; }
    public bool Verbose { get; set; }
    public bool Json { get; set; }
    public bool All { get; set; }
    public bool Luma { get; set; }
    public bool ReShadeOnly { get; set; }
    public bool Force { get; set; }
    public bool DryRun { get; set; }
    public bool Purge { get; set; }
    public bool CheckOnly { get; set; }
    public bool UseWiki { get; set; }
    public string? Api { get; set; }
    public List<string> Positional { get; } = new();
}

// Synchronous progress printer (Progress<T> posts to the thread pool and reorders lines).
// One interface covers both RHI signatures: IProgress<(string message, double percent)> and
// IProgress<(string msg, double pct)> are the same type (tuple element names don't count).
internal sealed class ConsoleProgress : IProgress<(string message, double percent)>
{
    private string _last = "";
    public void Report((string message, double percent) value) => Write(value.message);

    private void Write(string message)
    {
        // Download progress repeats with a changing KB count: print each stage once
        var stage = new string(message.TakeWhile(c => !char.IsDigit(c)).ToArray()).TrimEnd('.', ' ');
        if (stage == _last) return;
        _last = stage;
        Console.Error.WriteLine($"  {message}");
    }
}

public static class Commands
{
    // ── scan ───────────────────────────────────────────────────────────────────

    public static async Task<int> ScanAsync(RhiContext ctx, CliOptions o)
    {
        await ctx.LoadManifestAsync();
        await ctx.LoadModsAsync(o.UseWiki);
        if (o.Luma) await ctx.LoadLumaAsync();

        var games = ctx.ScanGames();
        var infos = new GameInfo[games.Count];
        Parallel.For(0, games.Count, new ParallelOptions { MaxDegreeOfParallelism = 4 },
            i => infos[i] = ctx.SafeAnalyze(games[i]));

        var rows = infos.Where(i => o.All || i.HasWindowsExe).Select(i => new ScanRow(ctx, i, o.Luma)).ToList();

        if (o.Json)
        {
            Console.WriteLine(JsonSerializer.Serialize(rows.Select(r => r.ToJson()), new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }

        var libs = GameDetectionService.LinuxSteamScanner!.FindLibraries();
        Console.WriteLine($"Steam libraries: {string.Join(", ", libs)}");
        Console.WriteLine($"Mods: {ctx.AllMods.Count} from {ctx.ModSource}{(o.Luma ? $", {ctx.LumaMods.Count} Luma" : "")}");
        Console.WriteLine();

        var table = new List<string[]> { new[] { "APPID", "GAME", "ENGINE", "API", "BIT", o.Luma ? "MOD / LUMA" : "MOD", "INSTALLED" } };
        table.AddRange(rows.Select(r => new[]
        {
            r.Info.Game.AppId.ToString(), Trim(r.Info.Game.Name, 38), r.Info.EngineLabel,
            r.Info.HasWindowsExe ? r.Info.ApiLabel : "no .exe", r.Info.HasWindowsExe ? (r.Info.Is32Bit ? "32" : "64") : "-",
            Trim(r.ModLabel, 34), r.InstalledLabel,
        }));
        PrintTable(table);

        int hidden = infos.Length - rows.Count;
        if (hidden > 0) Console.WriteLine($"\n{hidden} game(s) without a Windows .exe hidden (native Linux builds?). Use --all to list them.");
        return 0;
    }

    private sealed class ScanRow
    {
        public GameInfo Info { get; }
        public GameMod? Mod { get; }
        public LumaMod? LumaMod { get; }
        public ReShadeRecord? ReShade { get; }
        public InstalledModRecord? RenoDx { get; }
        public LumaInstalledRecord? LumaRecord { get; }

        public ScanRow(RhiContext ctx, GameInfo info, bool luma)
        {
            Info = info;
            Mod = info.HasWindowsExe ? ctx.MatchRenoDx(info) : null;
            LumaMod = luma && info.HasWindowsExe ? ctx.MatchLuma(info) : null;
            ReShade = ReShadeDeployer.FindRecord(info.InstallPath);
            RenoDx = ctx.Mods.FindRecord(info.Game.Name, info.InstallPath);
            LumaRecord = LumaService.GetRecordByPath(info.InstallPath);
        }

        public string ModLabel
        {
            get
            {
                var mod = Mod == null ? "-" : DescribeMod(Mod);
                return LumaMod != null ? $"{mod} / Luma" : mod;
            }
        }

        public string InstalledLabel
        {
            get
            {
                var parts = new List<string>();
                if (ReShade != null) parts.Add($"ReShade({ProtonLaunch.OverrideKey(ReShade.DllName)})");
                if (RenoDx != null) parts.Add("RenoDX");
                if (LumaRecord != null) parts.Add("Luma");
                return parts.Count == 0 ? "" : string.Join(" + ", parts);
            }
        }

        public object ToJson() => new
        {
            appId = Info.Game.AppId,
            name = Info.Game.Name,
            root = Info.Game.RootPath,
            installPath = Info.InstallPath,
            engine = Info.Engine.ToString(),
            exe = Info.ExePath,
            is32Bit = Info.Is32Bit,
            apis = Info.Apis.Select(a => a.ToString()).ToArray(),
            reshadeDll = Info.ReShadeDll,
            mod = Mod?.Name,
            modGeneric = Mod != null && (Mod.IsGenericUnreal || Mod.IsGenericUnity),
            modUrl = Mod?.SnapshotUrl,
            luma = LumaMod?.Name,
            installed = new { reshade = ReShade?.DllName, renodx = RenoDx?.AddonFileName, luma = LumaRecord != null },
        };
    }

    internal static string DescribeMod(GameMod mod)
    {
        if (mod.IsGenericUnreal) return "Generic UE";
        if (mod.IsGenericUnity) return "Generic Unity";
        if (mod.SnapshotUrl != null) return mod.Name;
        if (mod.NexusUrl != null) return $"{mod.Name} (Nexus)";
        if (mod.DiscordUrl != null) return $"{mod.Name} (Discord)";
        return $"{mod.Name} (no download)";
    }

    // ── info ───────────────────────────────────────────────────────────────────

    public static async Task<int> InfoAsync(RhiContext ctx, CliOptions o)
    {
        await ctx.LoadManifestAsync();
        await ctx.LoadModsAsync(o.UseWiki);
        if (o.Luma) await ctx.LoadLumaAsync();
        var game = ResolveOrExplain(ctx, o);
        if (game == null) return 2;

        var info = ctx.Analyze(game, o.Api);
        var mod = ctx.MatchRenoDx(info);
        Console.WriteLine($"{game.Name}  (Steam {game.AppId})");
        Console.WriteLine($"  Folder:     {game.RootPath}");
        Console.WriteLine($"  Exe folder: {info.InstallPath}");
        Console.WriteLine($"  Exe:        {info.ExePath ?? "none found (native Linux build?)"}");
        Console.WriteLine($"  Engine:     {info.EngineLabel}");
        Console.WriteLine($"  API:        {info.ApiLabel}   Bitness: {(info.Is32Bit ? "32-bit" : "64-bit")}");
        Console.WriteLine($"  ReShade as: {info.ReShadeDll}");
        Console.WriteLine($"  RenoDX:     {(mod == null ? "none" : DescribeMod(mod))}{(mod?.SnapshotUrl != null ? $"  {RhiContext.ForBitness(mod, info.Is32Bit).SnapshotUrl}" : "")}");
        if (mod?.Notes is { Length: > 0 } notes) Console.WriteLine($"  Notes:      {notes}");
        if (mod?.NexusUrl != null) Console.WriteLine($"  Nexus:      {mod.NexusUrl}");
        if (o.Luma)
        {
            var luma = ctx.MatchLuma(info);
            Console.WriteLine($"  Luma:       {(luma == null ? "none" : $"{luma.Name} by {luma.Author}")}");
        }
        PrintInstalled(ctx, info);
        var tool = CompatToolFor(game);
        if (tool != null)
            Console.WriteLine($"  Proton:     {tool.Describe}");
        Console.WriteLine($"  Launch:     {ProtonLaunch.HdrLaunchOption(new[] { info.ReShadeDll })}");
        if (tool?.NeedsHdrWarning == true) PrintProtonWarning(tool);
        return 0;
    }

    private static void PrintInstalled(RhiContext ctx, GameInfo info)
    {
        var rs = ReShadeDeployer.FindRecord(info.InstallPath);
        var rdx = ctx.Mods.FindRecord(info.Game.Name, info.InstallPath);
        var luma = LumaService.GetRecordByPath(info.InstallPath);
        if (rs == null && rdx == null && luma == null) { Console.WriteLine("  Installed:  nothing by RHI"); return; }
        if (rs != null) Console.WriteLine($"  Installed:  ReShade {rs.Version} as {rs.DllName}");
        if (rdx != null) Console.WriteLine($"              RenoDX {rdx.AddonFileName} {AuxInstallService.ReadInstalledVersion(ModInstallService.GetAddonDeployPath(info.InstallPath), rdx.AddonFileName)}");
        if (luma != null) Console.WriteLine($"              Luma ({luma.GameName}) build {luma.InstalledBuildNumber}");
    }

    // ── install ────────────────────────────────────────────────────────────────

    public static async Task<int> InstallAsync(RhiContext ctx, CliOptions o)
    {
        await ctx.LoadManifestAsync();
        if (!o.ReShadeOnly && !o.Luma) await ctx.LoadModsAsync(o.UseWiki);
        if (o.Luma) await ctx.LoadLumaAsync();

        var game = ResolveOrExplain(ctx, o);
        if (game == null) return 2;
        var info = ctx.Analyze(game, o.Api);

        Console.WriteLine($"{game.Name}: {info.EngineLabel}, {info.ApiLabel}, {(info.Is32Bit ? "32" : "64")}-bit");
        Console.WriteLine($"  Exe folder: {info.InstallPath}");

        if (!info.HasWindowsExe)
            return Fail("No Windows .exe found. This looks like a native Linux build; ReShade/RenoDX need the Proton version " +
                        "(Properties > Compatibility > force Proton, let it download, then run install again).");
        if (ProtonLaunch.IsVulkanOnly(info.Apis) && !o.Force)
            return Fail("This game renders with Vulkan. ReShade has to be loaded as a Vulkan layer there, which RHI for Linux " +
                        "doesn't do yet. Use --api dx11 / dx12 if the game also has a DirectX mode you play in.");

        // What gets installed
        GameMod? mod = null;
        LumaMod? luma = null;
        if (o.Luma)
        {
            luma = ctx.MatchLuma(info);
            if (luma == null) return Fail("No Luma mod found for this game (try 'rhi info <game> --luma').");
            if (luma.DownloadUrl == null)
                return Fail($"Luma for {luma.Name} has no direct download{(luma.NexusUrl != null ? $" (Nexus: {luma.NexusUrl})" : "")}.");
            if (luma.RequiresDgVoodoo)
                return Fail($"Luma for {luma.Name} needs dgVoodoo2, which RHI for Linux doesn't install yet.");
        }
        else if (!o.ReShadeOnly)
        {
            mod = ctx.MatchRenoDx(info);
            if (mod == null)
                return Fail("No RenoDX mod for this game. Use --reshade-only for ReShade alone, or --luma to look for a Luma mod.");
            if (mod.SnapshotUrl == null)
            {
                var where = mod.NexusUrl ?? mod.DiscordUrl ?? mod.NameUrl;
                return Fail($"The RenoDX mod for {mod.Name} isn't a direct download{(where != null ? $": {where}" : "")}. " +
                            $"Download it, put the .addon64/.addon32 in {info.InstallPath}, then run 'rhi install \"{game.Name}\" --reshade-only'.");
            }
            mod = RhiContext.ForBitness(mod, info.Is32Bit);
            if (info.Is32Bit && mod.SnapshotUrl!.EndsWith(".addon64", StringComparison.OrdinalIgnoreCase))
                return Fail($"{mod.Name} only has a 64-bit addon, and this game's exe is 32-bit.");
            Console.WriteLine($"  RenoDX:     {DescribeMod(mod)} ({Path.GetFileName(mod.SnapshotUrl)})");
        }

        if (luma != null) Console.WriteLine($"  Luma:       {luma.Name} by {luma.Author}");
        Console.WriteLine($"  ReShade:    {(info.Is32Bit ? "ReShade32" : "ReShade64")} → {info.ReShadeDll}");
        PrintInstallWarnings(ctx, game.Name, luma != null ? "luma" : "renodx");

        if (o.DryRun)
        {
            Console.WriteLine("\nDry run: nothing was changed.");
            Console.WriteLine($"Launch option would be:  {ProtonLaunch.HdrLaunchOption(new[] { info.ReShadeDll })}");
            var dryTool = CompatToolFor(game);
            if (dryTool?.NeedsHdrWarning == true) PrintProtonWarning(dryTool);
            return 0;
        }

        var progress = new ConsoleProgress();

        // 1. ReShade staged
        if (!ReShadeDeployer.IsStaged(info.Is32Bit))
        {
            Console.WriteLine("Downloading ReShade (add-on build) from reshade.me...");
            await ctx.ReShade.EnsureLatestAsync(progress);
            if (!ReShadeDeployer.IsStaged(info.Is32Bit))
                return Fail("Couldn't download ReShade. See the log: " + CrashReporter.LogPath);
        }

        // 2. ReShade into the game folder
        ReShadeRecord rs;
        try { rs = ReShadeDeployer.Deploy(game.Name, game.AppId, info.InstallPath, info.ReShadeDll, info.Is32Bit, o.Force); }
        catch (ForeignDllException ex) { return Fail(ex.Message); }
        Console.WriteLine($"Installed ReShade {rs.Version} as {rs.DllName}{(rs.CreatedIni ? " (+ ReShade.ini)" : "")}");

        bool compat = ctx.Manifest?.LumaRenodxCompat?.Contains(game.Name, StringComparer.OrdinalIgnoreCase) == true;

        // 3. RenoDX or Luma
        if (mod != null)
        {
            var existingLuma = LumaService.GetRecordByPath(info.InstallPath);
            if (existingLuma != null && !compat)
            {
                ctx.Luma.Uninstall(existingLuma);
                Console.WriteLine("Removed Luma (RenoDX and Luma don't run together in this game).");
            }
            var old = ctx.Mods.FindRecord(game.Name, info.InstallPath);
            var record = await ctx.Mods.InstallAsync(mod, info.InstallPath, progress, game.Name, "Steam");
            if (old != null)
            {
                record.EngineIniHdr = old.EngineIniHdr;
                record.EngineIniLut = old.EngineIniLut;
                ctx.Mods.SaveRecordPublic(record);
            }
            var ver = AuxInstallService.ReadInstalledVersion(ModInstallService.GetAddonDeployPath(info.InstallPath), record.AddonFileName);
            Console.WriteLine($"Installed RenoDX {record.AddonFileName}{(ver != null ? $" {ver}" : "")}");
        }
        else if (luma != null)
        {
            var existingRdx = ctx.Mods.FindRecord(game.Name, info.InstallPath);
            if (existingRdx != null && !compat)
            {
                ctx.Mods.Uninstall(existingRdx);
                Console.WriteLine("Removed RenoDX (RenoDX and Luma don't run together in this game).");
            }
            var record = await ctx.Luma.InstallAsync(luma, info.InstallPath, gameName: game.Name, progress: progress, store: "Steam");
            Console.WriteLine($"Installed Luma ({record.InstalledFiles.Count} files, build {record.InstalledBuildNumber})");
        }

        PrintLaunchOption(rs.DllName, CompatToolFor(game));
        return 0;
    }

    private static void PrintInstallWarnings(RhiContext ctx, string gameName, string component)
    {
        if (ctx.Manifest?.InstallWarnings == null) return;
        if (!ctx.Manifest.InstallWarnings.TryGetValue(gameName, out var perComponent)) return;
        foreach (var (key, text) in perComponent)
            if (key.Equals(component, StringComparison.OrdinalIgnoreCase) || key.Equals("all", StringComparison.OrdinalIgnoreCase))
                Console.WriteLine($"  Note:       {text}");
    }

    private static void PrintLaunchOption(string dllName, CompatTool? tool)
    {
        Console.WriteLine();
        Console.WriteLine("Set this as the game's Steam launch option (Properties > General > Launch Options):");
        Console.WriteLine($"  {ProtonLaunch.HdrLaunchOption(new[] { dllName })}");
        if (tool?.NeedsHdrWarning == true) PrintProtonWarning(tool);
        else if (tool != null) Console.WriteLine($"Proton: {tool.Describe}");
        Console.WriteLine("Turn HDR on for the monitor in KDE's display settings and in the game, then press Home in game for the");
        Console.WriteLine("ReShade menu (RenoDX's settings are in its RenoDX tab).");
    }

    internal static CompatTool? CompatToolFor(SteamGame game) =>
        SteamCompat.ForApp(GameDetectionService.LinuxSteamScanner!.SteamRoots, game.AppId);

    private static void PrintProtonWarning(CompatTool tool)
    {
        Console.WriteLine();
        Console.WriteLine($"Warning: this game runs with {tool.Describe}.");
        Console.WriteLine("  With Valve's Proton builds games often report \"hardware does not support HDR\". Pick GE-Proton or");
        Console.WriteLine("  Proton-CachyOS under the game's Properties > Compatibility (install GE-Proton with ProtonUp-Qt).");
        Console.WriteLine("  Steam saves this setting when it closes, so a change you just made may not show here yet.");
    }

    // ── uninstall ──────────────────────────────────────────────────────────────

    public static async Task<int> UninstallAsync(RhiContext ctx, CliOptions o)
    {
        await ctx.LoadManifestAsync();
        var game = ResolveOrExplain(ctx, o);
        if (game == null) return 2;
        var info = ctx.Analyze(game, o.Api);

        bool any = false;
        var rdx = ctx.Mods.FindRecord(game.Name, info.InstallPath);
        if (rdx != null) { ctx.Mods.Uninstall(rdx); Console.WriteLine($"Removed RenoDX {rdx.AddonFileName}"); any = true; }

        var luma = LumaService.GetRecordByPath(info.InstallPath);
        if (luma != null) { ctx.Luma.Uninstall(luma); Console.WriteLine("Removed Luma"); any = true; }

        var rs = ReShadeDeployer.FindRecord(info.InstallPath);
        if (rs != null)
        {
            ReShadeDeployer.Remove(rs, o.Purge);
            Console.WriteLine($"Removed ReShade ({rs.DllName}){(o.Purge && rs.CreatedIni ? " and ReShade.ini" : "")}");
            if (!o.Purge && rs.CreatedIni) Console.WriteLine("  ReShade.ini kept (your ReShade settings). --purge removes it.");
            any = true;
        }

        if (!any) { Console.WriteLine($"Nothing installed by RHI in {info.InstallPath}."); return 0; }
        Console.WriteLine("Remove the WINEDLLOVERRIDES part from the game's Steam launch options.");
        return 0;
    }

    // ── update ─────────────────────────────────────────────────────────────────

    public static async Task<int> UpdateAsync(RhiContext ctx, CliOptions o)
    {
        await ctx.LoadManifestAsync(); // generic Unity addon links can come from the manifest
        var progress = new ConsoleProgress();
        int problems = 0;

        // ReShade
        var staged = ReShadeUpdateService.GetStagedVersion();
        if (o.CheckOnly)
        {
            var latest = await ctx.ReShade.CheckLatestVersionAsync();
            Console.WriteLine(latest == null ? "ReShade: couldn't reach reshade.me"
                : latest.Value.version == staged ? $"ReShade: {staged} is current"
                : $"ReShade: {latest.Value.version} available (staged: {staged ?? "none"})");
        }
        else
        {
            bool updated = await ctx.ReShade.EnsureLatestAsync(progress);
            var now = ReShadeUpdateService.GetStagedVersion();
            Console.WriteLine(updated ? $"ReShade: staged {now}" : $"ReShade: {now ?? "not staged (reshade.me unreachable?)"}");
            if (updated)
            {
                foreach (var (r, error) in ReShadeDeployer.RedeployAll())
                {
                    Console.WriteLine(error == null ? $"  {r.GameName}: ReShade {r.Version}" : $"  {r.GameName}: {error}");
                    if (error != null) problems++;
                }
            }
        }

        // RenoDX
        foreach (var r in ctx.Mods.LoadAll())
        {
            if (!Directory.Exists(r.InstallPath)) continue;
            if (r.SnapshotUrl == null) { Console.WriteLine($"RenoDX {r.GameName}: installed by hand, not checked"); continue; }
            bool has;
            try { has = await ctx.Mods.CheckForUpdateAsync(r); }
            catch (HttpRequestException ex) { Console.WriteLine($"RenoDX {r.GameName}: check failed ({ex.Message})"); problems++; continue; }
            if (!has) { Console.WriteLine($"RenoDX {r.GameName}: up to date"); continue; }
            if (o.CheckOnly) { Console.WriteLine($"RenoDX {r.GameName}: update available"); continue; }
            try
            {
                var mod = new GameMod { Name = r.GameName, SnapshotUrl = r.SnapshotUrl };
                var rec = await ctx.Mods.InstallAsync(mod, r.InstallPath, progress, r.GameName, r.Store);
                rec.EngineIniHdr = r.EngineIniHdr;
                rec.EngineIniLut = r.EngineIniLut;
                ctx.Mods.SaveRecordPublic(rec);
                Console.WriteLine($"RenoDX {r.GameName}: updated {rec.AddonFileName}");
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                Console.WriteLine($"RenoDX {r.GameName}: update failed — {ex.Message}");
                problems++;
            }
        }

        // Luma
        foreach (var r in LumaService.GetAllRecords())
        {
            if (!Directory.Exists(r.InstallPath)) continue;
            bool has = await ctx.Luma.CheckForUpdateAsync(r);
            if (!has) { Console.WriteLine($"Luma {r.GameName}: up to date (build {r.InstalledBuildNumber})"); continue; }
            if (o.CheckOnly || r.DownloadUrl == null) { Console.WriteLine($"Luma {r.GameName}: update available"); continue; }
            try
            {
                var mod = new LumaMod { Name = r.GameName, DownloadUrl = r.DownloadUrl };
                var rec = await ctx.Luma.InstallAsync(mod, r.InstallPath, gameName: r.GameName, progress: progress, store: r.Store);
                Console.WriteLine($"Luma {r.GameName}: updated to build {rec.InstalledBuildNumber}");
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                Console.WriteLine($"Luma {r.GameName}: update failed — {ex.Message}");
                problems++;
            }
        }

        return problems == 0 ? 0 : 1;
    }

    // ── helpers ────────────────────────────────────────────────────────────────

    private static SteamGame? ResolveOrExplain(RhiContext ctx, CliOptions o)
    {
        if (o.Positional.Count == 0) { Console.Error.WriteLine("Which game? Give a name, part of a name or a Steam app id."); return null; }
        var query = string.Join(' ', o.Positional);
        var games = ctx.ScanGames();
        var (game, candidates) = ctx.Resolve(query, games);
        if (game != null) return game;
        if (candidates.Count == 0) Console.Error.WriteLine($"No installed Steam game matches '{query}'. 'rhi scan' lists them.");
        else
        {
            Console.Error.WriteLine($"'{query}' matches {candidates.Count} games; be more specific or use the app id:");
            foreach (var c in candidates.Take(15)) Console.Error.WriteLine($"  {c.AppId,-10} {c.Name}");
        }
        return null;
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine($"rhi: {message}");
        return 1;
    }

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    private static void PrintTable(List<string[]> rows)
    {
        int cols = rows[0].Length;
        var widths = Enumerable.Range(0, cols).Select(c => rows.Max(r => r[c].Length)).ToArray();
        foreach (var r in rows)
            Console.WriteLine(string.Join("  ", r.Select((cell, c) => c == cols - 1 ? cell : cell.PadRight(widths[c]))).TrimEnd());
    }
}
