// FaugusLibrary.cs -- Windows games in Faugus Launcher (github.com/Faugus/faugus-launcher), which runs them through
// UMU-Launcher with a Proton build. Faugus keeps its list in ~/.local/share/faugus-launcher/games.json (older
// versions: ~/.config/faugus-launcher; Flatpak: under ~/.var/app/io.github.Faugus.faugus-launcher): a JSON array with
// gameid, title, path (the exe), prefix, runner and launch_arguments. A Steam shortcut made by Faugus runs
// "faugus-launcher --game <gameid>", so the game's settings in Faugus apply either way.
//
// Faugus reads KEY=VALUE words in a game's launch arguments as environment variables for the game, which is where
// RHI's DLL override and the HDR variables go.

using System.Text.Json;
using RenoDXCommander.Services;
using RhiLinux.Steam;

namespace RhiLinux.Faugus;

public static class FaugusLibrary
{
    /// <summary>
    /// Where games.json can be: Faugus keeps it in its data folder ($XDG_DATA_HOME, ~/.local/share); older versions
    /// kept it in ~/.config/faugus-launcher. The Flatpak has both under ~/.var/app.
    /// </summary>
    public static IEnumerable<string> DefaultGamesJson(string home)
    {
        var dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (!string.IsNullOrWhiteSpace(dataHome)) yield return System.IO.Path.Combine(dataHome, "faugus-launcher", "games.json");
        yield return System.IO.Path.Combine(home, ".local", "share", "faugus-launcher", "games.json");
        yield return System.IO.Path.Combine(home, ".config", "faugus-launcher", "games.json");
        var flatpak = System.IO.Path.Combine(home, ".var", "app", "io.github.Faugus.faugus-launcher");
        yield return System.IO.Path.Combine(flatpak, "data", "faugus-launcher", "games.json");
        yield return System.IO.Path.Combine(flatpak, "config", "faugus-launcher", "games.json");
    }

    public static List<LibraryGame> FindForCurrentUser()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var games = new Dictionary<string, LibraryGame>(StringComparer.Ordinal);
        foreach (var file in DefaultGamesJson(home))
        {
            if (!File.Exists(file)) continue;
            try
            {
                foreach (var g in Read(File.ReadAllText(file), home))
                    games.TryAdd(g.FaugusGameId!, g);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                CrashReporter.Log($"[FaugusLibrary.FindForCurrentUser] Couldn't read '{file}' — {ex.Message}");
            }
        }
        return games.Values.ToList();
    }

    /// <summary>
    /// Windows games in one games.json. Linux-native games, Steam games Faugus only starts through Steam, and
    /// entries without an exe are skipped.
    /// </summary>
    public static List<LibraryGame> Read(string json, string home)
    {
        var list = new List<LibraryGame>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;

        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            var id = Str(e, "gameid");
            var title = Str(e, "title");
            var path = Expand(Str(e, "path"), home);
            var runner = Str(e, "runner");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(path)) continue;
            if (runner is "Linux-Native" or "Steam") continue;
            if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;

            var root = LibraryGame.RootForExe(path);
            var prefix = Expand(Str(e, "prefix"), home);
            list.Add(new LibraryGame(0, title, System.IO.Path.GetFileName(root), System.IO.Path.GetDirectoryName(root) ?? root, root)
            {
                Source = GameSource.Faugus,
                FaugusGameId = id,
                ExePath = path,
                WinePrefix = string.IsNullOrWhiteSpace(prefix) ? null : prefix,
                WineVersion = string.IsNullOrWhiteSpace(runner) || runner == "Default" ? null : runner,
                LaunchArguments = Str(e, "launch_arguments"),
            });
        }
        return list;
    }

    /// <summary>The game id in a shortcut that runs Faugus ("faugus-launcher --game some-game"), or null.</summary>
    public static string? GameIdFromShortcut(string exe, string? launchOptions)
    {
        var all = $"{exe} {launchOptions}";
        if (!all.Contains("faugus-launcher", StringComparison.OrdinalIgnoreCase)) return null;
        var m = System.Text.RegularExpressions.Regex.Match(all, @"--game[=\s]+""?([^""\s]+)");
        return m.Success ? m.Groups[1].Value : null;
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    /// <summary>~ and $HOME the way Faugus expands them.</summary>
    private static string Expand(string value, string home)
    {
        if (string.IsNullOrEmpty(value)) return value;
        if (value == "~") return home;
        if (value.StartsWith("~/", StringComparison.Ordinal)) value = System.IO.Path.Combine(home, value[2..]);
        return value.Replace("$HOME", home, StringComparison.Ordinal);
    }
}
