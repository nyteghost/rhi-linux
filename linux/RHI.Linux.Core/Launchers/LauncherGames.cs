// LauncherGames.cs -- games installed through a store launcher (Battle.net, Rockstar, EA, Ubisoft, Epic, GOG,
// Amazon) that runs from a Lutris entry or a non-Steam Steam shortcut. Those games don't get entries of their own;
// they sit in the launcher's Wine prefix under drive_c, so RHI looks for them there. Each one is listed as a copy of
// the launcher entry (same Lutris slug / shortcut id, Wine build and Proton) pointing at the game's folder.

using RenoDXCommander.Services;
using RhiLinux.Steam;

namespace RhiLinux.Launchers;

public static class LauncherGames
{
    /// <summary>Store launchers people add to Lutris or Steam. They aren't games themselves.</summary>
    public static readonly HashSet<string> LauncherNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Battle.net", "Blizzard Battle.net", "Rockstar Games Launcher", "EA app", "EA", "Origin", "Ubisoft Connect",
        "Uplay", "Epic Games Store", "Epic Games Launcher", "GOG Galaxy", "GOG GALAXY", "Amazon Games",
        "Amazon Games App", "itch", "itch.io", "Heroic Games Launcher", "Bethesda.net Launcher", "Arc",
        "Riot Client", "Xbox app",
    };

    /// <summary>"Rockstar Games Launcher" → "Rockstar", for the game list's narrow tag column.</summary>
    public static string ShortName(string launcher)
    {
        string[] shortNames = { "Battle.net", "Rockstar", "Ubisoft", "Epic", "GOG", "Amazon", "itch", "Heroic", "Riot" };
        foreach (var s in shortNames)
            if (launcher.Contains(s, StringComparison.OrdinalIgnoreCase)) return s;
        if (launcher.Contains("Uplay", StringComparison.OrdinalIgnoreCase)) return "Ubisoft";
        if (launcher.Equals("Origin", StringComparison.OrdinalIgnoreCase) || launcher.StartsWith("EA", StringComparison.OrdinalIgnoreCase)) return "EA";
        return launcher;
    }

    public static bool IsLauncher(LibraryGame game) =>
        game.Source != GameSource.Steam && LauncherNames.Contains(game.Name.Trim());

    /// <summary>Folders that hold games, one game per subfolder, relative to drive_c.</summary>
    private static readonly string[] StoreFolders =
    {
        "Program Files/Rockstar Games",
        "Program Files (x86)/Rockstar Games",
        "Program Files/EA Games",
        "Program Files (x86)/EA Games",
        "Program Files (x86)/Origin Games",
        "Program Files/Origin Games",
        "Program Files (x86)/Ubisoft/Ubisoft Game Launcher/games",
        "Program Files/Ubisoft/Ubisoft Game Launcher/games",
        "Program Files/Epic Games",
        "Program Files (x86)/Epic Games",
        "Program Files (x86)/GOG Galaxy/Games",
        "GOG Games",
        "Amazon Games/Library",
        "Program Files/Amazon Games/Library",
    };

    /// <summary>Launcher, overlay and runtime folders inside the store folders above.</summary>
    private static readonly HashSet<string> SkipFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Launcher", "Social Club", "Rockstar Games Launcher", "DirectXRedist", "Epic Online Services",
        "EA Desktop", "EA app", "Origin", "Battle.net", "Common Files", "Ubisoft Game Launcher",
    };

    /// <summary>Program Files folders that hold Blizzard games: each has a .build.info file.</summary>
    private static readonly string[] BlizzardRoots = { "Program Files (x86)", "Program Files" };

    private const int ExeSearchDepth = 4;

    /// <summary>
    /// The games installed in <paramref name="prefix"/>, each listed as a copy of <paramref name="launcher"/>.
    /// Returns an empty list when the prefix has no drive_c.
    /// </summary>
    public static List<LibraryGame> Find(LibraryGame launcher, string prefix)
    {
        var result = new List<LibraryGame>();
        var driveC = Path.Combine(prefix, "drive_c");
        if (!Directory.Exists(driveC)) return result;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var dir in GameFolders(driveC))
        {
            if (!seen.Add(dir)) continue;
            var folderName = Path.GetFileName(dir);
            var flavors = FlavorFolders(dir);
            if (flavors.Count == 0) result.Add(Entry(launcher, folderName, dir, BestExe(dir)));
            else
                foreach (var flavor in flavors)
                    result.Add(Entry(launcher, FlavorName(folderName, Path.GetFileName(flavor)), flavor, BestExe(flavor)));
        }
        CrashReporter.Log($"[LauncherGames.Find] {launcher.Name}: {result.Count} game(s) in {prefix}");
        return result;
    }

    private static LibraryGame Entry(LibraryGame launcher, string name, string dir, string? exe) => launcher with
    {
        Name = name,
        InstallDir = Path.GetFileName(dir),
        RootPath = dir,
        ExePath = exe,
        Launcher = launcher.Name,
        FaugusGameId = launcher.FaugusGameId,
        LutrisSlug = launcher.Source == GameSource.Lutris
            ? $"{launcher.LutrisSlug ?? LibraryGame.Slug(launcher.Name)}/{LibraryGame.Slug(name)}"
            : launcher.LutrisSlug,
    };

    /// <summary>
    /// Blizzard keeps each version of a game in its own folder: World of Warcraft/_retail_, _classic_,
    /// _classic_era_, _ptr_… Each folder with an exe is its own game, so ReShade can go into the one you play.
    /// </summary>
    public static List<string> FlavorFolders(string gameDir) =>
        SubDirs(gameDir)
            .Where(d => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(d), "^_[A-Za-z0-9_]+_$") && HasExe(d, 2))
            .ToList();

    /// <summary>"_retail_" keeps the game's name; others are added to it: "World of Warcraft (classic era)".</summary>
    public static string FlavorName(string game, string flavorFolder)
    {
        var flavor = flavorFolder.Trim('_').Replace('_', ' ');
        return flavor.Equals("retail", StringComparison.OrdinalIgnoreCase) ? game : $"{game} ({flavor})";
    }

    /// <summary>Game folders under drive_c: Blizzard games, then games in the store folders.</summary>
    public static IEnumerable<string> GameFolders(string driveC)
    {
        foreach (var root in BlizzardRoots)
        {
            foreach (var dir in SubDirs(Path.Combine(driveC, root)))
            {
                if (SkipFolders.Contains(Path.GetFileName(dir))) continue;
                if (File.Exists(Path.Combine(dir, ".build.info")) && HasExe(dir)) yield return dir;
            }
        }
        foreach (var rel in StoreFolders)
        {
            foreach (var dir in SubDirs(Path.Combine(driveC, rel)))
            {
                if (SkipFolders.Contains(Path.GetFileName(dir))) continue;
                if (HasExe(dir)) yield return dir;
            }
        }
    }

    /// <summary>
    /// Where a launcher's prefix is: Lutris keeps it in the game's config; Steam keeps a shortcut's in
    /// steamapps/compatdata/&lt;shortcut id&gt;/pfx of whichever library holds it. Null when it can't be found.
    /// </summary>
    public static string? PrefixFor(LibraryGame launcher, IEnumerable<string> steamLibraries)
    {
        if (launcher.WinePrefix != null && Directory.Exists(launcher.WinePrefix)) return launcher.WinePrefix;
        if (launcher.Source != GameSource.SteamShortcut) return null;
        foreach (var lib in steamLibraries)
        {
            var pfx = Path.Combine(lib, "steamapps", "compatdata", launcher.ShortcutId.ToString(), "pfx");
            if (Directory.Exists(pfx)) return pfx;
        }
        return null;
    }

    /// <summary>
    /// The game's exe in a launcher game folder, using RHI's custom-game scorer: games here often keep a small
    /// launcher exe at the top (World of Warcraft Launcher.exe) and the real one a folder down (_retail_/Wow.exe).
    /// </summary>
    public static string? BestExe(string dir)
    {
        try { return CustomGameExeScorer.Rank(dir).Exes.FirstOrDefault()?.FullPath; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CrashReporter.Log($"[LauncherGames.BestExe] {dir}: {ex.Message}");
            return null;
        }
    }

    private static IEnumerable<string> SubDirs(string dir)
    {
        if (!Directory.Exists(dir)) return Array.Empty<string>();
        try { return Directory.GetDirectories(dir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToArray(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CrashReporter.Log($"[LauncherGames.SubDirs] {dir}: {ex.Message}");
            return Array.Empty<string>();
        }
    }

    /// <summary>True when the folder holds a Windows .exe within a few levels.</summary>
    public static bool HasExe(string dir, int depth = ExeSearchDepth)
    {
        try
        {
            if (Directory.EnumerateFiles(dir, "*.exe").Any(f => !IsHelperExe(Path.GetFileName(f)))) return true;
            if (depth <= 1) return false;
            foreach (var sub in Directory.EnumerateDirectories(dir))
                if (HasExe(sub, depth - 1)) return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CrashReporter.Log($"[LauncherGames.HasExe] {dir}: {ex.Message}");
        }
        return false;
    }

    private static bool IsHelperExe(string file) =>
        file.StartsWith("unins", StringComparison.OrdinalIgnoreCase)
        || file.Contains("redist", StringComparison.OrdinalIgnoreCase)
        || file.Equals("UnityCrashHandler64.exe", StringComparison.OrdinalIgnoreCase)
        || file.Equals("CrashReportClient.exe", StringComparison.OrdinalIgnoreCase);
}
