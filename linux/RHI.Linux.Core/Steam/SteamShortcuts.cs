// SteamShortcuts.cs -- non-Steam games added with Steam's "Add a game" (userdata/<account>/config/shortcuts.vdf).
// Each shortcut has AppName, Exe and StartDir (both quoted), LaunchOptions and a signed 32-bit appid.
// Steam runs a shortcut through Proton only when a compatibility tool is set for it; that mapping is keyed by
// the unsigned form of the id (LibraryGame.ShortcutId).

using RenoDXCommander.Services;

namespace RhiLinux.Steam;

public static class SteamShortcuts
{
    /// <summary>Shortcuts from every account under the given Steam roots, one per shortcut id.</summary>
    public static List<LibraryGame> Find(IEnumerable<string> steamRoots)
    {
        var games = new Dictionary<int, LibraryGame>();
        foreach (var root in steamRoots)
        {
            var userdata = System.IO.Path.Combine(root, "userdata");
            if (!Directory.Exists(userdata)) continue;
            IEnumerable<string> accounts;
            try { accounts = Directory.GetDirectories(userdata); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }

            foreach (var account in accounts)
            {
                var file = System.IO.Path.Combine(account, "config", "shortcuts.vdf");
                if (!File.Exists(file)) continue;
                try
                {
                    foreach (var g in Read(File.ReadAllBytes(file)))
                        games.TryAdd(g.AppId, g);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    CrashReporter.Log($"[SteamShortcuts.Find] Couldn't read '{file}' — {ex.Message}");
                }
            }
        }
        return games.Values.ToList();
    }

    /// <summary>Shortcuts in one shortcuts.vdf. Entries without an exe are skipped.</summary>
    public static List<LibraryGame> Read(byte[] shortcutsVdf)
    {
        var list = new List<LibraryGame>();
        var shortcuts = BinaryVdf.Parse(shortcutsVdf)["shortcuts"];
        if (shortcuts == null) return list;

        foreach (var key in shortcuts.Keys)
        {
            var s = shortcuts[key];
            if (s == null || !s.IsObject) continue;
            var name = s.GetString("AppName") ?? s.GetString("appname");
            var exe = Unquote(s.GetString("Exe") ?? s.GetString("exe"));
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(exe)) continue;
            if (!int.TryParse(s.GetString("appid"), out var appId)) continue;

            var startDir = Unquote(s.GetString("StartDir"));
            var root = exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? LibraryGame.RootForExe(exe)
                : (!string.IsNullOrWhiteSpace(startDir) ? startDir : System.IO.Path.GetDirectoryName(exe) ?? exe);

            list.Add(new LibraryGame(appId, name, System.IO.Path.GetFileName(root), System.IO.Path.GetDirectoryName(root) ?? root, root)
            {
                Source = GameSource.SteamShortcut,
                ExePath = exe,
                FaugusGameId = RhiLinux.Faugus.FaugusLibrary.GameIdFromShortcut(exe, s.GetString("LaunchOptions")),
            });
        }
        return list;
    }

    private static string Unquote(string? s) => (s ?? "").Trim().Trim('"');

    /// <summary>
    /// True when Steam starts the shortcut's .exe itself, so it needs a Proton set in Steam. A shortcut to a
    /// Linux launcher (Faugus, Lutris, Heroic, umu-run…) runs Proton through that launcher instead.
    /// </summary>
    public static bool RunsWindowsExe(LibraryGame shortcut) =>
        shortcut.ExePath?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true;
}
