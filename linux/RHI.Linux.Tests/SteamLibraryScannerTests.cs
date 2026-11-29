using RhiLinux.Steam;
using Xunit;

namespace RhiLinux.Tests;

public class SteamLibraryScannerTests
{
    private static string Acf(int appId, string name, string dir) => $$"""
        "AppState"
        {
            "appid"      "{{appId}}"
            "name"       "{{name}}"
            "installdir" "{{dir}}"
        }
        """;

    [Fact]
    public void Reads_new_and_old_libraryfolders_formats()
    {
        var modern = SteamLibraryScanner.ReadLibraryFolders("""
            "libraryfolders"
            {
                "0" { "path" "/home/me/.local/share/Steam" "apps" { "228980" "1" } }
                "1" { "path" "/mnt/Games/SteamLibrary" }
            }
            """);
        Assert.Equal(new[] { "/home/me/.local/share/Steam", "/mnt/Games/SteamLibrary" }, modern);

        var legacy = SteamLibraryScanner.ReadLibraryFolders("""
            "LibraryFolders"
            {
                "TimeNextStatsReport" "123"
                "ContentStatsID" "-1"
                "1" "/mnt/Old"
            }
            """);
        Assert.Equal(new[] { "/mnt/Old" }, legacy);
    }

    [Fact]
    public void Finds_games_across_libraries_and_skips_tools_and_missing_folders()
    {
        using var t = new TempDir();
        var steam = t.Sub("Steam");
        var lib2 = t.Sub("Games", "SteamLibrary");
        t.File("Steam/steamapps/libraryfolders.vdf", $$"""
            "libraryfolders"
            {
                "0" { "path" "{{steam}}" }
                "1" { "path" "{{lib2}}" }
            }
            """);
        t.File("Steam/steamapps/appmanifest_1245620.acf", Acf(1245620, "ELDEN RING", "ELDEN RING"));
        t.Sub("Steam", "steamapps", "common", "ELDEN RING");
        t.File("Steam/steamapps/appmanifest_1493710.acf", Acf(1493710, "Proton Experimental", "Proton - Experimental"));
        t.Sub("Steam", "steamapps", "common", "Proton - Experimental");
        t.File("Games/SteamLibrary/steamapps/appmanifest_1091500.acf", Acf(1091500, "Cyberpunk 2077", "Cyberpunk 2077"));
        t.Sub("Games", "SteamLibrary", "steamapps", "common", "Cyberpunk 2077");
        // Manifest without a folder (download queued / uninstalled)
        t.File("Games/SteamLibrary/steamapps/appmanifest_999.acf", Acf(999, "Gone", "Gone"));

        var scanner = new SteamLibraryScanner(new[] { steam });
        var games = scanner.FindGames();

        Assert.Equal(new[] { "Cyberpunk 2077", "ELDEN RING" }, games.Select(g => g.Name));
        var cp = games.Single(g => g.AppId == 1091500);
        Assert.Equal(Path.Combine(lib2, "steamapps", "common", "Cyberpunk 2077"), cp.RootPath);
        Assert.Equal("Steam", cp.ToDetectedGame().Source);
        Assert.Equal(1091500, cp.ToDetectedGame().SteamAppId);
    }

    [Fact]
    public void Extra_library_can_be_the_parent_folder()
    {
        using var t = new TempDir();
        var games = t.Sub("mnt-Games");
        t.File("mnt-Games/SteamLibrary/steamapps/appmanifest_10.acf", Acf(10, "Counter-Strike", "Half-Life"));
        t.Sub("mnt-Games", "SteamLibrary", "steamapps", "common", "Half-Life");

        var scanner = new SteamLibraryScanner(Array.Empty<string>(), new[] { games });
        Assert.Single(scanner.FindLibraries());
        Assert.Equal("Counter-Strike", scanner.FindGames().Single().Name);
    }

    [Fact]
    public void Symlinked_steam_roots_are_counted_once()
    {
        using var t = new TempDir();
        var real = t.Sub("share", "Steam");
        t.Sub("share", "Steam", "steamapps");
        var link = Path.Combine(t.Path, "dot-steam");
        Directory.CreateSymbolicLink(link, real);

        var scanner = new SteamLibraryScanner(new[] { real, link });
        Assert.Single(scanner.SteamRoots);
        Assert.Single(scanner.FindLibraries());
    }
}
