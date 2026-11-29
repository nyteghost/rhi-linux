// RhiContext.cs -- wires RHI's linked services together for the CLI (what App.xaml.cs + MainViewModel do on
// Windows): shared HttpClient, manifest, RenoDX database / wiki, Luma list, Steam scan, game analysis and
// mod matching.

using Microsoft.Extensions.DependencyInjection;
using RenoDXCommander;
using RenoDXCommander.Models;
using RenoDXCommander.Services;
using RhiLinux.Install;
using RhiLinux.Steam;

namespace RhiLinux.Core;

/// <summary>Everything RHI works out about one game before installing.</summary>
public sealed record GameInfo(
    SteamGame Game,
    string InstallPath,
    EngineType Engine,
    string? ExePath,
    bool Is32Bit,
    HashSet<GraphicsApiType> Apis,
    GraphicsApiType PrimaryApi)
{
    public bool HasWindowsExe => ExePath != null;
    public string ReShadeDll => ProtonLaunch.ReShadeDllName(Apis);
    public string ApiLabel => Apis.Count == 0 ? "?" : GraphicsApiDetector.GetMultiLabel(Apis, PrimaryApi);
    public string EngineLabel => Engine switch
    {
        EngineType.Unknown => "-",
        _ => Engine.ToString(),
    };
}

public sealed class RhiContext : IDisposable
{
    public HttpClient Http { get; }
    public GitHubETagCache ETags { get; }
    public GameDetectionService Detection { get; } = new();
    public PeHeaderService Pe { get; } = new();
    public ManifestService ManifestService { get; }
    public RenoDXDbService Db { get; }
    public WikiService Wiki { get; }
    public ModInstallService Mods { get; }
    public LumaService Luma { get; }
    public ReShadeUpdateService ReShade { get; }

    public RemoteManifest? Manifest { get; private set; }
    public List<GameMod> AllMods { get; private set; } = new();
    public List<LumaMod> LumaMods { get; private set; } = new();
    public string ModSource { get; private set; } = "none";

    public SteamLibraryScanner Scanner { get; }

    public RhiContext(SteamLibraryScanner scanner)
    {
        Scanner = scanner;
        GameDetectionService.LinuxSteamScanner = scanner;

        var token = Environment.GetEnvironmentVariable("GITHUB_TOKEN") ?? Environment.GetEnvironmentVariable("RHI_GITHUB_TOKEN");
        GitHubTokenHandler.SetToken(token);

        var handler = new SocketsHttpHandler
        {
            EnableMultipleHttp2Connections = true,
            MaxConnectionsPerServer = 16,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
        };
        Http = new HttpClient(new GitHubTokenHandler(handler)) { Timeout = TimeSpan.FromMinutes(10) };
        Http.DefaultRequestHeaders.Add("User-Agent", "RHI-Linux/0.1");
        Http.DefaultRequestVersion = new Version(2, 0);
        Http.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower;

        ETags = new GitHubETagCache();
        ManifestService = new ManifestService(Http, ETags);
        Db = new RenoDXDbService(Http, ETags);
        Wiki = new WikiService(Http, Detection);
        Mods = new ModInstallService(Http);
        Luma = new LumaService(Http, new LinuxAuxFileService(), ETags);
        ReShade = new ReShadeUpdateService(Http, new LinuxArchiveExtractor());

        // ReShadeUpdateService records updates through App.Services
        var services = new ServiceCollection();
        services.AddSingleton<IUpdateLogService, LinuxUpdateLogService>();
        App.Services = services.BuildServiceProvider();

        GraphicsApiDetector.LoadCache();
    }

    public void Dispose()
    {
        try { GraphicsApiDetector.SaveCache(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { CrashReporter.Log($"[RhiContext.Dispose] {ex.Message}"); }
        Http.Dispose();
    }

    // ── Remote data ────────────────────────────────────────────────────────────

    public async Task LoadManifestAsync()
    {
        Manifest = await ManifestService.FetchAsync().ConfigureAwait(false) ?? ManifestService.LoadCached();
        WikiService.ApplyManifestUnityUrls(Manifest?.ComponentUrls);
    }

    /// <summary>RenoDX mods: RHI's database (RHI's default source), the wiki when the database can't be read.</summary>
    public async Task LoadModsAsync(bool useWiki = false)
    {
        if (!useWiki)
        {
            try
            {
                var db = await Db.FetchAllAsync().ConfigureAwait(false);
                if (db.Mods.Count > 0) { AllMods = db.Mods; ModSource = "RenoDX database"; return; }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                CrashReporter.Log($"[RhiContext.LoadModsAsync] DB fetch failed — {ex.Message}");
            }
        }
        try
        {
            var wiki = await Wiki.FetchAllAsync().ConfigureAwait(false);
            AllMods = wiki.Mods ?? new();
            ModSource = "RenoDX wiki";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException)
        {
            CrashReporter.Log($"[RhiContext.LoadModsAsync] Wiki fetch failed — {ex.Message}");
            AllMods = new();
            ModSource = "none (offline?)";
        }
    }

    public async Task LoadLumaAsync()
    {
        var wiki = new List<LumaMod>();
        var releases = new List<LumaMod>();
        try { wiki = await Luma.FetchCompletedModsAsync().ConfigureAwait(false); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException)
        { CrashReporter.Log($"[RhiContext.LoadLumaAsync] Luma wiki failed — {ex.Message}"); }
        try { releases = await Luma.FetchReleasesModsAsync().ConfigureAwait(false); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException)
        { CrashReporter.Log($"[RhiContext.LoadLumaAsync] Luma releases failed — {ex.Message}"); }
        LumaMods = LumaService.MergeLumaMods(wiki, releases);
    }

    // ── Games ──────────────────────────────────────────────────────────────────

    /// <summary>Which Proton Steam runs the game with (null when Steam's config.vdf can't be found).</summary>
    public CompatTool? CompatToolFor(SteamGame game) => SteamCompat.ForApp(Scanner.SteamRoots, game.AppId);

    public List<SteamGame> ScanGames()
    {
        var games = Scanner.FindGames();
        return games.Where(g => !IsBlacklisted(g.Name)).ToList();
    }

    public bool IsBlacklisted(string name)
    {
        if (Manifest?.Blacklist?.Any(b => b.Equals(name, StringComparison.OrdinalIgnoreCase)) == true) return true;
        if (Manifest?.BlacklistPrefixes?.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase)) == true) return true;
        return false;
    }

    /// <summary>Engine, exe folder, bitness and graphics APIs, with the manifest's overrides applied.</summary>
    public GameInfo Analyze(SteamGame game, string? apiOverride = null)
    {
        var (installPath, engine) = Detection.DetectEngineAndPath(game.RootPath);
        if (string.IsNullOrEmpty(installPath)) installPath = game.RootPath;

        var exe = Pe.FindGameExe(installPath);
        var machine = exe != null ? Pe.DetectArchitecture(exe) : MachineType.Native;
        bool is32 = machine == MachineType.I386;
        if (Manifest?.ThirtyTwoBitGames?.Contains(game.Name, StringComparer.OrdinalIgnoreCase) == true) is32 = true;
        if (Manifest?.SixtyFourBitGames?.Contains(game.Name, StringComparer.OrdinalIgnoreCase) == true) is32 = false;

        // Copy: DetectAllApis hands out its cached set
        var apis = exe != null ? new HashSet<GraphicsApiType>(GraphicsApiDetector.DetectAllApis(exe)) : new HashSet<GraphicsApiType>();
        var primary = exe != null ? GraphicsApiDetector.Detect(exe) : GraphicsApiType.Unknown;

        if (engine == EngineType.Unity && (apis.Count == 0 || primary == GraphicsApiType.Unknown))
        {
            var unity = GraphicsApiDetector.DetectUnityFromBootConfig(installPath);
            if (unity != GraphicsApiType.Unknown) { apis.Add(unity); primary = unity; }
        }

        string? overrideText = apiOverride;
        if (overrideText == null && Manifest?.GraphicsApiOverrides != null
            && Manifest.GraphicsApiOverrides.TryGetValue(game.Name, out var manifestApi))
            overrideText = manifestApi;
        if (!string.IsNullOrWhiteSpace(overrideText))
        {
            var forced = GraphicsApiDetector.ParseApiStrings(overrideText);
            if (forced.Count > 0)
            {
                apis = forced;
                primary = forced.Contains(GraphicsApiType.DirectX12) ? GraphicsApiType.DirectX12 : forced.First();
            }
        }
        if (primary == GraphicsApiType.Unknown && apis.Count > 0) primary = apis.Max();

        return new GameInfo(game, installPath, engine, exe, is32, apis, primary);
    }

    /// <summary>Analyze for the scan: an unreadable folder gives a row with no exe instead of stopping the scan.</summary>
    public GameInfo SafeAnalyze(SteamGame game)
    {
        try { return Analyze(game); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CrashReporter.Log($"[RhiContext.SafeAnalyze] '{game.Name}' — {ex.Message}");
            return new GameInfo(game, game.RootPath, EngineType.Unknown, null, false, new HashSet<GraphicsApiType>(), GraphicsApiType.Unknown);
        }
    }

    /// <summary>RenoDX mod for the game: named mod, else the generic Unreal / Unity addon (RHI's BuildCards rules).</summary>
    public GameMod? MatchRenoDx(GameInfo info)
    {
        if (Manifest?.WikiUnlinks?.Contains(info.Game.Name, StringComparer.OrdinalIgnoreCase) == true) return null;

        var mod = Detection.MatchGame(info.Game.ToDetectedGame(), AllMods, Manifest?.WikiNameOverrides);
        var generic = info.Engine switch
        {
            EngineType.Unreal => MakeGenericUnreal(),
            EngineType.Unity => MakeGenericUnity(),
            _ => null,
        };
        if (mod == null) return generic;

        if (mod.SnapshotUrl == null && mod.NexusUrl == null && mod.DiscordUrl == null && generic != null)
        {
            return new GameMod
            {
                Name = mod.Name,
                Maintainer = generic.Maintainer,
                SnapshotUrl = generic.SnapshotUrl,
                SnapshotUrl32 = generic.SnapshotUrl32,
                Status = mod.Status,
                Notes = mod.Notes,
                NameUrl = mod.NameUrl,
                IsGenericUnreal = generic.IsGenericUnreal,
                IsGenericUnity = generic.IsGenericUnity,
            };
        }
        return mod;
    }

    /// <summary>Snapshot URL for the game's bitness (32-bit games use SnapshotUrl32 when the mod has one).</summary>
    public static GameMod ForBitness(GameMod mod, bool is32Bit)
    {
        if (!is32Bit || mod.SnapshotUrl32 == null) return mod;
        return new GameMod
        {
            Name = mod.Name, Maintainer = mod.Maintainer, SnapshotUrl = mod.SnapshotUrl32, SnapshotUrl32 = mod.SnapshotUrl32,
            NexusUrl = mod.NexusUrl, DiscordUrl = mod.DiscordUrl, Status = mod.Status, Notes = mod.Notes,
            IsGenericUnreal = mod.IsGenericUnreal, IsGenericUnity = mod.IsGenericUnity, IsGenericSource = mod.IsGenericSource,
            NameUrl = mod.NameUrl,
        };
    }

    public LumaMod? MatchLuma(GameInfo info)
    {
        var gameNorm = Detection.NormalizeName(info.Game.Name);
        string? target = null;
        if (Manifest?.LumaNameOverrides != null)
        {
            if (Manifest.LumaNameOverrides.TryGetValue(info.Game.Name, out var lo)) target = lo;
            else
                foreach (var kv in Manifest.LumaNameOverrides)
                    if (Detection.NormalizeName(kv.Key) == gameNorm && !string.IsNullOrEmpty(kv.Value)) { target = kv.Value; break; }
        }
        var wanted = target != null ? Detection.NormalizeName(target) : gameNorm;
        return LumaMods.FirstOrDefault(m => !m.IsGenericLuma && Detection.NormalizeName(m.Name) == wanted);
    }

    private static GameMod MakeGenericUnreal() => new()
    {
        Name = "Generic Unreal Engine", Maintainer = "ShortFuse",
        SnapshotUrl = WikiService.GenericUnrealUrl, Status = "✅", IsGenericUnreal = true,
    };

    private static GameMod MakeGenericUnity() => new()
    {
        Name = "Generic Unity Engine", Maintainer = "Voosh",
        SnapshotUrl = WikiService.GenericUnityUrl64, SnapshotUrl32 = WikiService.GenericUnityUrl32,
        Status = "✅", IsGenericUnity = true,
    };

    /// <summary>
    /// Finds a game by Steam app id, exact name, normalised name or a unique part of the name.
    /// Returns the match, or null plus the candidates when the query is ambiguous / unknown.
    /// </summary>
    public (SteamGame? game, List<SteamGame> candidates) Resolve(string query, List<SteamGame> games)
    {
        if (int.TryParse(query, out var appId))
        {
            var byId = games.FirstOrDefault(g => g.AppId == appId);
            if (byId != null) return (byId, new());
        }
        var exact = games.Where(g => g.Name.Equals(query, StringComparison.OrdinalIgnoreCase)).ToList();
        if (exact.Count == 1) return (exact[0], new());

        var qNorm = Detection.NormalizeName(query);
        var norm = games.Where(g => Detection.NormalizeName(g.Name) == qNorm).ToList();
        if (norm.Count == 1) return (norm[0], new());

        var partial = games.Where(g => g.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                                    || (qNorm.Length > 0 && Detection.NormalizeName(g.Name).Contains(qNorm))).ToList();
        if (partial.Count == 1) return (partial[0], new());
        return (null, partial);
    }
}
