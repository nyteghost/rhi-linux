// ReShadeIni.cs -- RHI's reshade.ini template (RenoDXCommander/ReShade.ini, copied beside the rhi binary)
// seeded into ~/.local/share/RHI/inis/ and deployed into game folders that have no ReShade.ini yet.
// An existing ReShade.ini is never touched: it holds the player's settings.

using RenoDXCommander.Services;

namespace RhiLinux.Install;

public static class ReShadeIni
{
    public const string GameIniName = "ReShade.ini";

    // Fallback when the template file is missing next to the binary (same content as RHI's template)
    internal const string BuiltInTemplate =
        "[ADDON]\r\nDisabledAddons=Generic Depth,Effect Runtime Sync\r\n\r\n" +
        "[GENERAL]\r\nEffectSearchPaths=.\\reshade-shaders\\Shaders\\**\r\nTextureSearchPaths=.\\reshade-shaders\\Textures\\**\r\n\r\n" +
        "[OVERLAY]\r\nTutorialProgress=4\r\nVariableListUseTabs=1\r\n";

    /// <summary>Makes sure ~/.local/share/RHI/inis/reshade.ini exists (the user may edit it to change future deploys).</summary>
    public static void EnsureTemplate()
    {
        if (File.Exists(AuxInstallService.RsIniPath)) return;
        Directory.CreateDirectory(AuxInstallService.InisDir);
        var shipped = AppPaths.InExeDir("ReShade.ini");
        if (File.Exists(shipped))
            File.Copy(shipped, AuxInstallService.RsIniPath);
        else
            File.WriteAllText(AuxInstallService.RsIniPath, BuiltInTemplate);
        CrashReporter.Log($"[ReShadeIni.EnsureTemplate] Seeded '{AuxInstallService.RsIniPath}'");
    }

    /// <summary>The game's ReShade.ini in any letter case, or null.</summary>
    public static string? FindGameIni(string gameDir)
    {
        if (!Directory.Exists(gameDir)) return null;
        return Directory.EnumerateFiles(gameDir)
            .FirstOrDefault(f => Path.GetFileName(f).Equals(GameIniName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Copies the template into the game folder when it has no ReShade.ini. True when a file was written.</summary>
    public static bool DeployIfMissing(string gameDir)
    {
        if (FindGameIni(gameDir) != null) return false;
        EnsureTemplate();
        File.Copy(AuxInstallService.RsIniPath, Path.Combine(gameDir, GameIniName));
        CrashReporter.Log($"[ReShadeIni.DeployIfMissing] Deployed ReShade.ini to '{gameDir}'");
        return true;
    }
}
