// Commands.cs -- scan / info / install / uninstall / update.

using System.Text.Json;
using RenoDXCommander.Models;
using RenoDXCommander.Services;
using RhiLinux.Core;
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

        var libs = ctx.Scanner.FindLibraries();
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

    internal static string DescribeMod(GameMod mod) => GameActions.DescribeMod(mod);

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
        var tool = ctx.CompatToolFor(game);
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
        var kind = o.Luma ? InstallKind.Luma : o.ReShadeOnly ? InstallKind.ReShadeOnly : InstallKind.RenoDx;
        await ctx.LoadManifestAsync();
        if (kind == InstallKind.RenoDx) await ctx.LoadModsAsync(o.UseWiki);
        if (kind == InstallKind.Luma) await ctx.LoadLumaAsync();

        var game = ResolveOrExplain(ctx, o);
        if (game == null) return 2;
        var info = ctx.Analyze(game, o.Api);

        Console.WriteLine($"{game.Name}: {info.EngineLabel}, {info.ApiLabel}, {(info.Is32Bit ? "32" : "64")}-bit");
        Console.WriteLine($"  Exe folder: {info.InstallPath}");

        var actions = new GameActions(ctx);
        var plan = actions.Plan(info, kind, o.Force);
        if (!plan.CanInstall) return Fail(plan.Problem!);

        if (plan.Mod != null) Console.WriteLine($"  RenoDX:     {DescribeMod(plan.Mod)} ({Path.GetFileName(plan.Mod.SnapshotUrl)})");
        if (plan.Luma != null) Console.WriteLine($"  Luma:       {plan.Luma.Name} by {plan.Luma.Author}");
        Console.WriteLine($"  ReShade:    {(info.Is32Bit ? "ReShade32" : "ReShade64")} → {info.ReShadeDll}");
        foreach (var note in plan.Notes) Console.WriteLine($"  Note:       {note}");

        var tool = ctx.CompatToolFor(game);
        if (o.DryRun)
        {
            Console.WriteLine("\nDry run: nothing was changed.");
            Console.WriteLine($"Launch option would be:  {plan.LaunchOption}");
            if (tool?.NeedsHdrWarning == true) PrintProtonWarning(tool);
            return 0;
        }

        var result = await actions.InstallAsync(plan, o.Force, new ConsoleProgress());
        foreach (var line in result.Lines) Console.WriteLine(line);
        if (!result.Ok) return Fail(result.Error!);

        PrintLaunchOption(result.LaunchOption ?? plan.LaunchOption, tool);
        return 0;
    }

    private static void PrintLaunchOption(string launchOption, CompatTool? tool)
    {
        Console.WriteLine();
        Console.WriteLine("Set this as the game's Steam launch option (Properties > General > Launch Options):");
        Console.WriteLine($"  {launchOption}");
        if (tool?.NeedsHdrWarning == true) PrintProtonWarning(tool);
        else if (tool != null) Console.WriteLine($"Proton: {tool.Describe}");
        Console.WriteLine("Turn HDR on for the monitor in KDE's display settings and in the game, then press Home in game for the");
        Console.WriteLine("ReShade menu (RenoDX's settings are in its RenoDX tab).");
    }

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

        var result = new GameActions(ctx).Uninstall(info, o.Purge);
        foreach (var line in result.Lines) Console.WriteLine(line);
        if (!o.Purge && result.Lines.Any(l => l.StartsWith("ReShade.ini kept", StringComparison.Ordinal)))
            Console.WriteLine("  --purge removes it.");
        return 0;
    }

    // ── update ─────────────────────────────────────────────────────────────────

    public static async Task<int> UpdateAsync(RhiContext ctx, CliOptions o)
    {
        await ctx.LoadManifestAsync(); // generic Unity addon links can come from the manifest
        var result = await new GameActions(ctx).UpdateAllAsync(o.CheckOnly, new ConsoleProgress());
        foreach (var line in result.Lines) Console.WriteLine(line);
        return result.Ok ? 0 : 1;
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
