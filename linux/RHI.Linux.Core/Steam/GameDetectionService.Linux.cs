// GameDetectionService.Linux.cs -- the store scanners for RHI's GameDetectionService on Linux.
// RHI's engine detection, name matching and normalisation (GameDetectionService.cs) are linked as-is;
// the Windows store partials (registry, Epic/GOG/EA/Xbox/Ubisoft/Battle.net/Rockstar) are replaced here.
// Only Steam is scanned for now.

using RenoDXCommander.Models;
using RhiLinux.Steam;

namespace RenoDXCommander.Services;

public partial class GameDetectionService
{
    /// <summary>Scanner used by FindSteamGames; the CLI sets it from --library / --steam-dir.</summary>
    public static SteamLibraryScanner? LinuxSteamScanner { get; set; }

    public List<DetectedGame> FindSteamGames() =>
        (LinuxSteamScanner ?? SteamLibraryScanner.ForCurrentUser())
            .FindGames().Select(g => g.ToDetectedGame()).ToList();

    public List<DetectedGame> FindGogGames() => new();
    public List<DetectedGame> FindEpicGames() => new();
    public List<DetectedGame> FindEaGames() => new();
    public List<DetectedGame> FindXboxGames() => new();
    public List<DetectedGame> FindUbisoftGames() => new();
    public List<DetectedGame> FindBattleNetGames() => new();
    public List<DetectedGame> FindRockstarGames() => new();
}
