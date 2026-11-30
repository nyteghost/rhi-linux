// SteamLibraryScanner.cs -- finds Steam games on Linux: Steam roots (native, ~/.steam symlinks, Flatpak),
// every library in steamapps/libraryfolders.vdf, and each library's appmanifest_*.acf.
// Extra library folders (e.g. /mnt/Games) can be added with --library or RHI_STEAM_LIBRARIES.

using RenoDXCommander.Models;
using RenoDXCommander.Services;

namespace RhiLinux.Steam;

public enum GameSource { Steam, SteamShortcut, Lutris, Faugus }

/// <summary>
/// A game from one of the libraries RHI reads: a Steam app, a non-Steam shortcut in Steam ("Add a game"),
/// or a Lutris Wine game. AppId is Steam's app id, or the shortcut's id (signed, as Steam stores it); 0 for Lutris.
/// </summary>
public sealed record LibraryGame(int AppId, string Name, string InstallDir, string LibraryPath, string RootPath)
{
    public GameSource Source { get; init; } = GameSource.Steam;

    /// <summary>The exe a shortcut or Lutris game starts (null for Steam apps).</summary>
    public string? ExePath { get; init; }

    /// <summary>Lutris: the game's slug and the Wine build it runs with.</summary>
    public string? LutrisSlug { get; init; }
    public string? WineVersion { get; init; }

    /// <summary>Wine prefix of a Lutris game or of a launcher shortcut (null when unknown).</summary>
    public string? WinePrefix { get; init; }

    /// <summary>For a game found inside a launcher's prefix (Battle.net, Rockstar…): the launcher entry's name.</summary>
    public string? Launcher { get; init; }

    /// <summary>Faugus Launcher's id for the game; also set on a Steam shortcut that starts a Faugus game.</summary>
    public string? FaugusGameId { get; init; }

    /// <summary>The game's current launch arguments in Faugus (env vars, wrappers), kept when RHI adds its own.</summary>
    public string? LaunchArguments { get; init; }

    /// <summary>Steam's id for a shortcut: the unsigned form of AppId (compatdata folder, CompatToolMapping key).</summary>
    public uint ShortcutId => unchecked((uint)AppId);

    /// <summary>Stable id across all sources: "1245620", "shortcut:3912345678", "lutris:some-game".</summary>
    public string Key => Source switch
    {
        GameSource.SteamShortcut when Launcher != null => $"shortcut:{ShortcutId}/{Slug(Name)}",
        GameSource.SteamShortcut => $"shortcut:{ShortcutId}",
        GameSource.Lutris => $"lutris:{LutrisSlug}",
        GameSource.Faugus when Launcher != null => $"faugus:{FaugusGameId}/{Slug(Name)}",
        GameSource.Faugus => $"faugus:{FaugusGameId}",
        _ => AppId.ToString(),
    };

    public string SourceLabel => (Source switch
    {
        GameSource.SteamShortcut => "Steam shortcut",
        GameSource.Lutris => "Lutris",
        GameSource.Faugus => "Faugus",
        _ => "Steam",
    }) + (Launcher != null ? $" · {Launcher}" : "");

    /// <summary>"Diablo IV" → "diablo-iv".</summary>
    public static string Slug(string name)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var ch in name.ToLowerInvariant())
            sb.Append(char.IsLetterOrDigit(ch) ? ch : '-');
        var slug = System.Text.RegularExpressions.Regex.Replace(sb.ToString(), "-+", "-").Trim('-');
        return slug.Length == 0 ? "game" : slug;
    }

    /// <summary>Store name for RHI's install records.</summary>
    public string StoreName => Source switch
    {
        GameSource.Lutris => "Lutris",
        GameSource.Faugus => "Faugus",
        _ => "Steam",
    };

    public DetectedGame ToDetectedGame() => new()
    {
        Name = Name,
        InstallPath = RootPath,
        Source = StoreName,
        SteamAppId = Source == GameSource.Steam ? AppId : null,
    };

    /// <summary>
    /// Game folder for an exe: the exe's folder, or for an Unreal exe in Project/Binaries/Win64 the folder above the
    /// project (so engine detection sees the whole game).
    /// </summary>
    public static string RootForExe(string exePath)
    {
        var dir = System.IO.Path.GetDirectoryName(exePath) ?? exePath;
        var platform = System.IO.Path.GetFileName(dir);
        var binaries = System.IO.Path.GetDirectoryName(dir);
        if (binaries != null
            && System.IO.Path.GetFileName(binaries).Equals("Binaries", StringComparison.OrdinalIgnoreCase)
            && (platform.Equals("Win64", StringComparison.OrdinalIgnoreCase) || platform.Equals("WinGDK", StringComparison.OrdinalIgnoreCase)
                || platform.Equals("Win32", StringComparison.OrdinalIgnoreCase)))
        {
            var project = System.IO.Path.GetDirectoryName(binaries);
            var root = project != null ? System.IO.Path.GetDirectoryName(project) : null;
            if (root != null && Directory.Exists(root)) return root;
        }
        return dir;
    }
}

public sealed class SteamLibraryScanner
{
    // Steam tools that show up as "installed apps" but aren't games
    private static readonly HashSet<int> ToolAppIds = new()
    {
        228980,  // Steamworks Common Redistributables
        1070560, // Steam Linux Runtime 1.0 (scout)
        1391110, // Steam Linux Runtime 2.0 (soldier)
        1628350, // Steam Linux Runtime 3.0 (sniper)
        1493710, // Proton Experimental
        2180100, // Proton Hotfix
        1826330, // Proton EasyAntiCheat Runtime
        1161040, // Proton BattlEye Runtime
        250820,  // SteamVR
    };

    private static readonly string[] ToolNamePrefixes =
    {
        "Proton ", "Proton-", "Steam Linux Runtime", "Steamworks Common", "SteamVR",
    };

    public IReadOnlyList<string> SteamRoots { get; }
    public IReadOnlyList<string> ExtraLibraries { get; }

    public SteamLibraryScanner(IEnumerable<string> steamRoots, IEnumerable<string>? extraLibraries = null)
    {
        SteamRoots = DistinctDirs(steamRoots.Where(Directory.Exists));
        ExtraLibraries = DistinctDirs((extraLibraries ?? Array.Empty<string>()).Where(Directory.Exists));
    }

    /// <summary>Scanner for this machine: default Steam roots, RHI_STEAM_DIR, RHI_STEAM_LIBRARIES and the given extras.</summary>
    public static SteamLibraryScanner ForCurrentUser(IEnumerable<string>? extraLibraries = null, string? steamDir = null)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots = new List<string>();
        if (!string.IsNullOrEmpty(steamDir)) roots.Add(steamDir);
        var envDir = Environment.GetEnvironmentVariable("RHI_STEAM_DIR");
        if (!string.IsNullOrEmpty(envDir)) roots.Add(envDir);
        roots.AddRange(DefaultSteamRoots(home));

        var extras = new List<string>(extraLibraries ?? Array.Empty<string>());
        var envLibs = Environment.GetEnvironmentVariable("RHI_STEAM_LIBRARIES");
        if (!string.IsNullOrEmpty(envLibs))
            extras.AddRange(envLibs.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return new SteamLibraryScanner(roots, extras);
    }

    public static IEnumerable<string> DefaultSteamRoots(string home)
    {
        yield return System.IO.Path.Combine(home, ".local", "share", "Steam");
        yield return System.IO.Path.Combine(home, ".steam", "steam");
        yield return System.IO.Path.Combine(home, ".steam", "root");
        yield return System.IO.Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam");
    }

    /// <summary>All library folders (each has a steamapps/ folder), Steam roots first.</summary>
    public List<string> FindLibraries()
    {
        var libs = new List<string>();
        foreach (var root in SteamRoots)
        {
            libs.Add(root);
            foreach (var vdf in new[]
            {
                System.IO.Path.Combine(root, "steamapps", "libraryfolders.vdf"),
                System.IO.Path.Combine(root, "config", "libraryfolders.vdf"),
            })
            {
                if (!File.Exists(vdf)) continue;
                try { libs.AddRange(ReadLibraryFolders(File.ReadAllText(vdf))); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { CrashReporter.Log($"[SteamLibraryScanner.FindLibraries] Couldn't read '{vdf}' — {ex.Message}"); }
            }
        }
        foreach (var extra in ExtraLibraries)
        {
            // Accept either a library folder or a folder holding one (/mnt/Games → /mnt/Games/SteamLibrary)
            if (Directory.Exists(System.IO.Path.Combine(extra, "steamapps"))) libs.Add(extra);
            else
            {
                foreach (var sub in SafeSubdirs(extra))
                    if (Directory.Exists(System.IO.Path.Combine(sub, "steamapps"))) libs.Add(sub);
            }
        }
        return DistinctDirs(libs.Where(l => Directory.Exists(System.IO.Path.Combine(l, "steamapps")))).ToList();
    }

    /// <summary>Library paths listed in a libraryfolders.vdf (new "path" objects and the old "1" "path" form).</summary>
    public static List<string> ReadLibraryFolders(string vdfText)
    {
        var result = new List<string>();
        var root = Vdf.Parse(vdfText);
        var folders = root["libraryfolders"] ?? root["LibraryFolders"];
        if (folders == null) return result;
        foreach (var key in folders.Keys)
        {
            if (!int.TryParse(key, out _)) continue;
            var entry = folders[key];
            if (entry == null) continue;
            var path = entry.IsObject ? entry.GetString("path") : entry.Value;
            if (!string.IsNullOrWhiteSpace(path)) result.Add(path);
        }
        return result;
    }

    public List<LibraryGame> FindGames()
    {
        var games = new Dictionary<int, LibraryGame>();
        foreach (var lib in FindLibraries())
        {
            var steamapps = System.IO.Path.Combine(lib, "steamapps");
            string[] acfs;
            try { acfs = Directory.GetFiles(steamapps, "appmanifest_*.acf"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { CrashReporter.Log($"[SteamLibraryScanner.FindGames] Couldn't list '{steamapps}' — {ex.Message}"); continue; }

            foreach (var acf in acfs)
            {
                var game = ReadAppManifest(acf, lib);
                if (game == null || IsTool(game)) continue;
                if (!Directory.Exists(game.RootPath)) continue;
                games.TryAdd(game.AppId, game);
            }
        }
        return games.Values.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static LibraryGame? ReadAppManifest(string acfPath, string libraryPath)
    {
        try
        {
            var state = Vdf.ParseFile(acfPath)["AppState"];
            if (state == null) return null;
            var installDir = state.GetString("installdir");
            if (string.IsNullOrWhiteSpace(installDir)) return null;
            if (!int.TryParse(state.GetString("appid"), out var appId))
            {
                var stem = System.IO.Path.GetFileNameWithoutExtension(acfPath); // appmanifest_1234
                if (!int.TryParse(stem.Replace("appmanifest_", ""), out appId)) return null;
            }
            var name = state.GetString("name");
            if (string.IsNullOrWhiteSpace(name)) name = $"appid_{appId}";
            var root = System.IO.Path.Combine(libraryPath, "steamapps", "common", installDir);
            return new LibraryGame(appId, name, installDir, libraryPath, root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CrashReporter.Log($"[SteamLibraryScanner.ReadAppManifest] Couldn't read '{acfPath}' — {ex.Message}");
            return null;
        }
    }

    public static bool IsTool(LibraryGame g) =>
        ToolAppIds.Contains(g.AppId)
        || ToolNamePrefixes.Any(p => g.Name.StartsWith(p, StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<string> SafeSubdirs(string dir)
    {
        try { return Directory.GetDirectories(dir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    /// <summary>Removes duplicates after resolving symlinks (~/.steam/steam → ~/.local/share/Steam).</summary>
    internal static List<string> DistinctDirs(IEnumerable<string> dirs)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var d in dirs)
        {
            var real = RealPath(d);
            if (seen.Add(real)) result.Add(real);
        }
        return result;
    }

    internal static string RealPath(string dir)
    {
        try
        {
            var full = System.IO.Path.GetFullPath(dir).TrimEnd('/');
            if (full.Length == 0) full = "/";
            var info = new DirectoryInfo(full);
            var target = info.ResolveLinkTarget(returnFinalTarget: true);
            return target != null ? System.IO.Path.GetFullPath(target.FullName).TrimEnd('/') : full;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return dir.TrimEnd('/');
        }
    }
}
