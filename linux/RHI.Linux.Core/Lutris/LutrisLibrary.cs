// LutrisLibrary.cs -- installed Lutris Wine games.
// The game list is Lutris's SQLite database (pga.db, table "games"); each game's exe, Wine prefix and Wine build
// come from its YAML config (games/<configpath>.yml). Native and Flatpak Lutris are both looked at.
// The database is opened read-only, so a running Lutris isn't disturbed.

using Microsoft.Data.Sqlite;
using RenoDXCommander.Services;
using RhiLinux.Steam;

namespace RhiLinux.Lutris;

public sealed record LutrisConfig(string? Exe, string? Prefix, string? WineVersion);

public static class LutrisLibrary
{
    /// <summary>Lutris data folders (pga.db + games/) for native and Flatpak installs.</summary>
    public static IEnumerable<string> DefaultDataDirs(string home)
    {
        yield return System.IO.Path.Combine(home, ".local", "share", "lutris");
        yield return System.IO.Path.Combine(home, ".var", "app", "net.lutris.Lutris", "data", "lutris");
    }

    /// <summary>Where older Lutris versions kept game configs.</summary>
    public static IEnumerable<string> DefaultConfigDirs(string home)
    {
        yield return System.IO.Path.Combine(home, ".config", "lutris", "games");
        yield return System.IO.Path.Combine(home, ".var", "app", "net.lutris.Lutris", "config", "lutris", "games");
    }

    public static List<LibraryGame> FindForCurrentUser()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var games = new Dictionary<string, LibraryGame>(StringComparer.Ordinal);
        foreach (var dataDir in DefaultDataDirs(home))
            foreach (var g in Find(dataDir, DefaultConfigDirs(home)))
                games.TryAdd(g.LutrisSlug ?? g.Name, g);
        return games.Values.ToList();
    }

    /// <summary>Installed Wine games from one Lutris data folder.</summary>
    public static List<LibraryGame> Find(string dataDir, IEnumerable<string>? extraConfigDirs = null)
    {
        var list = new List<LibraryGame>();
        var db = System.IO.Path.Combine(dataDir, "pga.db");
        if (!File.Exists(db)) return list;

        var configDirs = new List<string> { System.IO.Path.Combine(dataDir, "games") };
        if (extraConfigDirs != null) configDirs.AddRange(extraConfigDirs);

        try
        {
            using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = db,
                Mode = SqliteOpenMode.ReadOnly,
                Cache = SqliteCacheMode.Private,
            }.ToString());
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT name, slug, runner, directory, configpath FROM games WHERE installed = 1";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var name = reader.IsDBNull(0) ? null : reader.GetString(0);
                var slug = reader.IsDBNull(1) ? null : reader.GetString(1);
                var runner = reader.IsDBNull(2) ? null : reader.GetString(2);
                var directory = reader.IsDBNull(3) ? null : reader.GetString(3);
                var configPath = reader.IsDBNull(4) ? null : reader.GetString(4);
                if (string.IsNullOrWhiteSpace(name) || !string.Equals(runner, "wine", StringComparison.OrdinalIgnoreCase)) continue;

                var cfg = configPath != null ? ReadConfig(configDirs, configPath) : null;
                var exe = ResolveExe(cfg?.Exe, cfg?.Prefix ?? directory);
                if (exe == null) continue;

                var root = LibraryGame.RootForExe(exe);
                list.Add(new LibraryGame(0, name, System.IO.Path.GetFileName(root), directory ?? root, root)
                {
                    Source = GameSource.Lutris,
                    ExePath = exe,
                    LutrisSlug = slug ?? configPath,
                    WineVersion = cfg?.WineVersion,
                    WinePrefix = cfg?.Prefix ?? directory,
                });
            }
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            CrashReporter.Log($"[LutrisLibrary.Find] Couldn't read '{db}' — {ex.Message}");
        }
        return list;
    }

    private static LutrisConfig? ReadConfig(IEnumerable<string> configDirs, string configPath)
    {
        foreach (var dir in configDirs)
        {
            var file = System.IO.Path.Combine(dir, configPath + ".yml");
            if (!File.Exists(file)) continue;
            try { return ParseConfig(File.ReadAllText(file)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { CrashReporter.Log($"[LutrisLibrary.ReadConfig] '{file}' — {ex.Message}"); }
        }
        return null;
    }

    /// <summary>An exe path from a Lutris config, made absolute against the prefix / game folder when relative.</summary>
    internal static string? ResolveExe(string? exe, string? baseDir)
    {
        if (string.IsNullOrWhiteSpace(exe)) return null;
        if (exe.StartsWith("~/", StringComparison.Ordinal))
            exe = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), exe[2..]);
        if (!System.IO.Path.IsPathRooted(exe) && !string.IsNullOrWhiteSpace(baseDir))
            exe = System.IO.Path.Combine(baseDir, exe);
        return System.IO.Path.IsPathRooted(exe) ? exe : null;
    }

    /// <summary>
    /// game.exe, game.prefix and wine.version from a Lutris game YAML. Only these plain "key: value" lines are
    /// read, so no YAML library is needed.
    /// </summary>
    public static LutrisConfig ParseConfig(string yaml)
    {
        string? section = null, exe = null, prefix = null, wine = null;
        foreach (var raw in yaml.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Trim().Length == 0 || line.TrimStart().StartsWith('#')) continue;
            bool indented = line[0] == ' ' || line[0] == '\t';
            var trimmed = line.Trim();
            int colon = trimmed.IndexOf(':');
            if (colon <= 0) continue;
            var key = trimmed[..colon].Trim();
            var value = Unquote(trimmed[(colon + 1)..].Trim());

            if (!indented) { section = key; continue; }
            // Only direct children of the section (one indent level)
            int indent = line.Length - line.TrimStart().Length;
            if (indent > 4) continue;

            if (section == "game" && key == "exe") exe = value;
            else if (section == "game" && key == "prefix") prefix = value;
            else if (section == "wine" && key == "version") wine = value;
        }
        return new LutrisConfig(Empty(exe), Empty(prefix), Empty(wine));
    }

    private static string Unquote(string v)
    {
        if (v.Length >= 2 && ((v[0] == '"' && v[^1] == '"') || (v[0] == '\'' && v[^1] == '\''))) return v[1..^1];
        return v;
    }

    private static string? Empty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
