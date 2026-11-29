using RhiLinux.Core;
using RhiLinux.Launchers;
using RhiLinux.Steam;
using Xunit;

namespace RhiLinux.Tests;

public class LauncherGamesTests
{
    private static LibraryGame LutrisLauncher(string name, string prefix) =>
        new(0, name, "x", prefix, prefix)
        {
            Source = GameSource.Lutris, LutrisSlug = "battlenet", WineVersion = "wine-ge-8-26", WinePrefix = prefix,
        };

    [Fact]
    public void Finds_Blizzard_games_by_build_info_and_skips_the_launcher()
    {
        using var t = new TempDir();
        t.File("pfx/drive_c/Program Files (x86)/Diablo IV/.build.info", "");
        t.File("pfx/drive_c/Program Files (x86)/Diablo IV/Diablo IV.exe", "MZ");
        t.File("pfx/drive_c/Program Files (x86)/Battle.net/.build.info", "");
        t.File("pfx/drive_c/Program Files (x86)/Battle.net/Battle.net.exe", "MZ");
        t.File("pfx/drive_c/Program Files (x86)/Internet Explorer/iexplore.exe", "MZ");
        var prefix = System.IO.Path.Combine(t.Path, "pfx");

        var games = LauncherGames.Find(LutrisLauncher("Battle.net", prefix), prefix);

        var g = Assert.Single(games);
        Assert.Equal("Diablo IV", g.Name);
        Assert.Equal("Battle.net", g.Launcher);
        Assert.Equal(GameSource.Lutris, g.Source);
        Assert.Equal("wine-ge-8-26", g.WineVersion);
        Assert.Equal("lutris:battlenet/diablo-iv", g.Key);
        Assert.Equal("Lutris · Battle.net", g.SourceLabel);
        Assert.EndsWith("Diablo IV", g.RootPath);
    }

    [Fact]
    public void Finds_Rockstar_games_and_skips_launcher_folders_and_exeless_folders()
    {
        using var t = new TempDir();
        t.File("pfx/drive_c/Program Files/Rockstar Games/Grand Theft Auto V/GTA5.exe", "MZ");
        t.File("pfx/drive_c/Program Files/Rockstar Games/Red Dead Redemption 2/x64/RDR2.exe", "MZ");
        t.File("pfx/drive_c/Program Files/Rockstar Games/Launcher/Launcher.exe", "MZ");
        t.File("pfx/drive_c/Program Files/Rockstar Games/Social Club/SocialClubHelper.exe", "MZ");
        t.File("pfx/drive_c/Program Files/Rockstar Games/Leftovers/readme.txt", "");
        t.File("pfx/drive_c/Program Files/Rockstar Games/Uninstalled/unins000.exe", "MZ");
        var prefix = System.IO.Path.Combine(t.Path, "pfx");

        var names = LauncherGames.Find(LutrisLauncher("Rockstar Games Launcher", prefix), prefix).Select(g => g.Name);

        Assert.Equal(new[] { "Grand Theft Auto V", "Red Dead Redemption 2" }, names);
    }

    [Fact]
    public void Shortcut_launcher_games_get_their_own_keys_and_keep_the_shortcut_id()
    {
        using var t = new TempDir();
        var lib = t.Sub("lib");
        var launcher = new LibraryGame(-1234567890, "Battle.net", "x", "/bnet", "/bnet") { Source = GameSource.SteamShortcut };
        t.File("lib/steamapps/compatdata/3060399406/pfx/drive_c/Program Files (x86)/Overwatch/.build.info", "");
        t.File("lib/steamapps/compatdata/3060399406/pfx/drive_c/Program Files (x86)/Overwatch/_retail_/Overwatch.exe", "MZ");

        var prefix = LauncherGames.PrefixFor(launcher, new[] { lib });
        Assert.NotNull(prefix);
        var g = Assert.Single(LauncherGames.Find(launcher, prefix!));

        Assert.Equal("shortcut:3060399406/overwatch", g.Key);
        Assert.Equal(3060399406u, g.ShortcutId);
        Assert.Equal("Steam shortcut · Battle.net", g.SourceLabel);
    }

    [Fact]
    public void No_prefix_means_no_games()
    {
        using var t = new TempDir();
        var launcher = new LibraryGame(5, "Battle.net", "x", "/bnet", "/bnet") { Source = GameSource.SteamShortcut };
        Assert.Null(LauncherGames.PrefixFor(launcher, new[] { t.Path }));
        Assert.Empty(LauncherGames.Find(launcher, System.IO.Path.Combine(t.Path, "missing")));
    }

    [Fact]
    public void Launch_setup_points_at_the_launcher_entry()
    {
        var game = new LibraryGame(0, "Diablo IV", "x", "/g", "/g")
        {
            Source = GameSource.Lutris, LutrisSlug = "battlenet/diablo-iv", Launcher = "Battle.net",
        };
        var setup = GameActions.LaunchSetupFor(game, "dxgi.dll");

        Assert.Equal("Lutris DLL override (on Battle.net)", setup.Title);
        Assert.Equal("dxgi=n,b", setup.Value);
        Assert.Contains("right-click Battle.net", setup.Help);

        var shortcut = game with { Source = GameSource.SteamShortcut };
        var s = GameActions.LaunchSetupFor(shortcut, "dxgi.dll");
        Assert.Equal("Steam launch option (on Battle.net)", s.Title);
        Assert.Contains("WINEDLLOVERRIDES=\"dxgi=n,b\"", s.Value);
    }

    [Fact]
    public void Launcher_names_are_recognised_only_outside_Steam()
    {
        Assert.True(LauncherGames.IsLauncher(new LibraryGame(0, "Battle.net ", "x", "/a", "/a") { Source = GameSource.Lutris }));
        Assert.False(LauncherGames.IsLauncher(new LibraryGame(1, "EA", "x", "/a", "/a")));
        Assert.False(LauncherGames.IsLauncher(new LibraryGame(0, "Diablo IV", "x", "/a", "/a") { Source = GameSource.Lutris }));
    }

    [Theory]
    [InlineData("Rockstar Games Launcher", "Rockstar")]
    [InlineData("Blizzard Battle.net", "Battle.net")]
    [InlineData("EA app", "EA")]
    [InlineData("Origin", "EA")]
    [InlineData("Uplay", "Ubisoft")]
    [InlineData("Epic Games Store", "Epic")]
    [InlineData("Something Else", "Something Else")]
    public void Short_launcher_names_for_the_list(string launcher, string expected) =>
        Assert.Equal(expected, LauncherGames.ShortName(launcher));

    [Fact]
    public void Each_World_of_Warcraft_version_is_its_own_game()
    {
        using var t = new TempDir();
        t.File("pfx/drive_c/Program Files (x86)/World of Warcraft/.build.info", "");
        t.File("pfx/drive_c/Program Files (x86)/World of Warcraft/World of Warcraft Launcher.exe", "MZ");
        t.File("pfx/drive_c/Program Files (x86)/World of Warcraft/_retail_/Wow.exe", "MZ");
        t.File("pfx/drive_c/Program Files (x86)/World of Warcraft/_classic_era_/WowClassic.exe", "MZ");
        t.File("pfx/drive_c/Program Files (x86)/World of Warcraft/_forever_/Wow.exe", "MZ");
        t.File("pfx/drive_c/Program Files (x86)/World of Warcraft/_empty_/readme.txt", "");
        var prefix = System.IO.Path.Combine(t.Path, "pfx");

        var games = LauncherGames.Find(LutrisLauncher("Battle.net", prefix), prefix);

        Assert.Equal(new[] { "World of Warcraft (classic era)", "World of Warcraft (forever)", "World of Warcraft" },
                     games.Select(g => g.Name));
        var retail = games.Single(g => g.Name == "World of Warcraft");
        Assert.EndsWith(System.IO.Path.Combine("_retail_", "Wow.exe"), retail.ExePath);
        Assert.EndsWith("_retail_", retail.RootPath);
        Assert.Equal("lutris:battlenet/world-of-warcraft", retail.Key);
        Assert.Equal(3, games.Select(g => g.Key).Distinct().Count());
    }

    [Fact]
    public void Launcher_exe_at_the_top_loses_to_the_game_exe_below_it()
    {
        using var t = new TempDir();
        t.File("pfx/drive_c/Program Files (x86)/Diablo IV/.build.info", "");
        t.File("pfx/drive_c/Program Files (x86)/Diablo IV/Diablo IV Launcher.exe", "MZ");
        t.File("pfx/drive_c/Program Files (x86)/Diablo IV/Diablo IV.exe", "MZ");
        var prefix = System.IO.Path.Combine(t.Path, "pfx");

        var g = Assert.Single(LauncherGames.Find(LutrisLauncher("Battle.net", prefix), prefix));
        Assert.EndsWith("Diablo IV.exe", g.ExePath);
    }
}
