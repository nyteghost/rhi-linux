using RhiLinux.Core;
using RhiLinux.Faugus;
using RhiLinux.Steam;
using Xunit;

namespace RhiLinux.Tests;

public class FaugusTests
{
    private const string GamesJson = """
        [
          {
            "gameid": "final-fantasy-resonance",
            "title": "Final Fantasy Resonance",
            "path": "/mnt/Games/FFR/FFRS/Binaries/Win64/FFRS-Win64-Shipping.exe",
            "prefix": "~/Faugus/final-fantasy-resonance",
            "runner": "Proton-GE Latest",
            "launch_arguments": ""
          },
          { "gameid": "native-thing", "title": "Native", "path": "/opt/native/run.sh", "prefix": "", "runner": "Linux-Native" },
          { "gameid": "via-steam", "title": "Steam Game", "path": "1245620", "prefix": "", "runner": "Steam" },
          { "gameid": "defaulted", "title": "Defaulted", "path": "$HOME/Games/x/x.exe", "prefix": "", "runner": "Default" }
        ]
        """;

    [Fact]
    public void Reads_Windows_games_and_skips_native_and_Steam_entries()
    {
        var games = FaugusLibrary.Read(GamesJson, "/home/u");

        Assert.Equal(new[] { "Final Fantasy Resonance", "Defaulted" }, games.Select(g => g.Name));
        var ffr = games[0];
        Assert.Equal(GameSource.Faugus, ffr.Source);
        Assert.Equal("faugus:final-fantasy-resonance", ffr.Key);
        Assert.Equal(LibraryGame.RootForExe(ffr.ExePath!), ffr.RootPath);
        Assert.Equal("/home/u/Faugus/final-fantasy-resonance", ffr.WinePrefix);
        Assert.Equal("Proton-GE Latest", ffr.WineVersion);
        Assert.Equal("Faugus", ffr.StoreName);

        Assert.Equal("/home/u/Games/x/x.exe", games[1].ExePath);
        Assert.Null(games[1].WineVersion);
        Assert.Equal("Faugus · default runner", GameActions.RunnerLabel(games[1], null));
    }

    [Theory]
    [InlineData("/usr/bin/faugus-launcher", "--game final-fantasy-resonance", "final-fantasy-resonance")]
    [InlineData("flatpak", "run io.github.Faugus.faugus-launcher --game \"abc-1\"", "abc-1")]
    [InlineData("/usr/bin/lutris", "lutris:rungameid/3", null)]
    public void Finds_the_Faugus_game_a_shortcut_starts(string exe, string options, string? expected) =>
        Assert.Equal(expected, FaugusLibrary.GameIdFromShortcut(exe, options));

    [Fact]
    public void Launch_arguments_have_no_command_placeholder()
    {
        var game = FaugusLibrary.Read(GamesJson, "/home/u")[0];
        var setup = GameActions.LaunchSetupFor(game, "dxgi.dll");

        Assert.Equal("Faugus launch arguments", setup.Title);
        Assert.Equal("PROTON_ENABLE_WAYLAND=1 PROTON_ENABLE_HDR=1 WINEDLLOVERRIDES=\"dxgi=n,b\"", setup.Value);
        Assert.Null(GameActions.ProtonWarning(game, null));
    }

    [Fact]
    public void A_shortcut_to_a_Linux_launcher_gets_no_Proton_warning()
    {
        var shortcut = new LibraryGame(-5, "FFR", "Win64", "/mnt/Games/FFR/FFRS/Binaries", "/mnt/Games/FFR/FFRS/Binaries/Win64")
        {
            Source = GameSource.SteamShortcut, ExePath = "/usr/bin/faugus-launcher",
        };
        Assert.Null(GameActions.ProtonWarning(shortcut, null));
        Assert.Equal("Linux launcher", GameActions.RunnerLabel(shortcut, null));

        var exeShortcut = shortcut with { ExePath = "/mnt/Games/G/G.exe" };
        Assert.NotNull(GameActions.ProtonWarning(exeShortcut, null));
    }

    [Theory]
    [InlineData(null, "PROTON_ENABLE_WAYLAND=1 PROTON_ENABLE_HDR=1 WINEDLLOVERRIDES=\"dxgi=n,b\"")]
    [InlineData("PROTON_ENABLE_WAYLAND=1 PROTON_ENABLE_HDR=1 /home/u/.local/bin/linuwux",
                "PROTON_ENABLE_WAYLAND=1 PROTON_ENABLE_HDR=1 WINEDLLOVERRIDES=\"dxgi=n,b\" /home/u/.local/bin/linuwux")]
    [InlineData("WINEDLLOVERRIDES=\"winmm=n,b\" DXVK_HUD=fps gamescope -f --",
                "PROTON_ENABLE_WAYLAND=1 PROTON_ENABLE_HDR=1 WINEDLLOVERRIDES=\"dxgi=n,b;winmm=n,b\" DXVK_HUD=fps gamescope -f --")]
    [InlineData("PROTON_ENABLE_WAYLAND=1 PROTON_ENABLE_HDR=1 WINEDLLOVERRIDES=\"dxgi=n,b\" /w",
                "PROTON_ENABLE_WAYLAND=1 PROTON_ENABLE_HDR=1 WINEDLLOVERRIDES=\"dxgi=n,b\" /w")]
    public void Faugus_line_keeps_what_the_game_already_had(string? existing, string expected) =>
        Assert.Equal(expected, GameActions.FaugusArguments(new[] { "dxgi.dll" }, existing));

    [Fact]
    public void Reads_the_games_current_launch_arguments()
    {
        const string json = """[{ "gameid": "g", "title": "G", "path": "/x/g.exe", "runner": "Proton-GE Latest", "launch_arguments": "/home/u/wrap" }]""";
        var g = FaugusLibrary.Read(json, "/home/u")[0];
        Assert.Equal("/home/u/wrap", g.LaunchArguments);
        Assert.EndsWith(" /home/u/wrap", GameActions.LaunchSetupFor(g, "dxgi.dll").Value);
    }
}
