using System.Text;
using RhiLinux.Core;
using RhiLinux.Lutris;
using RhiLinux.Steam;
using Xunit;

namespace RhiLinux.Tests;

public class SteamShortcutsTests
{
    // Builds a shortcuts.vdf the way Steam writes it (binary KeyValues)
    private static byte[] ShortcutsVdf(params (int appId, string name, string exe, string startDir)[] entries)
    {
        var ms = new MemoryStream();
        void Str(string s) { ms.Write(Encoding.UTF8.GetBytes(s)); ms.WriteByte(0); }
        void Map(string key) { ms.WriteByte(0x00); Str(key); }
        void Text(string key, string value) { ms.WriteByte(0x01); Str(key); Str(value); }
        void Int(string key, int value) { ms.WriteByte(0x02); Str(key); ms.Write(BitConverter.GetBytes(value)); }

        Map("shortcuts");
        for (int i = 0; i < entries.Length; i++)
        {
            var e = entries[i];
            Map(i.ToString());
            Int("appid", e.appId);
            Text("AppName", e.name);
            Text("Exe", $"\"{e.exe}\"");
            Text("StartDir", $"\"{e.startDir}\"");
            Text("LaunchOptions", "");
            Int("IsHidden", 0);
            Map("tags");
            ms.WriteByte(0x08);
            ms.WriteByte(0x08);
        }
        ms.WriteByte(0x08);
        ms.WriteByte(0x08);
        return ms.ToArray();
    }

    [Fact]
    public void Reads_shortcuts_with_quoted_paths_and_signed_ids()
    {
        var bytes = ShortcutsVdf(
            (-1234567890, "Final Fantasy Resonance", "/mnt/Games/FFR/FFR.exe", "/mnt/Games/FFR"),
            (42, "Ship of Harkinian", "/home/me/Games/soh/soh.AppImage", "/home/me/Games/soh"));

        var games = SteamShortcuts.Read(bytes);

        Assert.Equal(2, games.Count);
        var ffr = games[0];
        Assert.Equal("Final Fantasy Resonance", ffr.Name);
        Assert.Equal(GameSource.SteamShortcut, ffr.Source);
        Assert.Equal("/mnt/Games/FFR/FFR.exe", ffr.ExePath);
        Assert.Equal("/mnt/Games/FFR", ffr.RootPath);
        Assert.Equal(3060399406u, ffr.ShortcutId);             // unsigned form of -1234567890
        Assert.Equal("shortcut:3060399406", ffr.Key);
        Assert.Null(ffr.ToDetectedGame().SteamAppId);
        Assert.Equal("/home/me/Games/soh", games[1].RootPath);  // native: StartDir
    }

    [Fact]
    public void Shortcut_proton_is_looked_up_by_unsigned_id()
    {
        const string config = """
            "InstallConfigStore" { "Software" { "Valve" { "Steam" { "CompatToolMapping"
            {
                "0"          { "name" "proton_experimental" }
                "3060399406" { "name" "GE-Proton11-12" }
            } } } } }
            """;
        Assert.Equal("GE-Proton11-12", SteamCompat.ForKey(config, "3060399406").Name);
        Assert.False(SteamCompat.ForKey(config, "999").IsGameSetting);
    }

    [Fact]
    public void Shortcut_without_its_own_proton_gets_a_warning()
    {
        var game = new LibraryGame(-5, "X", "X", "/g", "/g") { Source = GameSource.SteamShortcut, ExePath = "/g/x.exe" };
        Assert.Contains("no Proton set", GameActions.ProtonWarning(game, null));
        Assert.Contains("no Proton set", GameActions.ProtonWarning(game, new CompatTool("proton_experimental", IsGameSetting: false, ProtonHdrSupport.ValveBuild)));
        Assert.Null(GameActions.ProtonWarning(game, new CompatTool("GE-Proton11-12", IsGameSetting: true, ProtonHdrSupport.HdrBuild)));
        Assert.Equal("No Proton set", GameActions.RunnerLabel(game, null));
    }
}

public class LutrisTests
{
    [Fact]
    public void Reads_exe_prefix_and_wine_version_from_game_yaml()
    {
        var cfg = LutrisLibrary.ParseConfig("""
            game:
              args: -dx12
              exe: "/home/me/Games/some-game/drive_c/Games/Some Game/Game.exe"
              prefix: /home/me/Games/some-game
            system:
              env:
                DXVK_HDR: '1'
            wine:
              version: wine-ge-8-26-x86_64
              overrides:
                exe: nope
            """);
        Assert.Equal("/home/me/Games/some-game/drive_c/Games/Some Game/Game.exe", cfg.Exe);
        Assert.Equal("/home/me/Games/some-game", cfg.Prefix);
        Assert.Equal("wine-ge-8-26-x86_64", cfg.WineVersion);
    }

    [Fact]
    public void Relative_exe_is_resolved_against_the_prefix()
    {
        Assert.Equal("/home/me/Games/x/drive_c/x.exe", LutrisLibrary.ResolveExe("drive_c/x.exe", "/home/me/Games/x"));
        Assert.Equal("/abs/x.exe", LutrisLibrary.ResolveExe("/abs/x.exe", "/home/me/Games/x"));
        Assert.Null(LutrisLibrary.ResolveExe("", "/home/me/Games/x"));
    }

    [Fact]
    public void Lutris_games_get_dll_override_instructions()
    {
        var game = new LibraryGame(0, "Some Game", "x", "/g", "/g") { Source = GameSource.Lutris, LutrisSlug = "some-game", WineVersion = "wine-ge-8-26" };
        var setup = GameActions.LaunchSetupFor(game, "dxgi.dll");
        Assert.Equal("Lutris DLL override", setup.Title);
        Assert.Equal("dxgi=n,b", setup.Value);
        Assert.Contains("Runner options > DLL overrides", setup.Help);
        Assert.Equal("lutris:some-game", game.Key);
        Assert.Equal("Lutris · wine-ge-8-26", GameActions.RunnerLabel(game, null));
        Assert.Null(GameActions.ProtonWarning(game, null));
    }
}

public class LibraryGameTests
{
    [Fact]
    public void Unreal_exe_in_binaries_points_at_the_game_root()
    {
        using var t = new TempDir();
        var win64 = t.Sub("Game", "Project", "Binaries", "Win64");
        var exe = Path.Combine(win64, "Project-Win64-Shipping.exe");
        Assert.Equal(Path.Combine(t.Path, "Game"), LibraryGame.RootForExe(exe));
        Assert.Equal(Path.Combine(t.Path, "Other"), LibraryGame.RootForExe(Path.Combine(t.Path, "Other", "x.exe")));
    }
}
